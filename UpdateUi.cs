using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

public partial class Studio {
 CancellationTokenSource? updateJob;
 StagedUpdate? readyUpdate;
 bool updateLaunching;

 internal void HandleStartupUpdate(string[] args){
   string? cleanup=Updater.ArgumentValue(args,"--cleanup-update");
   if(cleanup is not null){
     _=Task.Run(async()=>{
       for(int attempt=0;attempt<16;attempt++){
         if(Updater.TryDeleteUpdateDirectory(cleanup))return;
         await Task.Delay(350);
       }
     });
   }
   string? old=Updater.ArgumentValue(args,"--updated-from");
   if(!Updater.IsSafeVersionLabel(old))return;
   Updater.Log($"更新完成：v{old} -> v{Updater.CurrentText}");
   Loaded+=(_,_)=>Dispatcher.BeginInvoke(new Action(()=>{
     Say($"已更新到星奏 {Updater.CurrentText}");
     Prompt("更新完成",$"星奏已从 v{old} 更新到 v{Updater.CurrentText}。\n\n个人曲谱仍保存在原来的位置，无需重新导入。\n\n关闭本提示后即可正常使用。","开始使用");
   }));
 }

 void SetUpdateControls(bool enabled){
   UpdateNav.IsEnabled=enabled;
   MirrorNav.IsEnabled=enabled;
 }

 void ShowUpdateDialog(string title,string description,string confirm,Action? apply){
   if(DialogOpen){
     DialogScroll.ScrollToTop();
     DialogTitle.Text=title;Explanation.Text=description;ConfirmChoice.Content=confirm;
     decision=apply;
     CancelChoice.Visibility=apply==null?Visibility.Collapsed:Visibility.Visible;
     (apply==null?ConfirmChoice:CancelChoice).Focus();
   }else Prompt(title,description,confirm,apply);
 }

 async void CheckForUpdates(object sender,RoutedEventArgs e)=>await RunUpdateCheck();

 void OpenMirror(object sender,RoutedEventArgs e){
   if(job!=null){Say("当前任务结束后再设置 Mirror酱");return;}
   if(updateJob!=null || updateLaunching || DialogOpen)return;
   Prompt("Mirror酱更新",
     $"当前版本 v{Updater.CurrentText}  ·  Windows x64\n\n填写 CDK 后优先使用 Mirror酱 加速下载，留空则从 GitHub 下载。清空后保存可移除已存的 CDK。\n\nCDK 由当前 Windows 账户加密保存，仅提交给 Mirror酱。获取下载链接会消耗当日额度。",
     "保存并检查更新",ApplyMirrorSettings,mirrorInput:true);
 }

 void GithubOnly(object sender,RoutedEventArgs e){
   Dismiss(sender,e);
   _=RunUpdateCheck(githubOnly:true);
 }

 void ApplyMirrorSettings(){
   string cdk=MirrorCdk.Password;
   MirrorCdk.Clear();
   try{MirrorChyan.SaveCdk(cdk);}
   catch(Exception ex){
     Prompt("无法保存 CDK",UpdateError(ex)+"\n\n当前设置未改变。","知道了");
     return;
   }
   Say(cdk.Trim().Length>0?"已保存 Mirror酱 CDK":"已清除 Mirror酱 CDK");
   _=RunUpdateCheck();
 }

 void OpenMirrorSite(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){
   try{Process.Start(new ProcessStartInfo(MirrorChyan.ProjectUrl){UseShellExecute=true});}
   catch(Exception ex){Say("无法打开浏览器："+ex.Message);}
   e.Handled=true;
 }

