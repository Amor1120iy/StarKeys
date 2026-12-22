using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Media;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

public partial class Studio:Window {
 [STAThread] public static void Main(string[] args){

   if(args.Length==5 && args[0]=="--apply-update"){Environment.ExitCode=UpdateInstaller.Apply(args[1],args[2],args[3],args[4]);return;}
   if(args.Length==3 && args[0]=="--perform" && Guid.TryParseExact(args[1],"N",out var channelId) && int.TryParse(args[2],out int parent)){
     Performer.Serve(channelId,parent).GetAwaiter().GetResult();return;
   }
   if(args.Contains("--check-link")){
     if(DesktopLaunch.Elevated()){if(!args.Contains("--desktop"))DesktopLaunch.Open(["--check-link"]);return;}
     var path=Path.Combine(AppContext.BaseDirectory,"connection.log");
     File.WriteAllText(path,"UI elevated="+DesktopLaunch.Elevated()+"\n");
     try{
       Performer.Connect(CancellationToken.None).GetAwaiter().GetResult();
       File.AppendAllText(path,"Ready="+Performer.Ready+"\n");
       try{Performer.Send(new(0,0,true,true,false,1,[]),_=>{},CancellationToken.None).GetAwaiter().GetResult();}
       catch(Exception ex) when(ex.Message=="请重新选择游戏窗口与曲目"){File.AppendAllText(path,"Round trip OK\n");}
     }catch(Exception ex){File.AppendAllText(path,ex.ToString());}finally{Performer.Close();}
     return;
   }
   var app=new Application();
   if(args.Length==1 && args[0]=="--check-mirror"){MirrorChecks.Run();return;}
   if(args.Length==1 && args[0]=="--check-tiles"){TileChecks.Run();return;}
   if(args.Length==1 && args[0]=="--check-online"){OnlineChecks.Run();return;}
   if(args.Contains("--status")){foreach(var w in Stage.Windows())Console.WriteLine($"{w.Title}: mismatch={Access.Mismatch(w.Handle)}");return;}
   if(args.Length>=3 && args[0]=="--check"){Checks.Run(args);return;}
   if(!args.Contains("--desktop") && DesktopLaunch.Elevated() && DesktopLaunch.Open(MusicFiles(args)))return;
   var studio=new Studio();
   studio.HandleStartupUpdate(args);
   var paths=MusicFiles(args);
   if(paths.Length>0)studio.Loaded+=(_,_)=>studio.Dispatcher.BeginInvoke(()=>studio.ImportDrop(paths));
   app.Run(studio);
 }
 [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h,int id,uint mod,uint vk);
 [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h,int id);
 readonly string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StarKeys");
 CancellationTokenSource? job;
 readonly List<Border> pads=[];
 Song? Current=>Library.SelectedItem as Song;
 int Bank=>Track.SelectedIndex;
 double Tempo=>.5+.25*Speed.SelectedIndex;
 readonly int builtinCount;
 nint handle;
 public Studio():this(null){}
 internal Studio(string? libraryPath){
   if(libraryPath!=null)dir=libraryPath;
   InitializeComponent();
   TilePage.ImportRequested+=()=>Import(this,new());
   TilePage.DeleteRequested+=RemoveTileScore;
   TilePage.StatusChanged+=text=>{if(Tiling)Status.Text=text;};
   Search.ImportRequested+=AnalyzeOnline;
   OnlineSource.SelectionChanged+=(_,_)=>Search.ChangeSource(OnlineSource.SelectedIndex==1?"tencent":"netease");
   OnlineQuality.SelectionChanged+=(_,_)=>Search.ChangeQuality(OnlineQuality.SelectedIndex switch{0=>"standard",2=>"lossless",_=>"exhigh"});
   Search.StatusChanged+=text=>{if(Searching)Status.Text=text;};
   Library.SelectionChanged+=(_,_)=>Draw();
   Track.SelectionChanged+=(_,_)=>Draw();
   Mode.SelectionChanged+=(_,_)=>{if(Mode.SelectedIndex>0)Track.SelectedIndex=Mode.SelectedIndex-1;};
   WireInput();
   Loaded+=(_,_)=>{if(shellDrop){Say("管理员模式可能无法接收拖放，请退出后普通双击星奏");Add.ToolTip="请使用普通权限打开星奏，或点击选择文件";}};
   SourceInitialized+=(_,_)=>{
     handle=new WindowInteropHelper(this).Handle;
     ConfigureFileDrop();
     HwndSource.FromHwnd(handle).AddHook((nint h,int msg,nint id,nint l,ref bool done)=>{
       if(msg==FileDropMessage && shellDrop){done=true;ShellFiles(id);return 0;}
       if(msg==786){
         done=true;
         if(Tiling){if(id==10)TilePage.Stop();return 0;}
         if(Searching){if(id==10)Search.Stop();return 0;}
         if(DialogOpen){if(id==10)job?.Cancel();return 0;}
         if(id==9 && job==null)Run(this,new());else job?.Cancel();
       }
       return 0;
     });
     foreach(int i in new[]{9,10})if(!RegisterHotKey(handle,i,0x4000,(uint)(111+i)))Say($"F{i} 已被占用，请使用界面按钮");
   };
   Closing+=(_,e)=>{if(job!=null){e.Cancel=true;job.Cancel();Say("正在停止，停止后可关闭窗口");}};
   Closed+=(_,_)=>{updateJob?.Cancel();TilePage.Stop();Search.Stop();Performer.Close();UnregisterHotKey(handle,9);UnregisterHotKey(handle,10);};
   Library.Items.Add(Duet.Reference);
   int[] verse=[0,0,4,4,5,5,4,3,3,2,2,1,1,0];
   int[] bridge=[4,4,3,3,2,2,1];
   int[] tune=[..verse,..bridge,..bridge,..verse];
   int[] harmony=[0,0,3,0,3,0,6,0,0,3,0,6,0,3,0,6,0,0,3,0,3,0,6,0];
   Library.Items.Add(new Song("小星星",tune.Select((k,i)=>new Note((i+i/7)*450,i%7==6?900:450,k)).ToArray(),
     harmony.Select((k,i)=>new Note(i*900,900,k)).ToArray()));
   builtinCount=Library.Items.Count;
   try{
     Directory.CreateDirectory(dir);
     foreach(var path in Directory.GetFiles(dir,"*.json"))try{
       var song=JsonSerializer.Deserialize<Song>(File.ReadAllText(path));
       if(song is not null && song.Name==Path.GetFileNameWithoutExtension(path) && song.Melody.Length>0 && song.Chords.Length>0)Library.Items.Add(song);
     }catch{Say("曲谱读取失败 "+Path.GetFileName(path));}
   }catch(Exception e){Say(e.Message);}
   Library.SelectedIndex=0;Refresh(this,new());
   Say(DesktopLaunch.Elevated()?"管理员窗口 · 建议用普通权限启动":$"星奏 {Updater.CurrentText} · 可拖入音频或 MIDI");
   if(libraryPath==null)Updater.CleanupStaleInBackground();
 }
 void Say(string s){
   try{File.AppendAllText(Path.Combine(dir,"run.log"),$"{DateTime.Now:MM-dd HH:mm:ss} {s}\n");}catch{}
   Log.Text=s;History.Items.Insert(0,new { Time=DateTime.Now.ToString("HH:mm:ss"), Message=s });
   if(History.Items.Count>80)History.Items.RemoveAt(80);
 }
 void Refresh(object sender,RoutedEventArgs e){
   var list=Stage.Windows();Targets.ItemsSource=list;
   Targets.SelectedIndex=list.Count>0?0:-1;
   if(Targets.SelectedItem is Target game && Access.Mismatch(game.Handle)){Say("已连接游戏 · 仅试音和演奏需要单独授权");return;}
   Say(Targets.SelectedIndex<0?"未找到游戏窗口，请打开星布谷地后刷新":"已选择 "+Targets.SelectedItem);
 }
 // Size the rows in physical pixels so a resize never leaves a partial note line.
 void FitRows(object sender,SizeChangedEventArgs e){
   double scale=VisualTreeHelper.GetDpi(Sheet).DpiScaleY;
   var height=e.NewSize.Height;
   int rows=Math.Max(1,(int)Math.Round(height/26));
   Sheet.Tag=Math.Max(18,Math.Floor(height*scale/rows)/scale);
 }
 void Draw(){
   if(Current is not Song s)return;
   TitleText.Text=s.Name;var a=s.Track(Bank);
   Summary.Text=$"{TimeSpan.FromMilliseconds(a[^1].Ms+a[^1].Length):mm\\:ss}    ·    旋律  {s.Melody.Length} 音    ·    和弦  {s.Chords.Length} 组";
   if(s.Midi)Summary.Text+=s.Bpm is double midiBpm?$"    ·    {midiBpm:0.#} BPM    MIDI 自动演奏":"    ·    MIDI 自动演奏";
   else if(s.Arranged)Summary.Text+=s.Bpm is double bpm?$"    ·    {bpm:0.#} BPM    已规整":"    ·    自由节拍    已规整";
   Delete.IsEnabled=Library.SelectedIndex>=builtinCount;
   Pads.Children.Clear();pads.Clear();
   for(int i=0;i<7;i++){
     var pair=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
     pair.Children.Add(new TextBlock{Text=Music.Labels[Bank][i],FontSize=17,FontWeight=FontWeights.SemiBold,
       TextAlignment=TextAlignment.Center,Foreground=Ink("#385ADB")});
     pair.Children.Add(new TextBlock{Text=Music.Keys[i].ToString(),FontSize=12,FontWeight=FontWeights.SemiBold,
       TextAlignment=TextAlignment.Center,Foreground=Ink("#637CA8"),Margin=new(0,1,0,0)});
     var b=new Border{Background=PadIdle,CornerRadius=new(9),Margin=new(3,0,3,0),Height=56,Child=pair};
     Pads.Children.Add(b);pads.Add(b);
   }
   Sheet.ItemsSource=a.Chunk(8).Select(g=>new {
     Time=TimeSpan.FromMilliseconds(g[0].Ms).ToString(@"mm\:ss"),
     Notes=g.Select(n=>new {Tone=Music.Labels[Bank][n.Key],Key=Music.Keys[n.Key]}).ToArray()
   }).ToArray();
   Sheet.ScrollIntoView(Sheet.Items[0]);Bar.Value=0;
 }
 static readonly Brush PadIdle=Ink("#EEF3FF"),PadPlaying=Ink("#FFE29A");
 void SetRunning(bool running,string activity="空闲"){
   Status.Text=!running && Tiling?"音乐地砖":activity;
   OnlineNav.IsEnabled=TileNav.IsEnabled=!running;
   RunLabel.Text=running?"停止任务":"开始任务";
   System.Windows.Automation.AutomationProperties.SetName(Start,RunLabel.Text);
   RunGlyph.Data=Geometry.Parse(running?"M0,0 H12 V12 H0 Z":"M1,1 Q1,-.5 2.5,.3 L13,6 Q14.5,7 13,8 L2.5,13.7 Q1,14.5 1,13 Z");
   Start.Background=running?Ink("#D6475F"):(Brush)FindResource("PrimaryFill");
 }
 void Mark(Note[] a,int i){
   for(int k=0;k<7;k++)pads[k].Background=k==a[i].Key?PadPlaying:PadIdle;
   Sheet.SelectedIndex=i/8;Sheet.ScrollIntoView(Sheet.SelectedItem);Bar.Value=100.0*(i+1)/a.Length;
 }
 async void Work(string activity,Func<CancellationToken,Task> action){
   if(job!=null){job.Cancel();return;}
   job=new();Add.Tag="busy";Settings.IsEnabled=Mix.IsEnabled=SaveAudio.IsEnabled=Track.IsEnabled=Library.IsEnabled=AutoArrange.IsEnabled=Add.IsEnabled=Delete.IsEnabled=Listen.IsEnabled=false;
   SetRunning(true,activity);
   try{await action(job.Token);job.Token.ThrowIfCancellationRequested();if(activity!="识谱")Say(activity+"完成");}
   catch(OperationCanceledException){Say("已停止");}
   catch(Exception ex){Say(ex.Message);if(activity=="演奏" || activity=="试音" || activity=="识谱" || activity=="导出" || activity=="试听"){Activate();Prompt(activity+"未完成",ex.Message);}}
   finally{
     job.Dispose();job=null;Add.Tag=null;Settings.IsEnabled=Mix.IsEnabled=SaveAudio.IsEnabled=Track.IsEnabled=Library.IsEnabled=AutoArrange.IsEnabled=Add.IsEnabled=Listen.IsEnabled=true;
     Delete.IsEnabled=Library.SelectedIndex>=builtinCount;SetRunning(false);
     foreach(var p in pads)p.Background=PadIdle;
   }
 }
 void Run(object sender,RoutedEventArgs e){
   if(job!=null){job.Cancel();return;}
   if(Targets.SelectedItem is not Target old || !Stage.Windows().Any(w=>w.Handle==old.Handle))Refresh(sender,e);
   if(Targets.SelectedItem is not Target t || Current is not Song song){Say("未找到游戏窗口，请先启动星布谷地");return;}
   bool test=sender==TryKey;
   if(Access.Mismatch(t.Handle) && !Performer.Ready){
     Prompt("允许星奏控制乐器？","游戏以管理员身份运行。确认后，只有演奏组件会请求管理员权限，曲库仍可接收拖入的音乐。","继续",()=>Perform(t,song,test));
     return;
   }
   Perform(t,song,test);
 }
 void Perform(Target t,Song song,bool test){
   bool remote=Access.Mismatch(t.Handle);
   bool physical=Method.SelectedIndex==0;
   Work(test?"试音":"演奏",async ct=>{
     if(remote){await Performer.Connect(ct);Say("演奏组件已就绪");}
     Say("正在连接 "+t.Title+" · "+(physical?"扫描码":"虚拟键"));
     if(Stage.GetForegroundWindow()!=t.Handle)Stage.SetForegroundWindow(t.Handle);
     await Task.Delay(600,ct);
     int mode=-1;string problem="";
     for(int i=0;i<60;i++){
       ct.ThrowIfCancellationRequested();
       if(Stage.GetForegroundWindow()!=t.Handle)problem="请切回星布谷地";
       else try{mode=Stage.Scan(t.Handle);break;}
       catch(Exception ex){problem=ex.Message;}
       if(i%6==0)Say($"等待乐器 · {problem}（约剩 {30-i/2} 秒）");
       await Task.Delay(500,ct);
     }
     if(mode<0)throw new Exception("未发送按键 · "+problem);
     if(Mode.SelectedIndex!=0 && Mode.SelectedIndex!=mode+1)throw new Exception("乐器与指定模式不符");
     Track.SelectedIndex=mode;var notes=song.Track(mode);double speed=Tempo;
     Say("识别成功 · "+(mode==0?"竖笛":"尤克里里"));
     async Task<bool> TestKey()=>remote?await Performer.Send(new((long)t.Handle,mode,true,physical,false,1,[]),_=>{},ct)==1:await Stage.Test(t.Handle,physical,ct);
     if(test){
       if(!await TestKey()){
         Say("未检测到亮键，正在尝试另一种输入方式");
         await Task.Delay(400,ct);
         physical=!physical;
         if(!await TestKey())throw new Exception("两种输入都未检测到 A 键亮起，请检查游戏键位或权限");
         Method.SelectedIndex=physical?0:1;
       }
       Say("游戏 A 键已亮起 · "+(physical?"扫描码":"虚拟键"));
       return;
     }
     bool legato=Legato.IsChecked==true;
     void Highlight(int i)=>Dispatcher.BeginInvoke(()=>{Mark(notes,i);if(i==0)Say("已发送首个按键 "+Music.Keys[notes[i].Key]);});
     int count=remote?await Performer.Send(new((long)t.Handle,mode,false,physical,legato, speed,notes),Highlight,ct):await Stage.Play(t.Handle,notes,mode,speed,Highlight,ct,physical,legato);
     if(count==0)throw new Exception("未发送音符，请先使用试音");
     Say($"已发送 {count} / {notes.Length} 个音符");
   });
 }
 void Preview(object sender,RoutedEventArgs e){
   if(Current is not Song song)return;
   Work("试听",async ct=>{
     int mode=Bank;var a=song.Track(mode);double speed=Tempo;
     bool legato=Legato.IsChecked==true;
     bool duet=Mix.IsChecked==true;
     Say(duet?"正在合成旋律与和弦":"正在合成单声部");
     using var audio=await Task.Run(()=>duet?Duet.Render(song,speed,ct):Music.Render(a,mode,speed,legato),ct);
     double duration;
     using(var wav=new NAudio.Wave.WaveFileReader(audio))duration=wav.TotalTime.TotalMilliseconds;
     audio.Position=0;
     ct.ThrowIfCancellationRequested();
     using var player=new SoundPlayer(audio);player.Load();player.Play();
     var clock=System.Diagnostics.Stopwatch.StartNew();
     try{
       for(int i=0;i<a.Length;i++){
         await Task.Delay(Math.Max(0,(int)(a[i].Ms/speed-clock.ElapsedMilliseconds)),ct);Mark(a,i);
       }
       await Task.Delay(Math.Max(0,(int)(duration-clock.Elapsed.TotalMilliseconds)),ct);
     }finally{player.Stop();}
   });
 }
 string FileFor(Song s)=>Path.Combine(dir,s.Name+".json");
 void SaveMix(object sender,RoutedEventArgs e){
   if(Current is not Song song || job!=null)return;
   double speed=Tempo;
   var d=new SaveFileDialog{Filter="双声部 MP3|*.mp3",FileName=song.Name+"-双声部试听.mp3"};
   if(d.ShowDialog(this)!=true)return;
   Work("导出",async ct=>{
     Say("正在导出双声部 MP3");
     await Task.Run(()=>Duet.Export(song,speed,d.FileName,ct),ct);
     Say("已保存 "+d.FileName);
   });
 }
 void Import(object sender,RoutedEventArgs e){
   if(Searching)Search.Stop();
   var d=new OpenFileDialog{Multiselect=true,Filter="音乐、MIDI 和视频|*.wav;*.mp3;*.m4a;*.flac;*.mp4;*.aac;*.wma;*.mid;*.midi|MIDI 自动演奏 / 地砖|*.mid;*.midi"};
   if(d.ShowDialog(this)==true)Analyze(d.FileNames);
 }
 void SaveScore(Song s){
   string original=s.Name;int serial=2;
   while(Library.Items.Cast<Song>().Any(x=>string.Equals(x.Name,s.Name,StringComparison.OrdinalIgnoreCase))||File.Exists(FileFor(s)))
     s=s with{Name=original+" ("+(serial++)+")"};
   using(var file=new FileStream(FileFor(s),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(file,s);
   Library.Items.Add(s);Library.SelectedItem=s;Library.ScrollIntoView(s);
   Say((s.Midi?"已保存 MIDI 自动演奏曲谱 · ":"已保存双轨曲谱 · ")+s.Name+(s.Arranged&&!s.Midi?"（已规整）":""));
 }
 void AnalyzeOnline(OnlineAudio audio){
   if(job!=null || !Searching || !audio.Track.CanImport)return;
   ShowLibrary();
   var track=audio.Track;
   bool arrange=AutoArrange.IsChecked==true;
   Work("识谱",async ct=>{
     Say("正在识谱 · "+track.Name);Bar.Value=0;
     var song=await Task.Run(()=>{
       using var source=audio.Open();
       return Music.Read(source,track.Name,ct,p=>Dispatcher.BeginInvoke(()=>Bar.Value=p),arrange,track.MinimumSeconds);
     },ct);
     ct.ThrowIfCancellationRequested();
     SaveScore(song);
   });
 }
 void Analyze(string[] files){
   if(job!=null)return;
   bool returnToTiles=Tiling;
   ShowLibrary();
   bool autoArrange=AutoArrange.IsChecked==true;
   Work("识谱",async ct=>{
     int imported=0;
     var midis=new List<TileScore>();
     for(int index=0;index<files.Length;index++){
       var f=files[index];
       Say($"正在识谱 {index+1}/{files.Length} · "+Path.GetFileName(f));Bar.Value=0;
       try{
         if(TileMidi.IsMidi(f)){
           if(returnToTiles){
             midis.Add(await Task.Run(()=>TileMidi.Read(f,ct),ct));
           }else{
             var midiSong=await Task.Run(()=>MidiPlayback.Read(f,ct),ct);
             ct.ThrowIfCancellationRequested();
             SaveScore(midiSong);
           }
           imported++;Bar.Value=100;continue;
         }
         if(autoArrange && await Task.Run(()=>Duet.IsReferenceFile(f),ct)){
           ct.ThrowIfCancellationRequested();Library.SelectedIndex=0;Library.ScrollIntoView(Duet.Reference);
           Mix.IsChecked=true;imported++;Say("已匹配《团子大家族》双声部精修谱");continue;
         }
         var s=await Task.Run(()=>Music.Read(f,ct,p=>Dispatcher.BeginInvoke(()=>Bar.Value=p),autoArrange),ct);
         ct.ThrowIfCancellationRequested();
         SaveScore(s);imported++;
       }catch(Exception ex)when(ex is not OperationCanceledException){
         if(files.Length==1)throw;Say(Path.GetFileName(f)+" · "+ex.Message);
       }
     }
     Say($"导入完成 · 成功 {imported} 首，失败 {files.Length-imported} 首");
     if(returnToTiles || midis.Count>0)DisplayTiles(midis);
   });
 }
 void Remove(object sender,RoutedEventArgs e){
   if(Current is Song s)RemoveSong(s);
 }
 void RemoveSong(Song s,bool fromTiles=false){
   int index=Enumerable.Range(0,Library.Items.Count).FirstOrDefault(i=>ReferenceEquals(Library.Items[i],s),-1);
   if(job!=null || index<builtinCount)return;
   Prompt(fromTiles?"从曲库移除这份曲谱？":"移除这份曲谱？",
     fromTiles?"仅从星奏曲库和音乐地砖中移除这份曲谱，原始音频或 MIDI 文件会保留。":"仅从星奏曲库中移除这份曲谱，原音频或 MIDI 文件会保留。",
     "移除曲谱",()=>{
       try{
         File.Delete(FileFor(s));
         int selected=Library.SelectedIndex;
         Library.Items.RemoveAt(index);
         if(Library.Items.Count>0){
           if(selected==index)Library.SelectedIndex=0;
           else if(selected>index)Library.SelectedIndex=selected-1;
         }
         if(Tiling)TilePage.LoadSongs(Library.Items.Cast<Song>(),Current,null,builtinCount);
         Say("已移除曲谱 · "+s.Name);
       }catch(Exception err){Prompt("移除失败",err.Message);}
     },s.Name);
 }
 void RemoveTileScore(){
   if(job!=null)return;
   if(TilePage.SelectedScore is TileScore midi){
     Prompt("移除这份地砖曲谱？","仅从本次音乐地砖列表移除这份 MIDI，原始 MIDI 文件不会删除。","移除曲子",()=>TilePage.RemoveMidi(midi),midi.Name);
   }else if(TilePage.SelectedScore is Song song)RemoveSong(song,true);
 }
 void Export(object sender,RoutedEventArgs e){
   if(Current is not Song s || job!=null)return;
   var d=new SaveFileDialog{Filter="曲谱 CSV|*.csv",FileName=s.Name+".csv"};
   if(d.ShowDialog()!=true)return;
   try{
     File.WriteAllLines(d.FileName,new[]{"类型,开始毫秒,时长毫秒,音符,按键"}.Concat(new[]{0,1}.SelectMany(m=>s.Track(m).Select(n=>$"{(m==0?"旋律":"和弦")},{n.Ms},{n.Length},{Music.Labels[m][n.Key]},{Music.Keys[n.Key]}"))),System.Text.Encoding.UTF8);
     Say("曲谱已导出");
   }catch(Exception ex){Say(ex.Message);}
 }
 void TestImage(object sender,RoutedEventArgs e){
   if(job!=null)return;
   var d=new OpenFileDialog{Filter="完整游戏截图|*.png;*.jpg;*.bmp"};
   if(d.ShowDialog()!=true)return;
   try{
     using var img=new System.Drawing.Bitmap(d.FileName);
     int m=Stage.Detect(img,img.Height,0);
     if(m>=0)Track.SelectedIndex=m;
     Say(m<0?"截图未匹配":m==0?"截图识别 · 竖笛":"截图识别 · 尤克里里");
   }catch(Exception ex){Say(ex.Message);}
 }
 bool Searching=>OnlinePage.Visibility==Visibility.Visible;
 bool Tiling=>TilePage.Visibility==Visibility.Visible;
 void OpenTiles(object sender,RoutedEventArgs e){
   if(job==null && !Tiling)DisplayTiles();
 }
 void DisplayTiles(IEnumerable<TileScore>? additions=null){
   if(Searching)Search.Stop();
   PlayerPage.Visibility=OnlinePage.Visibility=Visibility.Collapsed;
   TilePage.Visibility=Visibility.Visible;
   HomeNav.Tag=OnlineNav.Tag=null;TileNav.Tag="current";
   Status.Text="音乐地砖";
   TilePage.LoadSongs(Library.Items.Cast<Song>(),Current,additions,builtinCount);
   TilePage.Board.Focus();
 }
 void LeaveTiles(){
   TilePage.Stop();
   TilePage.Visibility=Visibility.Collapsed;
   TileNav.Tag=null;
 }
 void OpenOnline(object sender,RoutedEventArgs e){
   if(job!=null)return;
   if(Tiling)LeaveTiles();
   if(!Searching){
     PlayerPage.Visibility=Visibility.Collapsed;
     OnlinePage.Visibility=Visibility.Visible;
     HomeNav.Tag=null;OnlineNav.Tag="current";
     Status.Text="在线搜索";
   }
   Search.Query.Focus();Search.Query.SelectAll();
 }
 void ClearRecent(object sender,RoutedEventArgs e)=>Search.Recent.Clear();
 void SearchRecent(object sender,RoutedEventArgs e)=>Search.Find((string)((Button)sender).DataContext);
 void ShowLibrary(){
   if(!Searching && !Tiling)return;
   if(Tiling)LeaveTiles();
   Search.Stop();
   OnlinePage.Visibility=Visibility.Collapsed;
   PlayerPage.Visibility=Visibility.Visible;
   OnlineNav.Tag=null;HomeNav.Tag="current";
   Status.Text="空闲";
   HomeNav.Focus();
 }
 void Home(object sender,RoutedEventArgs e){
   if(job!=null)return;
   if(Searching || Tiling)ShowLibrary();
   else{Draw();Refresh(sender,e);}
 }
 void Help(object sender,RoutedEventArgs e){
   if(Tiling){
     TilePage.Stop();
     Prompt("音乐地砖","选择曲库里的歌，或拖入 MIDI、音频。设置走路或跑步，每拍格数会自动匹配速度。起止时间用秒，结束留空为曲末。MIDI 可选音轨和音域。\n\n曲谱右侧的「删除曲子」可移除导入的 MIDI 或已保存曲谱，原始文件保留，内置曲谱不可删除。\n\n从 0 格开始照图手动铺设，左边缘对准刻度。每块砖宽 1 格，半格模式可移动 0.5 格。双排时沿接缝移动。点击音砖试音，点空位后按 1–8 放置，8 为高音 Do。方向键选格，Alt + 左右键移动，Delete 删除。\n\n按空格试听，F10 停止。Ctrl + Z / Y 撤销或重做。MIDI 和编辑只在本次运行保留，退出前请导出蓝图或复制铺设表。");
     return;
   }
   if(Searching){
     Search.Stop();
     Prompt("在线搜索","输入歌名或歌手，按回车搜索。点击「试听」播放原曲，可暂停或拖动进度条。按 F10 停止，Esc 取消当前操作或返回曲库。\n\n点击「导入识谱」即可把旋律和和弦加入「我的曲谱」。只处理你有权使用的完整音频，最长 15 分钟、最大 96 MB。若没有公开音源，可换个版本或从右上角导入本地文件。\n\n在顶部选择网易云音乐或 QQ 音乐和音质。搜索词和歌曲 ID 会发给 Mutool，播放时显示实际音质。在线音频只在内存中临时使用，退出星奏后最近搜索会清空。");
     return;
   }
   Prompt("使用说明","1. 请先在游戏中拿起乐器，直到出现七个音键。将音乐或含音轨的 MP4 拖入窗口，或点击导入区选择文件，默认自动规整旋律与和弦。关闭「导入时自动规整」可使用旧版识谱。\n2. 在曲库页面导入 MIDI 会自动改编为七声音阶旋律和七组和弦，保存到「我的曲谱」后即可直接试听或自动演奏；也可以把 MIDI 拖入音乐地砖。曲库或音乐地砖里都能移除自己保存的曲谱，原文件保留。\n3. 选择曲谱后点击「试听」。关闭「双声部合奏」可以单独听旋律或和弦。\n4. 先点游戏试音，确认 A 键亮起后点击开始任务或按 F9。保持游戏前台，F10 停止。\n\n推荐 16:9 窗口、默认界面缩放。自动识谱会折叠八度并简化半音，复杂混音可能有误。MIDI 自动演奏适合单旋律或主旋律清晰的曲子，复调和节奏会被压缩到七个音键。\n请先确认游戏允许使用按键自动化。");
 }
}
