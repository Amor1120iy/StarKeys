using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class OnlineChecks {
 static IEnumerable<Button> Buttons(DependencyObject parent){
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
     var child=VisualTreeHelper.GetChild(parent,i);
     if(child is Button button)yield return button;
     else foreach(var nested in Buttons(child))yield return nested;
   }
 }
 static void Click(Button button){
   if(!button.IsEnabled)throw new Exception("Disabled button "+button.Name);
   button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 }
 static void Render(FrameworkElement content,string name,int width=1160,int height=754){
   content.Measure(new Size(width,height));content.Arrange(new Rect(0,0,width,height));content.UpdateLayout();
   var surface=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
   surface.Render(content);
   var encoder=new PngBitmapEncoder();
   encoder.Frames.Add(BitmapFrame.Create(surface));
   using var file=File.Create(name+".png");encoder.Save(file);
 }
 internal static void Run(){
   var log=new List<string>();
   var loop=new DispatcherFrame();
   Dispatcher.CurrentDispatcher.BeginInvoke(async ()=>{
     try{
       using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(220));
       var ct=timeout.Token;
       var temp=Directory.CreateTempSubdirectory("StarKeys-online-");
       var ui=new Studio(temp.FullName);
       var view=(FrameworkElement)ui.Content;
       var search=ui.Search;
       search.PreviewVolume=0;
       async Task Until(Func<bool> condition){
         while(!condition()){
           if(search.Notice.Visibility==Visibility.Visible)throw new Exception(search.Message.Text);
           if(ui.Overlay.Visibility==Visibility.Visible)throw new Exception(ui.Explanation.Text);
           await Task.Delay(40,ct);
         }
       }
       ui.Measure(new Size(1160,754));ui.Arrange(new Rect(0,0,1160,754));ui.UpdateLayout();
       Click(ui.OnlineNav);
       Render(view,"search-home");
       search.Query.Text="团子大家族";Click(search.Submit);
       await Until(()=>!search.Busy);
       if(search.Rows.Items.Count==0)throw new Exception("Search failed: "+search.Message.Text);
       Render(view,"search-results");
       log.Add($"Search: {search.ResultSummary.Text}, {search.Rows.Items.Count} results");
       var song=search.Rows.Items.Cast<OnlineTrack>().First(t=>t.CanImport && t.Title.Contains("钢琴"));
       var actions=Buttons(search.Rows).Where(b=>b.DataContext==song).ToArray();
       Click(actions.First(b=>b.Name=="PlayButton"));
       await Until(()=>search.NowPlaying.Visibility==Visibility.Visible && search.Seek.Value>.3);
       log.Add($"Playing: {song.Name}, {search.Seek.Maximum:F1}s, {search.ActualQuality.Text}");
       Click(search.Pause);
       if(song.Preview!="继续")throw new Exception("Pause");
       search.Seek.Value=38;
       Click(search.Pause);
       await Until(()=>search.Seek.Value>38.2);
       if(song.Preview!="暂停" || search.Seek.Value>42)throw new Exception("Seek");
       Render(view,"search-small",1044,670);
       Render(view,"search-preview");
       log.Add($"Pause, resume and seek passed, position {search.Elapsed.Text}.");
       Click(Buttons(search.NowPlaying).First(b=>b.Content as string=="导入识谱"));
       if(ui.OnlinePage.Visibility==Visibility.Visible || search.Busy)throw new Exception("Import transition");
       await Until(()=>ui.Add.IsEnabled);
       var score=(Song)ui.Library.SelectedItem;
       log.Add($"Score: {score.Name}, {score.Melody.Length} notes, {score.Chords.Length} chords, {score.Bpm} BPM");
       if(score.Name!=song.Name || !score.Arranged || score.Melody.Length==0 || score.Chords.Length==0 ||
          temp.GetFiles("*.json").Length!=1 || temp.GetFiles("*.mp3").Length!=0)throw new Exception("Import failed: "+ui.Log.Text);
       Click(ui.OnlineNav);
       ui.AutoArrange.IsChecked=false;
       ui.OnlineQuality.SelectedIndex=0;
       Click(actions.First(b=>b.Name!="PlayButton"));
       await Until(()=>!search.Busy && ui.Add.IsEnabled);
       var copy=(Song)ui.Library.SelectedItem;
       if(copy.Name!=song.Name+" (2)" || copy.Arranged || temp.GetFiles("*.json").Length!=2)
         throw new Exception("Direct import failed: "+ui.Log.Text+" "+search.Message.Text);
       log.Add("Direct import without arranging, duplicate name and preservation of first score passed");
       Click(ui.OnlineNav);
       Click(search.Next);
       await Until(()=>!search.Busy);
       if(!search.Previous.IsEnabled || search.Rows.Items.Count==0)throw new Exception("Pagination failed");
       search.Find("小星星");
       Click(ui.HomeNav);
       await Task.Delay(400,ct);
       if(search.Busy || !search.Previous.IsEnabled || !ReferenceEquals(ui.Library.SelectedItem,copy))throw new Exception("Cancel and return");
       log.Add("Pagination, cancellation, return and isolated score persistence passed");
       Click(ui.OnlineNav);
       search.Query.Text="小星星";
       ui.OnlineSource.SelectedIndex=1;
       await Until(()=>!search.Busy);
       if(search.Rows.Items.Count==0)throw new Exception("QQ search: "+search.Message.Text);
       ui.OnlineQuality.SelectedIndex=2;
       Render(view,"qq-results");
       var qq=search.Rows.Items.Cast<OnlineTrack>().First(t=>t.CanImport && t.Source=="tencent");
       Click(Buttons(search.Rows).First(b=>b.DataContext==qq && b.Name=="PlayButton"));
       await Until(()=>search.NowPlaying.Visibility==Visibility.Visible && search.Seek.Value>.3);
       log.Add($"QQ: {qq.Id}, {search.ActualQuality.Text}, {search.Seek.Maximum:F1}s");
       Render(view,"qq-preview");
       ui.AutoArrange.IsChecked=true;
       Click(Buttons(search.NowPlaying).First(b=>b.Content as string=="导入识谱"));
       await Until(()=>ui.Add.IsEnabled);
       if(ui.Library.SelectedItem is not Song qqScore || qqScore.Name!=qq.Name || !qqScore.Arranged || temp.GetFiles("*.json").Length!=3)
          throw new Exception("QQ import failed: "+ui.Log.Text);
       log.Add($"QQ score: {qqScore.Melody.Length} notes and {qqScore.Chords.Length} chords");
       log.Add("PASS");
     }catch(Exception e){log.Add(e.ToString());Environment.ExitCode=1;}
     finally{loop.Continue=false;}
   });
   Dispatcher.PushFrame(loop);
   File.WriteAllLines("online-checks.log",log);
 }
}

