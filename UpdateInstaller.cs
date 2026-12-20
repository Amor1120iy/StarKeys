using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using System.Windows;

// The staged StarKeys.exe doubles as the update helper (--apply-update), so no script or extra binary is needed.
static class UpdateInstaller {
 sealed record PackageFile(string Source,string Relative,string Destination,string Backup);

 internal static Process Launch(StagedUpdate staged,Version current,string? installExe=null,int? oldProcessId=null){
   installExe=Path.GetFullPath(installExe??Environment.ProcessPath??throw new UpdateException("无法确定星奏的安装位置，请直接运行 StarKeys.exe 后再更新。"));
   string? installDir=Path.GetDirectoryName(installExe);
   if(installDir is null || !Path.GetFileName(installExe).Equals("StarKeys.exe",StringComparison.OrdinalIgnoreCase))
     throw new UpdateException("无法确定星奏的安装位置，请直接运行 StarKeys.exe 后再更新。");
   if(!Directory.Exists(installDir) || !File.Exists(installExe))throw new UpdateException("星奏的安装目录已不存在，请重新下载完整版本。");
   if(!File.Exists(staged.ExecutablePath) || !Directory.Exists(staged.PackageDirectory))throw new UpdateException("已下载的更新文件不在了，请重新检查更新。");
   string work=Path.GetFullPath(staged.WorkDirectory).TrimEnd(Path.DirectorySeparatorChar);
   string package=Path.GetFullPath(staged.PackageDirectory).TrimEnd(Path.DirectorySeparatorChar);
   if(package.Equals(Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase))
     throw new UpdateException("更新暂存目录与安装目录相同，请重新检查更新。");
   int pid=oldProcessId??Environment.ProcessId;
   bool elevate=!CanWrite(installDir);
   string arguments=string.Join(" ",new[]{"--apply-update",work,installExe,Updater.FormatVersion(current),pid.ToString(CultureInfo.InvariantCulture)}.Select(QuoteArgument));
   var start=new ProcessStartInfo{
     FileName=staged.ExecutablePath,Arguments=arguments,WorkingDirectory=package,UseShellExecute=true
   };
   if(elevate)start.Verb="runas";
   try{
     var process=Process.Start(start)??throw new UpdateException("未能启动更新助手。");
     Updater.Log($"已启动更新助手 PID={process.Id}，目标 v{Updater.FormatVersion(staged.Release.Version)}，管理员权限={elevate}");
     return process;
   }catch(Win32Exception ex) when(ex.NativeErrorCode==1223){
     throw new UpdateException("已取消管理员授权，未安装更新。程序目录需要管理员权限才能替换文件。",ex);
   }catch(Win32Exception ex){
     throw new UpdateException("无法启动更新助手："+ex.Message,ex);
   }
 }

