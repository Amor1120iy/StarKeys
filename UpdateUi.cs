using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

public partial class Studio {
 CancellationTokenSource? updateJob;
 readonly Dictionary<string,StagedUpdate> readyUpdates=new();
 internal Func<string,CancellationToken,Task<MirrorCheckResult>> QueryMirror {get;init;}=MirrorChyan.CheckAsync;
 internal Func<Version,CancellationToken,Task<UpdateCheckResult>> QueryGithub {get;init;}=Updater.CheckAsync;
 string MirrorKeyFile=>Path.Combine(dir,"mirrorchyan.cdk");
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
   MirrorCdkNav.IsEnabled=enabled;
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

 async void CheckForUpdates(object sender,RoutedEventArgs e){
   if(!CanCheck("GitHub"))return;
   await RunUpdateCheck("GitHub",CheckGithubAsync);
 }

 bool CanCheck(string source){
   if(job!=null){Say("当前任务结束后再检查更新");return false;}
   if(updateJob!=null || updateLaunching || DialogOpen)return false;
   if(!readyUpdates.TryGetValue(source,out var staged))return true;
   if(File.Exists(staged.ExecutablePath) && Directory.Exists(staged.PackageDirectory)){
     ShowReadyUpdate(staged);return false;
   }
   ForgetUpdate(source);
   return true;
 }

 void ForgetUpdate(string source){
   readyUpdates.Remove(source);
   if(source==MirrorChyan.SourceName)MirrorLabel.Text="Mirror酱更新";
   else UpdateLabel.Text="GitHub 更新";
 }

 async void CheckMirrorUpdates(object sender,RoutedEventArgs e){
   if(!CanCheck(MirrorChyan.SourceName))return;
   string cdk=MirrorChyan.LoadCdk(MirrorKeyFile);
   await RunUpdateCheck(MirrorChyan.SourceName,ct=>CheckMirrorAsync(cdk,ct));
 }

 void OpenMirrorSettings(object sender,RoutedEventArgs e){
   if(job!=null){Say("当前任务结束后再设置 CDK");return;}
   if(updateJob!=null || updateLaunching || DialogOpen)return;
   Prompt("Mirror酱 CDK",
     "保存后，点击左侧「Mirror酱更新」即可直接查版本。留空也能查询，下载需要有效 CDK。\n\nCDK 由当前 Windows 账户加密保存。点击「清空」后保存即可移除。获取下载链接会消耗当日额度。",
     "保存",ApplyMirrorSettings,mirrorInput:true);
 }

 void ClearMirrorCdk(object sender,RoutedEventArgs e){
   MirrorCdk.Clear();
   MirrorCdk.Focus();
 }

 void ApplyMirrorSettings(){
   string cdk=MirrorCdk.Password.Trim();
   MirrorCdk.Clear();
   try{MirrorChyan.SaveCdk(cdk,MirrorKeyFile);}
   catch(Exception ex){
     Prompt("无法保存 CDK",UpdateError(ex)+"\n\n当前设置未改变。","知道了");
     return;
   }
   Say(cdk.Length==0?"已清除 Mirror酱 CDK":"已保存 Mirror酱 CDK，点击「Mirror酱更新」即可查版本");
 }

 void OpenMirrorSite(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){
   try{Process.Start(new ProcessStartInfo(MirrorChyan.ProjectUrl){UseShellExecute=true});}
   catch(Exception ex){Say("无法打开浏览器："+ex.Message);}
   e.Handled=true;
 }

 async Task RunUpdateCheck(string source,Func<CancellationToken,Task> check){
   using var cts=new CancellationTokenSource();
   updateJob=cts;
   SetUpdateControls(false);
   Say($"正在检查 {source} 更新");
   Prompt(source+" 更新",$"正在查询 {source} 最新正式版…\n\n当前版本 v{Updater.CurrentText}","取消");
   try{
     await check(cts.Token);
   }catch(OperationCanceledException) when(cts.IsCancellationRequested){}
   catch(Exception ex){
     if(cts.IsCancellationRequested)return;
     string message=UpdateError(ex);
     Say(source+" 检查失败："+message.Replace('\n',' '));
     if(source==MirrorChyan.SourceName)ShowUpdateDialog("Mirror酱 检查失败",message,"好的",null);
     else {
       Dismiss(this,new RoutedEventArgs());
       ShowGithubFailure("GitHub 检查失败",message);
     }
   }finally{
     updateJob=null;
     SetUpdateControls(true);
   }
 }

 void ShowGithubFailure(string title,string message){
   Prompt(title,message+"\n\n可前往 Mirror酱 下载星奏，或输入 CDK 使用应用内加速。当前程序未改动。",
     "设置 CDK",()=>OpenMirrorSettings(this,new RoutedEventArgs()));
   MirrorLink.Visibility=Visibility.Visible;
 }

