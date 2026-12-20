using System.Security.Principal;

static class DesktopLaunch {
 public static bool Elevated(){
   using var identity=WindowsIdentity.GetCurrent();
   return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
 }
 // Ask the existing desktop shell to open only this application with its normal user privileges.
 public static bool Open(string[] files,string? executable=null,string? workingDirectory=null){
   try{
     dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
     dynamic windows=shell.Windows();
     object loc=0,blank=null!;
     int hwnd=0;
     dynamic desktop=windows.FindWindowSW(ref loc,ref blank,8,ref hwnd,1);
     if(hwnd==0 || desktop==null)return false;
     string arguments="--desktop "+string.Join(" ",files.Where(f=>!f.Contains('"')).Select(f=>"\""+f+"\""));
     desktop!.Document.Application.ShellExecute(executable??Environment.ProcessPath!,arguments,workingDirectory??AppContext.BaseDirectory,"open",1);
     return true;
   }catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);return false;}
 }
}
