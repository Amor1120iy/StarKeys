using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

static class Rhythm {
 // Durations in playback milliseconds. Keep the original attacks and phrase breaks.
 public static double Hold(Note[] notes,int i,int mode,double speed,bool legato){
   var n=notes[i];
   double written=n.Length/speed;
   bool next=i+1<notes.Length;
   if(!next)return mode==0?written:Math.Min(100,written);
   int delta=notes[i+1].Ms-n.Ms;
   double interval=delta/speed;
   bool repeat=n.Key==notes[i+1].Key;
   double gap=repeat?Math.Clamp(interval*.15,23,38):Math.Clamp(interval*.045,5,13);
   gap=Math.Min(gap,interval*.45);
   double cap=interval-gap;
   if(mode==1)return Math.Min(cap,Math.Clamp(interval*.45,50,100));
   if(legato && delta<=375 && delta-n.Length<=200 && n.Length>=delta*.30)
     written=Math.Max(written,interval*(repeat?.84:.93));
   return Math.Max(0,Math.Min(written,cap));
 }

 sealed class Timer:IDisposable {
   [DllImport("kernel32.dll",EntryPoint="CreateWaitableTimerExW")]
   static extern SafeWaitHandle Create(nint attributes,nint name,uint flags,uint access);
   [DllImport("kernel32.dll",EntryPoint="SetWaitableTimer")]
   static extern bool Set(SafeWaitHandle timer,ref long due,int period,nint callback,nint state,bool resume);
   [DllImport("kernel32.dll")]
   static extern uint WaitForSingleObject(SafeWaitHandle timer,uint timeout);
   readonly SafeWaitHandle timer=Create(0,0,2,0x100002);
   readonly Stopwatch clock=Stopwatch.StartNew();
   public double Now=>clock.Elapsed.TotalMilliseconds;
   public void Until(double target,Action check,CancellationToken ct){
     while(true){
       ct.ThrowIfCancellationRequested();check();
       double left=target-Now;
       if(left<=0)return;
       if(left<.45){
         while(Now<target)Thread.SpinWait(12);
         ct.ThrowIfCancellationRequested();check();return;
       }
       long ticks=-(long)(Math.Min(15,left-.3)*10000);
       if(timer.IsInvalid || !Set(timer,ref ticks,0,0,0,false) || WaitForSingleObject(timer,25)==uint.MaxValue)
         Thread.Sleep(1);
     }
   }
   public void Dispose()=>timer.Dispose();
 }
 public static int Run(Note[] notes,int mode,double speed,bool legato,Action check,Action<int,bool> send,Action<int> show,CancellationToken ct){
   using var timer=new Timer();
   int count=0;
   for(int i=0;i<notes.Length;i++){
     double start=notes[i].Ms/speed;
     double end=start+Hold(notes,i,mode,speed,legato);
     timer.Until(start,check,ct);
     // Skip stale notes after a stall rather than bunching them together.
     if(timer.Now>end-12 || timer.Now-start>160)continue;
     send(notes[i].Key,false);
     try{
       count++;show(i);
       timer.Until(end,check,ct);
     }finally{send(notes[i].Key,true);}
   }
   return count;
 }
}