 async Task CheckGithubAsync(CancellationToken ct){
   var result=await QueryGithub(Updater.Current,ct);
   ct.ThrowIfCancellationRequested();
   if(result.Update is { } info)ShowUpdateFound(info);
   else ShowUpToDate(result.Latest,"GitHub");
 }

 async Task CheckMirrorAsync(string cdk,CancellationToken ct){
   var mirror=await QueryMirror(cdk,ct);
   ct.ThrowIfCancellationRequested();
   if(!mirror.Ok){
     Say($"Mirror酱 检查失败（{mirror.Code}）");
     if(mirror.IsCdkIssue)
       ShowUpdateDialog("Mirror酱 CDK 不可用",mirror.Message,"修改 CDK",()=>OpenMirrorSettings(this,new RoutedEventArgs()));
     else ShowUpdateDialog("Mirror酱 检查失败",mirror.Message,"好的",null);
     return;
   }
   if(mirror.Latest<=Updater.Current){ShowUpToDate(mirror.Latest,MirrorChyan.SourceName);return;}
   if(cdk.Length>0 && mirror.HasDownload){ShowUpdateFound(BuildMirrorUpdate(mirror));return;}
   string version=Updater.FormatVersion(mirror.Latest);
   string reason=cdk.Length==0?"填写有效 CDK 后即可从 Mirror酱 下载。":"Mirror酱 暂未提供可校验的完整包，请稍后重试。";
   Say($"Mirror酱 发现新版本 v{version}");
   ShowUpdateDialog($"发现新版本 v{version}",reason+"\n\n"+Updater.FormatReleaseNotes(mirror.Notes),
     cdk.Length==0?"填写 CDK":"好的",cdk.Length==0?()=>OpenMirrorSettings(this,new RoutedEventArgs()):null);
   MirrorLink.Visibility=Visibility.Visible;
 }

 static UpdateInfo BuildMirrorUpdate(MirrorCheckResult mirror){
   string version=Updater.FormatVersion(mirror.Latest);
   string tag="v"+version;
   return new UpdateInfo(mirror.Latest,tag,"星奏 v"+version,mirror.Notes,MirrorChyan.ProjectUrl,"StarKeys-"+tag+"-win-x64.zip",mirror.Size!.Value,mirror.DownloadUrl!,mirror.Sha256,MirrorChyan.SourceName);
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
     ?$"当前版本 v{current} 已是 {source} 上的最新正式版。"
     :$"{source} 暂无比 v{current} 更新的版本。";
   Say(text);
   ShowUpdateDialog("无需更新",text,"好的",null);
 }

 void ShowUpdateFound(UpdateInfo info){
   Say($"{info.Source} 发现新版本 v{Updater.FormatVersion(info.Version)}");
   string notes=Updater.FormatReleaseNotes(info.Notes);
   string via=info.Source==MirrorChyan.SourceName?"由 Mirror酱 提供下载":"由 GitHub 发布";
   string text=$"当前版本 v{Updater.CurrentText}  →  最新正式版 v{Updater.FormatVersion(info.Version)}\n"
     +$"{info.Title}\n更新包 {FormatSize(info.Size)} · {via}\n\n{notes}\n\n"
     +"下载完成后会自动校验 SHA-256 并解压；只有点击「立即更新」才会替换当前程序。";
   ShowUpdateDialog($"发现新版本 v{Updater.FormatVersion(info.Version)}",text,"下载并更新",()=>BeginDownload(info));
   if(info.Source==MirrorChyan.SourceName)MirrorLink.Visibility=Visibility.Visible;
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
     updateJob=null;readyUpdates[info.Source]=staged;
     if(info.Source==MirrorChyan.SourceName)MirrorLabel.Text="安装 · Mirror酱";
     else UpdateLabel.Text="安装 · GitHub";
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
       Prompt("Mirror酱 下载未完成",message+"\n\n请重新检查以获取新的下载链接。","好的");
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
   string text=$"星奏 v{version} 已从 {staged.Release.Source} 下载并通过校验。\n\n"
     +"点击「立即更新」后，星奏会自动关闭，替换程序目录中的文件，然后重新打开新版本。\n\n"
     +"个人曲谱保存在单独的 %LOCALAPPDATA%\\StarKeys 目录，不会被替换。重启会结束正在进行的试听；音乐地砖的未导出编辑不会保留。";
   Prompt("更新已就绪",text,"立即更新",()=>InstallUpdate(staged));
 }

 void InstallUpdate(StagedUpdate staged){
   if(updateLaunching)return;
   if(job!=null){
     Prompt("暂时无法更新","请先停止当前任务，再点击对应的更新入口安装已下载的版本。","知道了");
     return;
   }
   if(!File.Exists(staged.ExecutablePath) || !Directory.Exists(staged.PackageDirectory)){
     ForgetUpdate(staged.Release.Source);
     Prompt("更新文件已不存在","已下载的更新文件已被清理，请重新检查并下载。","知道了");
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