 async Task RunUpdateCheck(bool githubOnly=false){
   if(job!=null){Say("当前任务结束后再检查更新");return;}
   if(updateJob!=null || updateLaunching)return;
   if(readyUpdate is { } ready && File.Exists(ready.ExecutablePath) && Directory.Exists(ready.PackageDirectory)){ShowReadyUpdate(ready);return;}
   if(readyUpdate is not null){readyUpdate=null;UpdateLabel.Text="检查更新";}
   using var cts=new CancellationTokenSource();
   updateJob=cts;
   SetUpdateControls(false);
   Say("正在检查更新");
   try{
     if(githubOnly)await CheckGithubAsync(cts);
     else await CheckMirrorFirstAsync(cts);
   }catch(OperationCanceledException){if(ReferenceEquals(updateJob,cts))updateJob=null;}
   catch(Exception ex){
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
     if(DialogOpen)Dismiss(this,new RoutedEventArgs());
     string message=UpdateError(ex);
     Say("检查更新失败："+message.Replace('\n',' '));
     ShowGithubFailure("无法检查更新",message);
   }finally{
     if(ReferenceEquals(updateJob,cts))updateJob=null;
     SetUpdateControls(true);
   }
 }

 void ShowGithubFailure(string title,string message){
   Prompt(title,message+"\n\n可前往 Mirror酱 下载星奏，或输入 CDK 使用应用内加速。当前程序未改动。",
     "设置 Mirror酱",()=>OpenMirror(this,new RoutedEventArgs()));
   MirrorLink.Visibility=Visibility.Visible;
 }

 async Task CheckGithubAsync(CancellationTokenSource cts){
   string text=$"正在连接 GitHub，查询星奏的最新正式版…\n\n当前版本 v{Updater.CurrentText}";
   if(DialogOpen)ShowUpdateDialog("检查更新",text,"取消",null);
   else Prompt("检查更新",text,"取消");
   Say("正在检查 GitHub 更新");
   var result=await Updater.CheckAsync(Updater.Current,cts.Token);
   if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
   if(result.Update is { } info)ShowUpdateFound(info);
   else ShowUpToDate(result.Latest,"GitHub");
 }

 async Task CheckMirrorFirstAsync(CancellationTokenSource cts){
   string cdk=MirrorChyan.LoadCdk();
   bool hasCdk=cdk.Length>0;
   Say("正在检查 Mirror酱 更新");
   Prompt("检查更新",$"正在查询星奏的最新正式版…\n\n当前版本 v{Updater.CurrentText}"+(hasCdk?"\n已配置 Mirror酱 CDK":"\n未配置 Mirror酱 CDK，下载将使用 GitHub"),"取消");
   MirrorCheckResult? mirror=null;
   string? mirrorError=null;
   try{mirror=await MirrorChyan.CheckAsync(cdk,cts.Token);}
   catch(UpdateException ex){mirrorError=ex.Message;}
   if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
   bool cdkProblem=mirror?.IsCdkIssue==true;
   if(mirror is not null && !mirror.Ok){
     mirrorError=mirror.Message;
     Updater.Log($"Mirror酱 检查失败：code={mirror.Code} {mirror.Message}");
     mirror=null;
   }
   if(mirror is not null){
     Version latest=mirror.Latest;
     if(latest<=Updater.Current){
       // A newly published GitHub Release may not have synced to the mirror yet.
       try{await CheckGithubAsync(cts);}
       catch(UpdateException){
         if(!cts.IsCancellationRequested)
           ShowUpdateDialog("检查更新",$"Mirror酱 暂无比 v{Updater.CurrentText} 更新的正式版。GitHub 暂时无法连接。","好的",null);
       }
       return;
     }
     if(hasCdk && mirror.HasDownload){ShowUpdateFound(BuildMirrorUpdate(mirror));return;}
     string version=Updater.FormatVersion(latest);
     string reason=!hasCdk?"未填写 CDK":"未取得可验证的完整包";
     ShowUpdateDialog($"发现新版本 v{version}",reason+"，正在查询 GitHub 下载地址…","取消",null);
     UpdateCheckResult gh;
     try{gh=await Updater.CheckAsync(Updater.Current,cts.Token);}
     catch(UpdateException ex){
       if(!cts.IsCancellationRequested)ShowGithubFailure($"发现新版本 v{version}",ex.Message);
       return;
     }
     if(cts.IsCancellationRequested)return;
     if(gh.Update is { } info && info.Version>=latest){
       if(info.Version==latest && string.IsNullOrWhiteSpace(info.Notes))info=info with{Notes=mirror.Notes};
       ShowUpdateFound(info);
     }else ShowGithubFailure($"发现新版本 v{version}","GitHub 暂未提供对应的更新包。");
     return;
   }
   if(mirrorError is not null){
     Updater.Log("Mirror酱 不可用："+mirrorError);
     Say("Mirror酱 不可用："+mirrorError.Replace('\n',' '));
     if(cdkProblem){
       ShowUpdateDialog("Mirror酱 不可用",mirrorError+"\n\n可以改用 GitHub 检查更新，或点击「取消」后打开左下角「Mirror酱更新」重新填写 CDK。","改用 GitHub 更新",()=>{_=RunUpdateCheck(githubOnly:true);});
       return;
     }
   }
   await CheckGithubAsync(cts);
 }