 static bool CanWrite(string directory){
   try{
     using var probe=new FileStream(Path.Combine(directory,".starkeys-write-test-"+Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
     return true;
   }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException){return false;}
 }

 // Windows command-line quoting (CommandLineToArgvW rules).
 internal static string QuoteArgument(string argument){
   if(argument.Length==0)return "\"\"";
   if(!argument.Any(c=>char.IsWhiteSpace(c)||c=='"'))return argument;
   var result=new StringBuilder("\"");
   int slashes=0;
   foreach(char c in argument){
     if(c=='\\'){slashes++;continue;}
     if(c=='"'){
       result.Append('\\',slashes*2+1).Append('"');slashes=0;continue;
     }
     if(slashes>0){result.Append('\\',slashes);slashes=0;}
     result.Append(c);
   }
   if(slashes>0)result.Append('\\',slashes*2);
   return result.Append('"').ToString();
 }

 internal static int Apply(string workDirectory,string installExe,string oldVersion,string oldProcessId){
   try{
     workDirectory=Path.GetFullPath(workDirectory);
     installExe=Path.GetFullPath(installExe);
     string? stageExe=Environment.ProcessPath;
     if(stageExe is null)throw new UpdateException("更新助手无法确定自己的位置。");
     stageExe=Path.GetFullPath(stageExe);
     string? stageDirectory=Path.GetDirectoryName(stageExe);
     string? installDirectory=Path.GetDirectoryName(installExe);
     if(stageDirectory is null || installDirectory is null || !IsWithin(workDirectory,stageDirectory))
       throw new UpdateException("更新暂存目录无效，请重新下载更新。");
     if(!Path.GetFileName(installExe).Equals("StarKeys.exe",StringComparison.OrdinalIgnoreCase) || !Directory.Exists(installDirectory))
       throw new UpdateException("星奏的安装目录无效，请重新下载完整版本。");
     if(!int.TryParse(oldProcessId,NumberStyles.None,CultureInfo.InvariantCulture,out int pid) || pid<=0 || pid==Environment.ProcessId)
       throw new UpdateException("无法识别要替换的星奏进程。");
     Updater.Log($"开始安装：{oldVersion} -> {Updater.CurrentText}，PID={pid}，助手={stageExe}");
     if(!WaitForExit(pid))throw new UpdateException("旧版星奏未能在 20 秒内退出，更新已取消。请关闭星奏后重试。");

     var files=ListFiles(stageDirectory,installDirectory,workDirectory);
     var helper=files.SingleOrDefault(f=>string.Equals(f.Source,stageExe,StringComparison.OrdinalIgnoreCase));
     if(helper is null || !string.Equals(helper.Destination,installExe,StringComparison.OrdinalIgnoreCase))
       throw new UpdateException("更新包目录不完整，请重新下载更新。");

     string backupDirectory=Path.Combine(workDirectory,"backup");
     Directory.CreateDirectory(backupDirectory);
     foreach(var file in files.Where(f=>File.Exists(f.Destination))){
       string? parent=Path.GetDirectoryName(file.Backup);
       if(parent is not null)Directory.CreateDirectory(parent);
       File.Copy(file.Destination,file.Backup,true);
     }

     var touched=new List<PackageFile>();
     try{
       foreach(var file in files){
         string? parent=Path.GetDirectoryName(file.Destination);
         if(parent is not null)Directory.CreateDirectory(parent);
         touched.Add(file);
         if(File.Exists(file.Destination)){
           var attributes=File.GetAttributes(file.Destination);
           if((attributes&FileAttributes.ReadOnly)!=0)File.SetAttributes(file.Destination,attributes&~FileAttributes.ReadOnly);
         }
         File.Copy(file.Source,file.Destination,true);
       }
       Updater.Log($"已写入 {touched.Count} 个文件");
       LaunchInstalled(installExe,installDirectory,oldVersion,workDirectory);
       Updater.Log("新版本已启动");
       return 0;
     }catch(Exception failure){
       Updater.Log("安装未完成，正在恢复旧文件："+failure);
       var errors=Rollback(touched);
       string message=failure is UpdateException?failure.Message:"替换程序文件失败："+failure.Message;
       message+=errors.Count==0
         ?"\n\n旧版本文件已恢复，可以重新打开星奏。"
         :"\n\n部分旧文件未能恢复："+string.Join("；",errors)+"\n请重新下载完整版本并手动替换。";
       Fail(message);
       return 1;
     }
   }catch(Exception ex){
     string message=ex is UpdateException?ex.Message:"更新失败："+ex.Message+"\n\n旧版本文件未被替换，可以重新打开星奏。";
     Updater.Log("更新失败："+ex);
     Fail(message);
     return 1;
   }
 }

 static List<PackageFile> ListFiles(string stageDirectory,string installDirectory,string workDirectory){
   var result=new List<PackageFile>();
   foreach(string source in Directory.EnumerateFiles(stageDirectory,"*",SearchOption.AllDirectories)){
     string relative=Path.GetRelativePath(stageDirectory,source);
     if(relative.StartsWith("..",StringComparison.Ordinal) || Path.IsPathRooted(relative))throw new UpdateException("更新包目录无效，请重新下载更新。");
     string destination=Path.GetFullPath(Path.Combine(installDirectory,relative));
     string backup=Path.GetFullPath(Path.Combine(workDirectory,"backup",relative));
     if(!IsWithin(installDirectory,destination) || !IsWithin(Path.Combine(workDirectory,"backup"),backup))
       throw new UpdateException("更新包目录无效，请重新下载更新。");
     result.Add(new PackageFile(source,relative,destination,backup));
   }
   if(result.Count==0)throw new UpdateException("更新包目录为空，请重新下载更新。");
   // Put the executable last so documents and resources are already in place before it is replaced.
   return result.OrderBy(f=>Path.GetFileName(f.Destination).Equals("StarKeys.exe",StringComparison.OrdinalIgnoreCase)?1:0).ToList();
 }

 static bool WaitForExit(int pid){
   try{
     using var process=Process.GetProcessById(pid);
     if(process.Id==Environment.ProcessId)return false;
     return process.WaitForExit(20000) && process.HasExited;
   }catch(ArgumentException){return true;}
   catch(InvalidOperationException){return true;}
 }

 static List<string> Rollback(List<PackageFile> touched){
   var errors=new List<string>();
   foreach(var file in touched.AsEnumerable().Reverse()){
     try{
       if(File.Exists(file.Backup)){
         if(File.Exists(file.Destination)){
           var attributes=File.GetAttributes(file.Destination);
           if((attributes&FileAttributes.ReadOnly)!=0)File.SetAttributes(file.Destination,attributes&~FileAttributes.ReadOnly);
         }
         File.Copy(file.Backup,file.Destination,true);
       }else if(File.Exists(file.Destination))File.Delete(file.Destination);
     }catch(Exception ex){errors.Add(Path.GetFileName(file.Destination)+"："+ex.Message);}
   }
   return errors;
 }

 static void LaunchInstalled(string executable,string directory,string oldVersion,string workDirectory){
   string[] launchArguments={"--updated-from",oldVersion,"--cleanup-update",workDirectory};
   if(DesktopLaunch.Elevated()){
     if(DesktopLaunch.Open(launchArguments,executable,directory))return;
     Updater.Log("通过桌面启动新版本失败，改为直接启动");
   }
   string arguments=string.Join(" ",new[]{"--desktop"}.Concat(launchArguments).Select(QuoteArgument));
   var start=new ProcessStartInfo{FileName=executable,Arguments=arguments,WorkingDirectory=directory,UseShellExecute=true};
   try{
     if(Process.Start(start) is null)throw new UpdateException("系统没有启动新版本的星奏。");
   }catch(Win32Exception ex){throw new UpdateException("新版本已写入，但无法自动打开："+ex.Message,ex);}
 }

 static bool IsWithin(string root,string path){
   string boundary=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
   return Path.GetFullPath(path).StartsWith(boundary,StringComparison.OrdinalIgnoreCase);
 }

 static void Fail(string message){
   try{MessageBox.Show(message,"星奏更新",MessageBoxButton.OK,MessageBoxImage.Warning);}catch{}
 }
}
