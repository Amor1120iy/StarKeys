using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

// Only game playback runs in this process. Files, decoding and drag/drop stay in Studio.
static class Performer {
 internal record Request(long Window,int Mode,bool Test,bool Physical,bool Legato,double Speed, Note[] Notes);
 [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
 [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(nint process,uint access,out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);
 static NamedPipeServerStream? channel;
 static StreamWriter? writer;
 static StreamReader? reader;
 static Process? worker;
 static string Address(Guid id)=>"StarKeys.Performance."+id.ToString("N");
 internal static bool Ready=>worker is {HasExited:false} && channel?.IsConnected==true;
 internal static void Close(){
   channel?.Dispose();worker?.Dispose();
   channel=null;worker=null;writer=null;reader=null;
 }
 internal static async Task Connect(CancellationToken ct,bool elevate=true){
   if(Ready)return;
   Close();
   var id=Guid.NewGuid();
   try{
     channel=new NamedPipeServerStream(Address(id),PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
     var info=new ProcessStartInfo(Environment.ProcessPath!){
       UseShellExecute=elevate,WorkingDirectory=AppContext.BaseDirectory,
       Arguments=$"--perform {id:N} {Environment.ProcessId}"
     };
     if(elevate)info.Verb="runas";
     worker=Process.Start(info)??throw new Exception("未启动演奏进程");
     using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
     limit.CancelAfter(12000);
     await channel.WaitForConnectionAsync(limit.Token);
     if(!GetNamedPipeClientProcessId(channel.SafePipeHandle,out var pid)||pid!=worker.Id)throw new Exception("无法确认演奏进程");
     reader=new(channel);writer=new(channel){AutoFlush=true};
     var hello=await reader.ReadLineAsync(limit.Token);
     if(hello!="ready")throw new Exception("演奏连接失败 · "+(hello??"组件已退出，请重新开始"));
   }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
     Close();throw new TimeoutException("连接演奏组件超时，请重新开始");
   }catch(System.ComponentModel.Win32Exception ex)when(ex.NativeErrorCode==1223){
     Close();throw new Exception("已取消授权。请重新开始，并在 Windows 提示中允许演奏组件运行。");
   }catch{Close();throw;}
 }
 internal static async Task<int> Send(Request request,Action<int> mark,CancellationToken ct){
   if(!Ready)throw new Exception("演奏进程已关闭，请重新启动任务");
   try{
     ct.ThrowIfCancellationRequested();
     await writer!.WriteLineAsync(JsonSerializer.Serialize(request));
     while(true){
       string line=await reader!.ReadLineAsync(ct)??throw new IOException("演奏进程已断开");
       if(line.StartsWith("error "))throw new Exception(line[6..]);
       if(line.StartsWith("done "))return int.Parse(line[5..]);
       if(int.TryParse(line,out int index) && index>=0 && index<request.Notes.Length)mark(index);
     }
   }catch{Close();throw;}
 }
 internal static async Task Serve(Guid id,int parent){
   try{
     using var pipe=new NamedPipeClientStream(".",Address(id),PipeDirection.InOut,PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Identification);
     var step="连接主窗口";
     try{
     await pipe.ConnectAsync(9000);
     step="核对进程";
     if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)||pid!=parent)throw new IOException("主窗口进程不匹配");
     step="验证用户";
     using var source=Process.GetProcessById(parent);
     // Compare user SIDs, since elevation can change the default owner SID to Administrators.
     if(!OpenProcessToken(source.Handle,8,out var token))throw new IOException("无法读取主窗口用户");
     using(token)
     using(var owner=new System.Security.Principal.WindowsIdentity(token.DangerousGetHandle()))
     using(var self=System.Security.Principal.WindowsIdentity.GetCurrent())
       if(owner.User==null || owner.User!=self.User)throw new IOException("请使用同一账户授权演奏");
     if(!string.Equals(source.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))throw new IOException("主窗口与演奏组件版本路径不一致");
     using var input=new StreamReader(pipe);using var output=new StreamWriter(pipe){AutoFlush=true};
     await output.WriteLineAsync("ready");
     step="演奏";
     while(await input.ReadLineAsync() is string line){
       try{
         var r=JsonSerializer.Deserialize<Request>(line)!;nint h=(nint)r.Window;
         if(h==0 || !Stage.Windows().Any(w=>w.Handle==h) || r.Mode is <0 or >1 ||
            r.Speed is <.5 or >1.5 || r.Notes.Length>25000 ||
            r.Notes.Any(n=>n.Key is <0 or >6 || n.Ms is <0 or >901000 || n.Length is <1 or >901000))
           throw new Exception("请重新选择游戏窗口与曲目");
         if(Stage.Scan(h)!=r.Mode)throw new Exception("乐器已切换");
         using var stop=new CancellationTokenSource();
         async Task Watch(){
           try{
             while(!stop.IsCancellationRequested){
               if(source.HasExited || pipe.SafePipeHandle.IsClosed || !PeekNamedPipe(pipe.SafePipeHandle,0,0,0,0,0)){
                 stop.Cancel();return;
               }
               await Task.Delay(25,stop.Token);
             }
           }catch(OperationCanceledException){}
         }
         var watch=Watch();int result;
         try{
           if(r.Test)result=await Stage.Test(h,r.Physical,stop.Token)?1:0;
           else result=await Stage.Play(h,r.Notes,r.Mode,r.Speed,i=>output.WriteLine(i),stop.Token,r.Physical,r.Legato);
         }finally{stop.Cancel();await watch;}
         await output.WriteLineAsync($"done {result}");
       }catch(Exception ex){await output.WriteLineAsync("error "+ex.Message.ReplaceLineEndings(" "));return;}
     }
     }catch(Exception ex){
       Environment.ExitCode=11;
       if(pipe.IsConnected && step!="演奏"){using var msg=new StreamWriter(pipe){AutoFlush=true};await msg.WriteLineAsync(step+" · "+ex.Message.ReplaceLineEndings(" "));}
     }
   }catch(IOException){}catch(TimeoutException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(System.ComponentModel.Win32Exception){}
 }
 [DllImport("kernel32.dll")] static extern bool PeekNamedPipe(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,nint buffer,uint size,nint read,nint available,nint left);
}