 static UpdateInfo BuildMirrorUpdate(MirrorCheckResult mirror){
   string version=Updater.FormatVersion(mirror.Latest);
   string tag="v"+version;
   return new UpdateInfo(mirror.Latest,tag,"星奏 v"+version,mirror.Notes,Updater.ReleasesPage+"/tag/"+Uri.EscapeDataString(tag),"StarKeys-"+tag+"-win-x64.zip",mirror.Size!.Value,mirror.DownloadUrl!,mirror.Sha256,MirrorChyan.SourceName);
 }

 static string UpdateError(Exception ex)=>ex is UpdateException?ex.Message:"更新时出现意外问题，请稍后重试。";

 static string FormatSize(long bytes){
   if(bytes>=1024L*1024*1024)return $"{bytes/(1024.0*1024*1024):0.00} GB";
   if(bytes>=1024*1024)return $"{bytes/(1024.0*1024):0.0} MB";
   if(bytes>=1024)return $"{bytes/1024.0:0} KB";
   return bytes+" B";
 }

 void ShowUpToDate(Version latest,string source){
   string current=Updater.FormatVersion(Updater.Current),newest=Updater.FormatVersion(latest);
   string text=latest==Updater.Current
     ?$"当前版本 v{current} 已是{source}上最新的正式版，无需更新。"
     :$"当前版本 v{current} 比{source}上最新的正式版 v{newest} 还要新，无需更新。";
   ShowUpdateDialog("已是最新版本",text+"\n\n以后想检查新版本，点击左下角的「检查更新」即可。","好的",null);
 }

 void ShowUpdateFound(UpdateInfo info){
   string notes=Updater.FormatReleaseNotes(info.Notes);
   string via=info.Source==MirrorChyan.SourceName?"由 Mirror酱 提供下载":"由 GitHub 发布";
   string text=$"当前版本 v{Updater.CurrentText}  →  最新正式版 v{Updater.FormatVersion(info.Version)}\n"
     +$"{info.Title}\n更新包 {FormatSize(info.Size)} · {via}\n\n{notes}\n\n"
     +"下载完成后会自动校验 SHA-256 并解压；只有点击「立即更新」才会替换当前程序。";
   ShowUpdateDialog($"发现新版本 v{Updater.FormatVersion(info.Version)}",text,"下载并更新",()=>BeginDownload(info));
   MirrorLink.Visibility=Visibility.Visible;
 }

