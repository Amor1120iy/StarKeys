using System.Drawing;
using NAudio.Wave;
static class Checks {
 static void CheckControls(Studio ui,System.Windows.FrameworkElement content,List<string> log){
   var w=ui.Library.Items.Count;
   for(int i=1;i<=18;i++)ui.Library.Items.Add(Duet.Reference with{Name=$"示例曲谱 {i:00} · 一段长标题用于测试"});
   ui.Mode.SelectedIndex=2;ui.Speed.SelectedIndex=3;
   ui.AutoArrange.IsChecked=false;ui.Mix.IsChecked=false;
   ui.Sheet.SelectedIndex=3;
   foreach(var (width,height) in new[]{(1044,670),(1152,722)}){
     content.Measure(new System.Windows.Size(width,height));
     content.Arrange(new System.Windows.Rect(0,0,width,height));
     content.UpdateLayout();
     if(ui.Track.SelectedIndex!=1||ui.Pads.Children.Count!=7||ui.Sheet.ActualHeight<60||ui.History.ActualHeight<28)
       throw new Exception("layout clipped");
     var surface=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
     surface.Render(content);
     var image=new System.Windows.Media.Imaging.PngBitmapEncoder();
     image.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(surface));
     using var stream=File.Create($"layout-{width}.png");image.Save(stream);
     log.Add($"Layout {width}x{height}: preview {ui.Sheet.ActualHeight}, row {ui.Sheet.Tag}, log {ui.History.ActualHeight}");
   }
   while(ui.Library.Items.Count>w)ui.Library.Items.RemoveAt(w);
   ui.Mode.SelectedIndex=0;ui.Track.SelectedIndex=0;ui.Speed.SelectedIndex=2;
   ui.AutoArrange.IsChecked=true;ui.Mix.IsChecked=true;
   content.Measure(new System.Windows.Size(1160,754));content.Arrange(new System.Windows.Rect(0,0,1160,754));content.UpdateLayout();
 }
 public static void Run(string[] args){
   var log=new List<string>();
   try{
     var temp=Path.Combine(Path.GetTempPath(),"StarKeys-test-"+Guid.NewGuid());
     var ui=new Studio(temp);ui.Measure(new System.Windows.Size(1160,754));ui.Arrange(new System.Windows.Rect(0,0,1160,754));ui.UpdateLayout();
     if(!ui.Library.Items.Cast<Song>().Select(x=>x.Name).SequenceEqual(new[]{"团子大家族","小星星"}) ||
        Duet.Reference.Melody.Length!=532 || Duet.Reference.Chords.Length!=155)throw new Exception("default library");
     foreach(int i in new[]{1,0}){
       ui.Library.SelectedIndex=i;
       if(ui.Delete.IsEnabled)throw new Exception("builtin removable");
     }
     log.Add("Two builtins verified");
     var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(1160,754,96,96,System.Windows.Media.PixelFormats.Pbgra32);
     var content=(System.Windows.FrameworkElement)ui.Content;content.Measure(new System.Windows.Size(1160,754));content.Arrange(new System.Windows.Rect(0,0,1160,754));content.UpdateLayout();bmp.Render(content);
     var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
     using(var file=File.Create("preview.png"))encoder.Save(file);
     CheckControls(ui,content,log);
     OfflineSearchChecks.Run(ui,Click,log);
     if(Studio.MusicFiles([@"C:\demo\a.FLAC",@"C:\demo\A.flac",@"D:\music\b.mp3",@"D:\docs\x.txt",@"D:\music\c.mp4"]).Length!=3)throw new Exception("drop filtering");
     var sample=new Song("茶太 · 团子大家族（全曲 100拍）",[new(0,400,0)],[new(0,400,0)]);
     if(File.Exists(sample.Name+".json"))sample=System.Text.Json.JsonSerializer.Deserialize<Song>(File.ReadAllText(sample.Name+".json"))!;
     ui.Library.Items.Add(sample);ui.Library.SelectedItem=sample;
     void Click(System.Windows.Controls.Button button)=>button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
     Click(ui.Delete);
     content.UpdateLayout();
     if(ui.Overlay.Visibility!=System.Windows.Visibility.Visible || ui.SongName.Text!=sample.Name)throw new Exception("dialog");
     var dialog=new System.Windows.Media.Imaging.RenderTargetBitmap(1160,754,96,96,System.Windows.Media.PixelFormats.Pbgra32);
     dialog.Render(content);
     var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(dialog));
     using(var file=File.Create("dialog.png"))png.Save(file);
     Click(ui.CancelChoice);
     if(!ui.Library.Items.Contains(sample)||!ui.Workspace.IsEnabled)throw new Exception("cancel");
     bool accepted=false;
     ui.Prompt("确认","模拟测试","确认",()=>accepted=true);
     Click(ui.ConfirmChoice);
     if(!accepted||!ui.Workspace.IsEnabled)throw new Exception("confirm");
     log.Add("Dialog & drop filter passed");
     for(int i=1;i<=2;i++){
       using var b=new Bitmap(args[i]);
       foreach(int w in new[]{1920,1600,1536,1280,960,2560}){
         using var copy=new Bitmap(b,w,w*9/16);
         int mode=Stage.Detect(copy,copy.Height,0);
         log.Add($"{w} => {mode}");
         if(mode!=2-i)throw new Exception("wrong mode");
       }
     }
     using var blank=new Bitmap(1280,720);
     if(Stage.Detect(blank,720,0)!=-1)throw new Exception("blank");
     foreach(int mode in new[]{0,1}){
       var notes=Enumerable.Range(0,7).Select(k=>new Note(k*800,715,k)).ToArray();
       using var stream=Music.Render(notes,mode,1);
       var path=Path.Combine(Environment.CurrentDirectory,$"sample{mode}.wav");
       File.WriteAllBytes(path,stream.ToArray());
       var song=Music.Read(path,default,_=>{});
       if(mode==0){
         using var shortAudio=new MediaFoundationReader(path);
         try{
           Music.Read(shortAudio,"片段",default,_=>{},minimumSeconds:120);
           throw new Exception("Accepted partial audio");
         }catch(InvalidDataException){log.Add("Partial audio rejected after decode");}
       }
       var track=song.Track(mode);
       log.Add(string.Join(",",track.Select(x=>$"{x.Ms}:{x.Key}")));
       foreach(var n in notes)if(!track.Any(t=>t.Key==n.Key && t.Ms<=n.Ms+300 && t.Ms+t.Length>n.Ms+300))throw new Exception("pitch "+n.Key);
     }
     string mp3=Path.Combine(temp,"reference.mp3");
     Duet.Export(Duet.Reference,1,mp3,default);
     if(!Duet.IsReferenceFile(mp3))throw new Exception("reference mp3 mismatch");
     using(var pcm=Duet.Render(Duet.Reference,1,default)){
       using var wave=new WaveFileReader(pcm);
       if(Math.Abs(wave.TotalTime.TotalSeconds-273)>.001)throw new Exception("duration");
       log.Add("Duet: reference MP3 SHA256 matched, PCM 273s");
     }
     var rendered=Path.Combine(temp,"generated.mp3");
     Duet.Export((Song)ui.Library.Items[1],1,rendered,default);
     using(var checkAudio=new MediaFoundationReader(rendered)){
       log.Add("Generated MP3: "+checkAudio.TotalTime);
       if(checkAudio.TotalTime.TotalSeconds<21)throw new Exception("MP3 truncated");
     }
     int before=ui.Library.Items.Count;
     ui.Dispatcher.BeginInvoke(()=>ui.ImportDrop(new[]{"sample0.wav","sample1.wav","sample0.wav","notes.txt",mp3}.Select(path=>Path.GetFullPath(path)).ToArray()));
     var loop=new System.Windows.Threading.DispatcherFrame();
     var deadline=DateTime.UtcNow.AddSeconds(15);
     var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
     timer.Tick+=(_,_)=>{if(ui.Add.IsEnabled||DateTime.UtcNow>deadline)loop.Continue=false;};
     timer.Start();System.Windows.Threading.Dispatcher.PushFrame(loop);timer.Stop();
     if(ui.Library.SelectedIndex!=0 || ui.Library.Items.Count!=before+2||Directory.GetFiles(temp,"*.json").Length!=2)throw new Exception("drag import: "+ui.Log.Text);
     log.Add("Drop import: two WAV files saved to isolated library, duplicate and TXT ignored");
     if(File.Exists("lit.png")){
       using var img=new Bitmap("lit.png");
       log.Add("Lit key: "+Stage.Detect(img,img.Height,0));
       if(Stage.Detect(img,img.Height,0)!=0)throw new Exception("lit");
     }
     foreach(string ext in new[]{"mp3","m4a","flac"})if(File.Exists("sample."+ext)){
       try{
         var track=Music.Read(Path.GetFullPath("sample."+ext),default,_=>{}).Melody;
         log.Add(ext+" "+string.Join(",",track.Select(x=>x.Key)));
       }catch(Exception ex){log.Add(ext+" failed "+ex.Message);}
     }
     if(args.Length>3){
       var video=Music.Read(args[3],default,_=>{});
       log.Add($"Video {video.Melody.Length} notes {video.Chords.Length} chords");
     }
     foreach(int tempo in new[]{90,120,145}){
       double step=60000.0/tempo;
       var seq=Enumerable.Range(0,28).Select(i=>new Note((int)Math.Round(i*step),(int)(step*.77),i%7)).ToArray();
       using var buffer=Music.Render(seq,0,1);
       string wav=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".wav");
       File.WriteAllBytes(wav,buffer.ToArray());
       Song arranged;
       try{arranged=Music.Read(wav,default,_=>{});}finally{File.Delete(wav);}
       log.Add($"Tempo {tempo} => {arranged.Bpm} / {arranged.Melody.Length} notes");
       if(!arranged.Arranged || arranged.Bpm==null || Math.Abs(arranged.Bpm.Value-tempo)>1 || !seq.Select(n=>n.Key).SequenceEqual(arranged.Melody.Select(n=>n.Key)))throw new Exception("tempo or melody mismatch");
     }
     if(args.Length>4){
       var song=Music.Read(args[4],default,_=>{});
       log.Add($"FLAC BPM={song.Bpm} lead={song.Melody.Length} chords={song.Chords.Length}");
       log.Add(string.Join(" ",song.Melody.Take(32).Select(n=>$"{n.Ms}:{n.Key+1}")));
       foreach(var arr in new[]{song.Melody,song.Chords})
         for(int i=0;i<arr.Length;i++)if(arr[i].Length<35 || arr[i].Key>6 || arr[i].Key<0 || i>0&&arr[i].Ms<arr[i-1].Ms+arr[i-1].Length)throw new Exception("invalid timing");
     }
     var fast=Enumerable.Range(0,60).Select(i=>new Note(i*90,85,(i/2)%7)).ToArray();
     var attacks=new List<double>();int held=-1;
     var clock=System.Diagnostics.Stopwatch.StartNew();
     int sent=Rhythm.Run(fast,0,1.5,true,()=>{},(k,up)=>{
       if(up){if(held!=k)throw new Exception("release");held=-1;}
       else{if(held!=-1)throw new Exception("overlap");held=k;attacks.Add(clock.Elapsed.TotalMilliseconds);}
     },_=>{},default);
     if(held!=-1 || sent!=fast.Length)throw new Exception($"sent {sent}");
     var errors=attacks.Select((t,i)=>Math.Abs(t-attacks[0]-i*60)).OrderBy(v=>v).ToArray();
     log.Add($"60 ms spacing, {sent} attacks, median {errors[30]:F2} ms, p95 {errors[56]:F2} ms, max {errors.Last():F2} ms");
     using var stop=new CancellationTokenSource();
     try{Rhythm.Run(fast,0,1,true,()=>{},(k,up)=>held=up?-1:k,_=>stop.Cancel(),stop.Token);throw new Exception("cancel");}
     catch(OperationCanceledException){if(held!=-1)throw new Exception("stuck");}
     Note[] excerpt=[new(0,100,0),new(300,100,1),new(600,100,1),new(1250,200,3)];
     if(Rhythm.Hold(excerpt,0,0,1,true)<275 || Rhythm.Hold(excerpt,1,0,1,true)>270 || Rhythm.Hold(excerpt,2,0,1,true)!=100 || Rhythm.Hold(excerpt,0,0,1,false)!=100)throw new Exception("phrasing");
     log.Add("PASS");
   }catch(Exception e){log.Add(e.ToString());Environment.ExitCode=1;}
   File.WriteAllLines("checks.log",log);
 }
}
