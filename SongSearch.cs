using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

public partial class SongSearch:UserControl {
 public ObservableCollection<string> Recent{get;}=[];
 internal event Action<OnlineAudio>? ImportRequested;
 internal event Action<string>? StatusChanged;
 readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(200)};
 CancellationTokenSource? request;
 OnlineTrack? loadingTrack;
 OnlineAudio? current;
 MediaFoundationReader? reader;
 WasapiOut? output;
 bool updating;
 string lastQuery="";
 string source="netease",quality="exhigh";
 internal void ChangeSource(string platform){
   Stop();source=platform;
   Rows.ItemsSource=null;ShowIntro(false);
   if(Query.Text.Trim().Length>0)Find(Query.Text);
 }
 internal void ChangeQuality(string selected){
   Stop();quality=selected;
   foreach(OnlineTrack row in Rows.Items)row.ResetQuality();
 }
 int page;
 internal bool Busy=>request!=null || current!=null;
 internal float PreviewVolume{get;set;}=1;

 public SongSearch(){
   InitializeComponent();
   clock.Tick+=(_,_)=>{
     if(reader!=null && !Seek.IsMouseCaptureWithin)UpdatePosition(reader.CurrentTime.TotalSeconds);
   };
 }
 void Warn(string text){
   Message.Text=text;
   Notice.Visibility=Visibility.Visible;
 }
 void DismissNotice(object sender,RoutedEventArgs e)=>Notice.Visibility=Visibility.Collapsed;
 void FitResults(object sender,SizeChangedEventArgs e){
   if(e.NewSize.Height<=0)return;
   var dpi=VisualTreeHelper.GetDpi(Scroller).DpiScaleY;
   int count=Math.Max(1,(int)Math.Round(e.NewSize.Height/55));
   double row=Math.Max(40,Math.Floor(e.NewSize.Height*dpi/count)/dpi);
   int first=(int)Math.Round(Scroller.VerticalOffset/Convert.ToDouble(Rows.Tag));
   if(current!=null){
     int index=Rows.Items.IndexOf(current.Track);
     if(index>=0)first=Math.Clamp(first,Math.Max(0,index-count+1),index);
   }
   Rows.Tag=row;
   Scroller.ScrollToVerticalOffset(first*row);
 }
 void ScrollRows(object sender,MouseWheelEventArgs e){
   double row=Convert.ToDouble(Rows.Tag);
   var step=Math.Max(1,SystemParameters.WheelScrollLines);
   Scroller.ScrollToVerticalOffset((Math.Round(Scroller.VerticalOffset/row)-Math.Sign(e.Delta)*step)*row);
   e.Handled=true;
 }
 void StopClick(object sender,RoutedEventArgs e)=>Stop();
 void StopLoading(){
   request=null;
   loadingTrack?.SetPreview("试听");
   loadingTrack=null;
   Loading.Visibility=Visibility.Collapsed;
   Submit.Content="搜索";
   StatusChanged?.Invoke("在线搜索");
 }
 internal void Stop(){
   request?.Cancel();
   StopLoading();
   clock.Stop();
   current?.Track.SetPreview("试听");
   current=null;
   NowPlaying.Visibility=Notice.Visibility=Visibility.Collapsed;
   NowPlaying.DataContext=null;
   var player=output;
   output=null;
   player?.Dispose();
   reader?.Dispose();
   reader=null;
 }

 // Only the current request may change the UI, including delayed progress callbacks.
 async Task RequestAsync(OnlineTrack? song,Func<CancellationToken,Task> action){
   Stop();
   using var active=new CancellationTokenSource();
   request=active;
   loadingTrack=song;
   loadingTrack?.SetPreview("取消");
   LoadText.Text=song==null?"正在搜索…":"正在获取音频 · "+song.Title;
   if(song==null)Submit.Content="取消";
   Progress.Value=0;
   Progress.Visibility=song==null?Visibility.Collapsed:Visibility.Visible;
   Loading.Visibility=Visibility.Visible;
   StatusChanged?.Invoke(song==null?"搜索中":"加载音频");
   try{
     await action(active.Token);
   }catch(Exception e){
     if(active.IsCancellationRequested)return;
     Stop();
     if(e is NoPublicAudioException)song?.MarkUnavailable();
     Warn(e switch{
       OperationCanceledException=>"连接超时，请稍后重试。",
       HttpRequestException or IOException=>"暂时无法连接音乐服务，请检查网络后重试。",
       NoPublicAudioException or InvalidDataException=>e.Message,
       _=>song==null?"搜索结果无法读取，请稍后重试。":"无法播放这首歌，请检查音频设备或换个版本。"
     });
   }finally{
     if(request==active)StopLoading();
   }
 }

 void QueryKey(object sender,KeyEventArgs e){
   if(e.Key==Key.Enter){e.Handled=true;Find(Query.Text);}
 }
 void SubmitQuery(object sender,RoutedEventArgs e){
   if(request!=null && loadingTrack==null){Stop();return;}
   Find(Query.Text);
 }
 void Suggestion(object sender,RoutedEventArgs e)=>Find((string)((Button)sender).Content);
 void PageClick(object sender,RoutedEventArgs e)=>Find(lastQuery,page+(sender==Next?1:-1));
 void ResetQuery(object sender,RoutedEventArgs e){
   Stop();
   Query.Clear();Query.Focus();
   Rows.ItemsSource=null;
   ShowIntro(false);
 }
 void ShowIntro(bool empty){
   Intro.Visibility=Visibility.Visible;
   ResultPane.Visibility=Visibility.Collapsed;
   Headline.Text=empty?"没有找到相关歌曲":"想演奏哪首歌？";
   Hint.Text=empty?"试试更短的歌名，或直接搜索歌手。":"输入歌名或歌手，先试听，再把喜欢的版本导入曲库。";
 }
 internal async void Find(string title,int index=0){
   title=title.Trim();
   if(title.Length==0){Query.Focus();Warn("请输入歌名或歌手。");return;}
   if(index<0)return;
   Query.Text=title;
   Query.CaretIndex=title.Length;
   if(index==0){
     Recent.Remove(title);Recent.Insert(0,title);
     if(Recent.Count>7)Recent.RemoveAt(Recent.Count-1);
   }
   await RequestAsync(null,async ct=>{
     var result=await OnlineMusic.SearchAsync(title,index,source,ct);
     ct.ThrowIfCancellationRequested();
     if(index>0 && result.Tracks.Length==0){Warn("没有更多结果了。");Next.IsEnabled=false;return;}
     lastQuery=title;page=index;
     Rows.ItemsSource=result.Tracks;
     if(result.Tracks.Length==0){ShowIntro(true);return;}
     Intro.Visibility=Visibility.Collapsed;
     ResultPane.Visibility=Visibility.Visible;
     ResultSummary.Text=$"「{title}」的搜索结果"+(result.Total is int count?$"  ·  {count} 首":"");
     Previous.IsEnabled=page>0;Next.IsEnabled=result.HasMore;
     PageInfo.Text=result.Total is int total?$"{page+1} / {Math.Ceiling(total/(double)OnlineMusic.PageSize)}":$"第 {page+1} 页";
     Scroller.ScrollToTop();
   });
 }

 void PreviewTrack(object sender,RoutedEventArgs e){
   if(((Button)sender).DataContext is not OnlineTrack song)return;
   if(song==loadingTrack){Stop();return;}
   if(current?.Track==song && output!=null){
     try{
       if(output.PlaybackState==PlaybackState.Playing){output.Pause();ShowPlaying(false);}
       else{output.Play();ShowPlaying(true);}
     }catch{Stop();Warn("试听中断，请检查音频设备。");}
   }else LoadTrack(song,false);
 }
 void ImportTrack(object sender,RoutedEventArgs e){
   if(((Button)sender).DataContext is not OnlineTrack song || !song.CanImport)return;
   if(current?.Track==song){
     var ready=current;
     Stop();
     ImportRequested?.Invoke(ready);
   }else LoadTrack(song,true);
 }
 async void LoadTrack(OnlineTrack song,bool import){
   if(!song.CanPlay)return;
   await RequestAsync(song,async ct=>{
     var progress=new Progress<int>(value=>{if(request?.Token==ct)Progress.Value=value;});
     var audio=await OnlineMusic.AudioAsync(song,quality,ct,progress);
     ct.ThrowIfCancellationRequested();
     var length=await Task.Run(()=>{using var source=audio.Open();return source.TotalTime;},ct);
     ct.ThrowIfCancellationRequested();
     song.CheckDuration(length,audio.Trial);
     StopLoading();
     if(import){
       if(song.CanImport)ImportRequested?.Invoke(audio);
       else Warn(song.ImportLimit+"，请换个版本或导入本地文件。");
     }else StartPreview(audio);
   });
 }

 void StartPreview(OnlineAudio audio){
   current=audio;
   reader=audio.Open();
   var device=output=new WasapiOut();
   device.PlaybackStopped+=(_,e)=>Dispatcher.BeginInvoke(()=>{
     if(output!=device)return;
     Stop();
     if(e.Exception!=null)Warn("试听中断，请检查音频设备或换个版本。");
   });
   // Volume is applied to this stream only. The silent smoke test leaves Windows volume untouched.
   device.Init(new VolumeSampleProvider(reader.ToSampleProvider()){Volume=PreviewVolume});
   NowPlaying.DataContext=audio.Track;
   ActualQuality.Text=audio.Quality;
   NowPlaying.Visibility=Visibility.Visible;
   UpdatePosition(0);
   Seek.Maximum=reader.TotalTime.TotalSeconds;
   TotalTime.Text=TimeLabel(Seek.Maximum);
   if(!audio.Track.CanImport)Warn(audio.Track.ImportLimit+"，这首歌只能试听。");
   device.Play();
   ShowPlaying(true);clock.Start();
 }
 void ShowPlaying(bool playing){
   current?.Track.SetPreview(playing?"暂停":"继续");
   PauseSymbol.Data=Geometry.Parse(playing?"M0,0 H4 V14 H0 Z M9,0 H13 V14 H9 Z":"M1,0 L13,7 L1,14 Z");
   StatusChanged?.Invoke(playing?"试听中":"已暂停");
 }
 static string TimeLabel(double seconds)=>$"{(int)seconds/60:00}:{(int)seconds%60:00}";
 void UpdatePosition(double seconds){
   updating=true;
   Seek.Value=seconds;
   Elapsed.Text=TimeLabel(seconds);
   updating=false;
 }
 void SeekChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
   if(updating || reader==null)return;
   try{
     reader.CurrentTime=TimeSpan.FromSeconds(e.NewValue);
     Elapsed.Text=TimeLabel(e.NewValue);
   }catch{Stop();Warn("无法跳转到该位置，请重新试听。");}
 }
}
