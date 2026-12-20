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

 async void CheckForUpdates(object sender,RoutedEventArgs e){
   if(job!=null){Say("当前任务结束后再检查更新");return;}
   if(updateJob!=null || updateLaunching)return;
   if(readyUpdate is { } ready && File.Exists(ready.ExecutablePath) && Directory.Exists(ready.PackageDirectory)){ShowReadyUpdate(ready);return;}
   if(readyUpdate is not null){readyUpdate=null;UpdateLabel.Text="检查更新";}
   using var cts=new CancellationTokenSource();
   updateJob=cts;
   UpdateNav.IsEnabled=false;
   Say("正在检查 GitHub 更新");
   Prompt("检查更新",$"正在连接 GitHub，查询星奏的最新正式版…\n\n当前版本 v{Updater.CurrentText}","取消");
   try{
     var result=await Updater.CheckAsync(Updater.Current,cts.Token);
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
     updateJob=null;
     if(DialogOpen)Dismiss(this,new RoutedEventArgs());
     if(result.Update is { } info)ShowUpdateFound(info);
     else ShowUpToDate(result);
   }catch(OperationCanceledException){if(ReferenceEquals(updateJob,cts))updateJob=null;}
   catch(Exception ex){
     if(!ReferenceEquals(updateJob,cts) || cts.IsCancellationRequested)return;
     updateJob=null;
     if(DialogOpen)Dismiss(this,new RoutedEventArgs());
     string message=UpdateError(ex);
     Say("检查更新失败："+message.Replace('\n',' '));
     Prompt("无法检查更新",message+"\n\n当前版本 v"+Updater.CurrentText+" 仍可正常使用。","知道了");
   }finally{
     if(ReferenceEquals(updateJob,cts))updateJob=null;
     UpdateNav.IsEnabled=true;
   }
 }

 static string UpdateError(Exception ex)=>ex is UpdateException?ex.Message:"更新时出现意外问题："+ex.Message+"\n\n请稍后重试。";

 static string FormatSize(long bytes){
   if(bytes>=1024L*1024*1024)return $"{bytes/(1024.0*1024*1024):0.00} GB";
   if(bytes>=1024*1024)return $"{bytes/(1024.0*1024):0.0} MB";
   if(bytes>=1024)return $"{bytes/1024.0:0} KB";
   return bytes+" B";
 }

 void ShowUpToDate(UpdateCheckResult result){
   string current=Updater.FormatVersion(result.Current),latest=Updater.FormatVersion(result.Latest);
   string text=result.Latest==result.Current
     ?$"当前版本 v{current} 已是 GitHub 上最新的正式版，无需更新。"
     :$"当前版本 v{current} 比 GitHub 上最新的正式版 v{latest} 还要新，无需更新。";
   Prompt("已是最新版本",text+"\n\n以后想检查新版本，点击左下角的「检查更新」即可。","好的");
 }

 void ShowUpdateFound(UpdateInfo info){
   string notes=Updater.FormatReleaseNotes(info.Notes);
   string text=$"当前版本 v{Updater.CurrentText}  →  最新正式版 v{Updater.FormatVersion(info.Version)}\n"
     +$"{info.Title}\n更新包 {FormatSize(info.Size)} · 由 GitHub 发布\n\n{notes}\n\n"
     +"下载完成后会自动校验 SHA-256 并解压；只有点击「立即更新」才会替换当前程序。";
   Prompt($"发现新版本 v{Updater.FormatVersion(info.Version)}",text,"下载并更新",()=>BeginDownload(info));
 }

 async void BeginDownload(UpdateInfo info){
   using var cts=new CancellationTokenSource();
   updateJob=cts;
   UpdateNav.IsEnabled=false;
   Say("开始下载更新 v"+Updater.FormatVersion(info.Version));
   Prompt($"正在下载 v{Updater.FormatVersion(info.Version)}",$"正在连接 GitHub 下载更新包…\n\n更新包约 {FormatSize(info.Size)}，下载完成后会自动校验并解压。","取消下载",()=>{});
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
     Prompt("更新未完成",message+"\n\n当前版本 v"+Updater.CurrentText+" 未受影响，可以稍后重试。","知道了");
   }finally{
     if(ReferenceEquals(updateJob,cts))updateJob=null;
     UpdateNav.IsEnabled=true;
   }
 }

 void ShowUpdateProgress(UpdateInfo info,UpdateProgress p){
   if(!DialogOpen)return;
   int percent=p.Total>0?(int)Math.Clamp(p.Done*100/p.Total,0,100):0;
   UpdateProgress.Value=percent;
   if(p.Phase==UpdatePhase.Downloading){
     Explanation.Text=$"正在从 GitHub 下载更新包…\n\n已下载 {FormatSize(p.Done)} / {FormatSize(p.Total)}（{percent}%）\n\n下载完成后会自动校验 SHA-256 并解压。请保持网络连接。";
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
     UpdateNav.IsEnabled=true;
     Say("无法启动更新："+message.Replace('\n',' '));
     Prompt("无法启动更新",message+"\n\n当前版本 v"+Updater.CurrentText+" 未受影响。","知道了");
   }
 }
}
