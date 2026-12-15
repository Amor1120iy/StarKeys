using System.Diagnostics;
using System.Runtime.InteropServices;

static class Access {
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out int pid);
 [DllImport("kernel32.dll")] static extern nint OpenProcess(int rights,bool inherit,int pid);
 [DllImport("advapi32.dll")] static extern bool OpenProcessToken(nint process,int rights,out nint token);
 [DllImport("advapi32.dll")] static extern bool GetTokenInformation(nint token,int kind,out int value,int size,out int length);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
 static bool? Elevated(int pid){
   var p=OpenProcess(4096,false,pid);
   if(p==0)return null;
   try{
     if(!OpenProcessToken(p,8,out var t))return null;
     try{return GetTokenInformation(t,20,out int value,4,out _)?value!=0:null;}
     finally{CloseHandle(t);}
   }finally{CloseHandle(p);}
 }
 public static bool Mismatch(nint h){
   GetWindowThreadProcessId(h,out int pid);
   return Elevated(Environment.ProcessId)==false && Elevated(pid)==true;
 }
}