 async void BeginDownload(UpdateInfo info){
   using var cts=new CancellationTokenSource();
   updateJob=cts;
   SetUpdateControls(false);
   Say("开始下载更新 v"+Updater.FormatVersion(info.Version));
   Prompt($"正在下载 v{Updater.FormatVersion(info.Version)}",$"正在连接 {info.Source} 下载更新包…\n\n更新包约 {FormatSize(info.Size)}，下载完成后会自动校验并解压。","取消下载");
   UpdateProgress.Visibility=Visibility.Visible;UpdateProgress.Value=0;
   var progress=new Progress<UpdateProgress>(p=>{
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
     ShowUpdateProgress(info,p);
   });
   try{
     var staged=await Updater.PrepareUpdateAsync(info,progress,cts.Token);
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested){Updater.TryDeleteUpdateDirectory(staged.WorkDirectory);return;}
     updateJob=null;readyUpdate=staged;UpdateLabel.Text="安装更新";
     if(DialogOpen)Dismiss(this,new RoutedEventArgs());
     Say("更新包已校验并解压，等待重启安装");
     ShowReadyUpdate(staged);
   }catch(OperationCanceledException){if(ReferenceEquals(updateJob,cts))updateJob=null;}
   catch(Exception ex){
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
     updateJob=null;
     if(DialogOpen)Dismiss(this,new RoutedEventArgs());
     string message=UpdateError(ex);
     Say("下载更新失败："+message.Replace('\n',' '));
     if(info.Source==MirrorChyan.SourceName)
       Prompt("Mirror酱 下载未完成",message+"\n\n可重新检查以获取新链接，或改用 GitHub。","改用 GitHub",()=>{_=RunUpdateCheck(githubOnly:true);});
     else ShowGithubFailure("更新未完成",message);
   }finally{
     if(ReferenceEquals(updateJob,cts))updateJob=null;
     SetUpdateControls(true);
   }
 }

 void ShowUpdateProgress(UpdateInfo info,UpdateProgress p){
   if(!DialogOpen)return;
   int percent=p.Total>0?(int)Math.Clamp(p.Done*100/p.Total,0,100):0;
   UpdateProgress.Value=percent;
   if(p.Phase==UpdatePhase.Downloading){
     Explanation.Text=$"正在从 {info.Source} 下载更新包…\n\n已下载 {FormatSize(p.Done)} / {FormatSize(p.Total)}（{percent}%）\n\n下载完成后会自动校验 SHA-256 并解压。请保持网络连接。";
   }else if(p.Phase==UpdatePhase.Verifying){
     Explanation.Text=$"下载完成，正在校验更新包…\n\n{FormatSize(p.Total)} · SHA-256 摘要与程序版本\n\n校验通过后才会解压，不会安装损坏或被替换的文件。";
   }else{
     Explanation.Text=$"校验通过，正在解压更新包…\n\n已完成 {p.Done} / {p.Total} 个文件（{percent}%）\n\n完成后还需要点击「立即更新」才会关闭并重启星奏。";
   }
 }

 void ShowReadyUpdate(StagedUpdate staged){
   string version=Updater.FormatVersion(staged.Release.Version);
   string text=$"星奏 v{version} 已下载并通过校验。\n\n"
     +"点击「立即更新」后，星奏会自动关闭，替换程序目录中的文件，然后重新打开新版本。\n\n"
     +"个人曲谱保存在单独的 %LOCALAPPDATA%\\StarKeys 目录，不会被替换。重启会结束正在进行的试听；音乐地砖的未导出编辑不会保留。";
   Prompt("更新已就绪",text,"立即更新",()=>InstallUpdate(staged));
 }

 void InstallUpdate(StagedUpdate staged){
   if(updateLaunching)return;
   if(job!=null){
     Prompt("暂时无法更新","请先停止当前任务，再重新点击「检查更新」安装已下载的版本。","知道了");
     return;
   }
   if(!File.Exists(staged.ExecutablePath) || !Directory.Exists(staged.PackageDirectory)){
     readyUpdate=null;UpdateLabel.Text="检查更新";
     Prompt("更新文件已不存在","已下载的更新文件已被清理，请重新点击「检查更新」下载。","知道了");
     return;
   }
   try{
     updateLaunching=true;
     Say("正在重启星奏以安装更新 v"+Updater.FormatVersion(staged.Release.Version));
     UpdateInstaller.Launch(staged,Updater.Current);
     Application.Current?.Shutdown();
   }catch(Exception ex){
     updateLaunching=false;
     string message=UpdateError(ex);
     SetUpdateControls(true);
     Say("无法启动更新："+message.Replace('\n',' '));
     Prompt("无法启动更新",message+"\n\n当前版本 v"+Updater.CurrentText+" 未受影响。","知道了");
   }
 }
}
