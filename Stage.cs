using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Diagnostics;

record Target(nint Handle,string Title){
 public override string ToString()=>Title;
}
static class Stage {
 [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
 [DllImport("user32.dll")] static extern bool GetClientRect(nint h,out Rectangle rect);
 [DllImport("user32.dll")] static extern bool ClientToScreen(nint h,ref Point p);
 [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
 [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint n,Input[] input,int size);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
 [StructLayout(LayoutKind.Explicit,Size=40)]
 struct Input{
   [FieldOffset(0)] public uint type;
   [FieldOffset(8)] public ushort vk;
   [FieldOffset(10)] public ushort scan;
   [FieldOffset(12)] public uint flags;
 }
 public static List<Target> Windows(){
   var targets=new List<Target>();
   foreach(var p in Process.GetProcesses())using(p)try{
     if(p.Id!=Environment.ProcessId && p.MainWindowHandle!=0 && p.MainWindowTitle.Length>0)
       if(p.ProcessName.Equals("PetitPlanet",StringComparison.OrdinalIgnoreCase))
         targets.Add(new(p.MainWindowHandle,p.MainWindowTitle));
   }catch{}
   return targets.OrderByDescending(t=>t.Title.Contains("星布谷地")||t.Title.Contains("Petit Planet",StringComparison.OrdinalIgnoreCase)).ToList();
 }
 static byte[] Load(){
   using var stream=typeof(Stage).Assembly.GetManifestResourceStream("StarKeys.keys.bin")!;
   var bytes=new byte[32032];stream.ReadExactly(bytes);return bytes;
 }
 static readonly byte[] template=Load();
 // Only use the bottom strip of the client area. Compare normalized glyphs with both banks.
 public static int Detect(Bitmap src,int fullHeight,int top){
   int width=src.Width,height=src.Height;
   var pixels=new byte[width*height*4];
   var bits=src.LockBits(new(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
   Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);src.UnlockBits(bits);
   double best=0;int result=-1;
   foreach(double s in new[]{width/1920.0,fullHeight/1080.0}.Distinct()){
     foreach(double cy in new[]{fullHeight-190*s,fullHeight*890.0/1080}.Distinct())
     for(int dy=-12;dy<=12;dy+=3){
       int y0=(int) Math.Round(cy+dy*s)-top;
       if(y0<45*s || y0+45*s>=height || width<1130*s)continue;
       double[] scores=new double[2];int[] votes=new int[2];
       for(int k=0;k<7;k++){
         double x0=width*.5+(k-3)*170.4*s;
         double sum=0,sq=0;double[] cross=new double[2],ts=new double[2],tt=new double[2];int count=0;
         for(int j=0;j<44;j+=2)for(int i=0;i<52;i+=2){
           int x=(int)Math.Round(x0+(2*i-52)*s),y=(int)Math.Round(y0+(2*j-44)*s);
           double v=pixels[(y*width+x)*4+1];sum+=v;sq+=v*v;count++;
           for(int b=0;b<2;b++){
             double t=template[((b*7+k)*44+j)*52+i];ts[b]+=t;tt[b]+=t*t;cross[b]+=t*v;
           }
         }
         for(int b=0;b<2;b++){
           double corr=(cross[b]-ts[b]*sum/count)/Math.Sqrt(Math.Max(1,(tt[b]-ts[b]*ts[b]/count)*(sq-sum*sum/count)));
           scores[b]+=corr;if(corr>.52)votes[b]++;
         }
       }
       for(int b=0;b<2;b++)if(votes[b]>=5 && scores[b]>4 && scores[b]>best && scores[b]-scores[1-b]>1){
         best=scores[b];result=1-b;
       }
     }
   }
   return result;
 }
 public static void Check(nint h){
   if(h==0 || h!=GetForegroundWindow())throw new Exception("目标窗口未在前台，已停止");
   foreach(int key in new[]{16,17,18,91,92,27})
     if(GetAsyncKeyState(key)<0)throw new Exception("检测到修饰键或 Esc，已停止");
 }
 public static int Scan(nint h,int key=-1,Action<double>? measure=null){
   Check(h);Point origin=new();
   if(!GetClientRect(h,out var r)||!ClientToScreen(h,ref origin)||r.Width<640 || r.Height<360)throw new Exception("请放大游戏窗口");
   int top=(int)(r.Height*.68);
   using var img=new Bitmap(r.Width,r.Height-top);
   using(var g=Graphics.FromImage(img))g.CopyFromScreen(origin.X,origin.Y+top,0,0,img.Size);
   if(key>=0){
     double sum=0;
     for(int j=-3;j<=3;j++)for(int i=-4;i<=4;i++){
       var c=img.GetPixel((int)((960+(key-3)*170.4+10*i)*r.Width/1920),(890+10*j)*r.Height/1080-top);
       sum+=c.R-c.B;
     }
     measure?.Invoke(sum/63);
   }
   int mode=Detect(img,r.Height,top);Check(h);
   if(mode<0)throw new Exception("未识别到乐器，请打开七键演奏界面并保持无遮挡");
   return mode;
 }
 public static void Key(int k,bool up,bool physical=true){
   var input=new Input{type=1,flags=up?2u:0u};
   if(physical){input.scan=(ushort)(k<4?30+k:36+k-4);input.flags|=8;}
   else input.vk=Music.Keys[k];
   if(SendInput(1,[input],40)!=1)throw new Exception($"Windows 未接受按键（{Marshal.GetLastWin32Error()}）。请确认星奏和游戏权限一致");
 }
 public static async Task<bool> Test(nint h,bool physical,CancellationToken ct){
   double baseline=0;
   Scan(h,0,x=>baseline=x);
   if(baseline>70)throw new Exception("请先松开 A 键再试");
   ct.ThrowIfCancellationRequested();Check(h);
   Key(0,false,physical);
   try{
     for(int j=0;j<5;j++){
       await Task.Delay(60,ct);
       double color=0;Scan(h,0,x=>color=x);
       if(color>baseline+45)return true;
     }
     return false;
   }finally{Key(0,true,physical);}
 }
 public static async Task<int> Play(nint h,Note[] notes,int mode,double speed,Action<int> show,CancellationToken ct,bool physical,bool legato){
   using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
   async Task Monitor(){
     try{
       while(true){
         await Task.Delay(300,stop.Token).ConfigureAwait(false);
         if(Scan(h)!=mode)throw new Exception("乐器已切换，演奏停止");
       }
     }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
     catch{stop.Cancel();throw;}
   }
   var monitor=Monitor();
   try{
     return await Task.Factory.StartNew(
       ()=>Rhythm.Run(notes,mode,speed,legato,()=>Check(h),(k,up)=>Key(k,up,physical),show,stop.Token),
       stop.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
   }finally{
     stop.Cancel();
     await monitor;
   }
 }
}