static class OfflineSearchChecks {
 internal static void Run(Studio ui,Action<System.Windows.Controls.Button> click,List<string> log){
   var page=OnlineMusic.Parse("""
     {"code":200,"data":{"total":42,"list":[
       {"id":5000000000,"name":" 星光 ","artist":"甲 / 乙","album":"夜曲","duration":123000,"fee":0},
       {"id":2,"name":"会员","duration":100000,"fee":1},
       {"id":3,"name":"下架","duration":100000,"status":-1},
       {"id":4,"name":"超时","duration":900001,"fee":0},
       {"id":5,"name":"未知时长"},
       {"id":6,"name":"片段","duration":180000,"fee":8},
       {"id":-1,"name":"无效编号"},{"id":8,"name":" "}
     ]}}
     """u8.ToArray(),1);
   if(page.Total!=42 || page.Tracks.Length!=6)throw new Exception("online result count");
   var rows=page.Tracks;
   var first=rows[0];
   if(first.Id!="5000000000" || first.Number!="21" || first.Title!="星光" || first.Artist!="甲 / 乙" ||
      first.Album!="夜曲" || first.Duration!="02:03")throw new Exception("online result metadata");
   first.CheckDuration(TimeSpan.FromMilliseconds(122900));
   if(!first.CanImport || rows[1].CanPlay || rows[2].CanPlay || rows[3].CanImport || rows[4].CanImport)
     throw new Exception("online availability");
   rows[5].CheckDuration(TimeSpan.FromSeconds(30));
   if(rows[5].CanImport || !rows[5].CanPlay)throw new Exception("preview clip should not be imported");
   first.MarkUnavailable();
   if(first.CanPlay || first.CanImport)throw new Exception("unavailable audio");
   if(OnlineMusic.Parse("""{"code":200,"data":{"list":[],"total":0}}"""u8.ToArray(),0).Tracks.Length!=0)
     throw new Exception("empty results");

   var qq=OnlineMusic.Parse("""{"code":200,"data":{"list":[{"id":1,"songmid":"0039MnYb0qxYhV","name":"QQ","duration":90000}],"hasMore":true,"total":null}}"""u8.ToArray(),0,"tencent");
   if(!qq.HasMore || qq.Total!=null || qq.Tracks.Single().Id!="0039MnYb0qxYhV")throw new Exception("songmid");
   qq.Tracks[0].CheckDuration(TimeSpan.FromSeconds(90),true);
   if(qq.Tracks[0].CanImport)throw new Exception("trial flag");
   using var sample=System.Text.Json.JsonDocument.Parse("""{"streamQuery":"action=stream&source=tencent&id=test&t=abc%2Bdef"}""");
   var streams=OnlineMusic.StreamLocations(sample.RootElement);
   if(streams.Length!=4 || streams.Any(u=>u.Scheme!="https" || !u.Query.EndsWith("abc%2Bdef")))throw new Exception("stream fallback");
   var name=OnlineMusic.SafeName(@"..\目录/歌:*?","甲 | 乙.");
   if(name.Length==0 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.EndsWith('.') ||
      OnlineMusic.SafeName("CON","")=="CON")throw new Exception("unsafe score filename");
   var source=new Uri("https://music.mutool.top/api");
   var cdn=OnlineMusic.AudioLocation(source,new Uri("http://m1.music.126.net/song.mp3?x=1"));
   if(cdn.AbsoluteUri!="https://m1.music.126.net/song.mp3?x=1")throw new Exception("CDN HTTPS upgrade");
   foreach(string url in new[]{"https://music.163.com/404","https://m1.music.126.net.example.org/a",
       "https://badmusic.126.net/a","https://user@m1.music.126.net/a","https://m1.music.126.net:8443/a"}){
     try{OnlineMusic.AudioLocation(source,new Uri(url));throw new Exception("unexpected audio redirect "+url);}
     catch(NoPublicAudioException){}
   }
   var selected=ui.Library.SelectedItem;
   click(ui.OnlineNav);
   if(ui.OnlinePage.Visibility!=System.Windows.Visibility.Visible || ui.PlayerPage.Visibility!=System.Windows.Visibility.Collapsed)
     throw new Exception("open online search");
   click(ui.HomeNav);
   if(ui.PlayerPage.Visibility!=System.Windows.Visibility.Visible || ui.OnlinePage.Visibility!=System.Windows.Visibility.Collapsed ||
      ui.Library.SelectedItem!=selected)throw new Exception("return to library");
   log.Add("Offline search: metadata, access limits, clip rejection, filenames, CDN redirects and navigation passed");
 }
}
