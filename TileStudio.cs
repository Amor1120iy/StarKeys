using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using static System.Math;

public partial class TileStudio : UserControl {
    sealed record Snapshot(TilePlan Plan, int Slot=0, int Lane=0, bool Edited=false);
    enum PreviewState { Idle, Preparing, Playing, Paused }
    readonly List<TileScore> midis = [];
    readonly List<object> sources = [];
    readonly Dictionary<object,Snapshot> drafts = new(ReferenceEqualityComparer.Instance);
    readonly List<Snapshot> undo=[], redo=[];
    readonly List<TextBlock> stock=[];
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(33)};
    object? current, lastLibrary;
    TilePlan? plan;
    MediaPlayer? player;
    CancellationTokenSource? preparation;
    string? previewPath;
    PreviewState preview;
    bool updating, edited, exporting;
    int origin;
    int[] tracks=[];
    double[] densities=[];
    int protectedCount;
    internal event Action? ImportRequested;
    internal event Action? DeleteRequested;
    internal event Action<string>? StatusChanged;
    internal TilePlan? Plan => plan;
    internal object? SelectedScore => current;
    internal double PreviewVolume {
        get=>VolumeSlider.Value/100;
        set=>VolumeSlider.Value=100*value;
    }
    internal string? PreviewPath=>previewPath;

    public TileStudio() {
        InitializeComponent();
        updating=true;
        PitchShift.ItemsSource=new[]{"自动"}.Concat(Enumerable.Range(-12,25).Select(v=>v.ToString("+0;-0;0"))).ToArray();
        string[] labels=["C","C♯","D","D♯","E","F","F♯","G","G♯","A","A♯","B"];
        var pitches=Enumerable.Range(0,128).Select(p=>$"{labels[p%12]}{p/12-1} · {p}").ToArray();
        Lower.ItemsSource=pitches; Upper.ItemsSource=pitches;
        for(int i=0;i<8;i++) {
            int key=i;
            var pair=new StackPanel();
            pair.Children.Add(new TextBlock {Text=$"{Tiles.Labels[i]}   {Tiles.Names[i]}",FontWeight=FontWeights.Bold,FontSize=15,TextAlignment=TextAlignment.Center});
            var quantity=new TextBlock {HorizontalAlignment=HorizontalAlignment.Center,FontSize=12,Margin=new Thickness(0,2,0,0)};
            pair.Children.Add(quantity);stock.Add(quantity);
            var button=new Button {Margin=new Thickness(4,0,4,0),Padding=new Thickness(1),Background=TileArt.Fill[i],
                BorderThickness=new Thickness(0),Foreground=Brushes.MidnightBlue,Content=pair,ToolTip=$"放置或替换为 {Tiles.Names[i]}  ·  数字键 {i+1}"};
            button.Click+=(_,_)=>Edit("set",key);
            Keys.Children.Add(button);
        }
        SourceBox.SelectionChanged+=(_,_)=>{if(!updating)SelectSource();};
        foreach(var box in new[]{Motion,Density,PitchShift,TrackBox,Voicing,Lower,Upper})
            box.SelectionChanged+=(_,_)=>{if(!updating)Rebuild();};
        foreach(var box in new[]{Half,Dual,Simulate})box.Click+=(_,_)=>Rebuild();
        ApplyClip.Click+=(_,_)=>Rebuild();
        ResetClip.Click+=(_,_)=>{ClipStart.Text="0";ClipEnd.Clear();Rebuild();};
        Octave.Click+=(_,_)=>SetBand(true);
        AllPitches.Click+=(_,_)=>SetBand(false);
        Motion.ToolTip="走路或跑步经过 20 格所需的估计时间";
        ImportButton.Click+=(_,_)=>{Stop();ImportRequested?.Invoke();};
        CopyButton.Click+=(_,_)=>Copy();
        ExportButton.Click+=(_,_)=>Export();
        DeleteScore.Click+=(_,_)=>{Stop();DeleteRequested?.Invoke();};
        ZoomIn.Click+=(_,_)=>Zoom(1);ZoomOut.Click+=(_,_)=>Zoom(-1);
        Play.Click+=(_,_)=>TogglePlay();
        FromHere.Click+=(_,_)=>Begin(Board.Slot);
        StopButton.Click+=(_,_)=>Stop();
        VolumeSlider.ValueChanged+=(_,_)=>{if(player!=null)player.Volume=PreviewVolume;};
        Board.SizeChanged+=(_,_)=>Range();
        Board.MouseLeftButtonDown+=(_,e)=>{
            if(plan==null)return;
            Stop();
            var p=e.GetPosition(Board);
            if(p.Y>=Board.MapTop && p.X>=TileStrip.MarginX){
                Board.CaptureMouse();
                Jump(p.X);
                e.Handled=true;
                return;
            }
            var (slot,lane)=Board.Pick(p);
            Select(slot,lane);
            if(plan.At(slot,lane) is Brick hit) Audition(hit.Key);
            e.Handled=true;
        };
        Board.MouseMove+=(_,e)=>{if(Board.IsMouseCaptured)Jump(e.GetPosition(Board).X);};
        Board.MouseLeftButtonUp+=(_,_)=>Board.ReleaseMouseCapture();
        Board.MouseWheel+=(_,e)=>{
            int dir=Sign(e.Delta);
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control))Zoom(dir);
            else Pan.Value-=dir*6;
            e.Handled=true;
        };
        Pan.ValueChanged+=(_,_)=>{Board.LeftSlot=Pan.Value;Board.InvalidateVisual();};
        BackStep.Click+=(_,_)=>Edit("move",-Step);
        NextStep.Click+=(_,_)=>Edit("move",Step);
        InsertGap.Click+=(_,_)=>Edit("space",Step);
        RemoveGap.Click+=(_,_)=>Edit("space",-Step);
        Erase.Click+=(_,_)=>Edit("remove");
        Undo.Click+=(_,_)=>History(false);
        Redo.Click+=(_,_)=>History(true);
        clock.Tick+=(_,_)=>{
            if(plan==null || player==null || preview!=PreviewState.Playing)return;
            double slot=origin+player.Position.TotalSeconds*plan.Config.Speed*2;
            Board.Playhead=Min(slot,plan.Length);
            Reveal(Board.Playhead);
            Board.InvalidateVisual();
        };
        updating=false;
    }
    int Step=>plan?.Config.Step??1;

    internal void LoadSongs(IEnumerable<Song> library,Song? selected,IEnumerable<TileScore>? additions=null,int protectedCount=0) {
        Stop();
        updating=true;
        sources.Clear();
        sources.AddRange(library.Cast<object>());
        this.protectedCount=protectedCount;
        object? target=current;
        if(!ReferenceEquals(selected,lastLibrary) || target==null || additions!=null)target=selected;
        lastLibrary=selected;
        if(additions!=null)foreach(var midi in additions){midis.Add(midi);target=midi;}
        sources.AddRange(midis);
        foreach(var key in drafts.Keys.Where(k=>!sources.Any(x=>ReferenceEquals(x,k))).ToArray())drafts.Remove(key);
        if(target==null || !sources.Any(x=>ReferenceEquals(x,target)))target=sources.FirstOrDefault();
        SourceBox.ItemsSource=null;
        SourceBox.ItemsSource=sources;
        SourceBox.SelectedItem=target;
        updating=false;
        if(!ReferenceEquals(target,current))SelectSource();
        else { if(plan!=null)UpdateInfo(); UpdateDeleteButton(); }
    }
    internal void RemoveMidi(TileScore midi) {
        int index=midis.FindIndex(x=>ReferenceEquals(x,midi));
        if(index<0)return;
        midis.RemoveAt(index);
        if(ReferenceEquals(current,midi)) {
            Stop();
            current=null;
            plan=null;
            Board.InvalidateVisual();
            LoadSongs(sources.OfType<Song>().ToList(),null,null,protectedCount);
            return;
        }
        sources.RemoveAll(x=>ReferenceEquals(x,midi));
        updating=true;
        SourceBox.ItemsSource=null;
        SourceBox.ItemsSource=sources;
        SourceBox.SelectedItem=current;
        updating=false;
        UpdateDeleteButton();
    }
    void UpdateDeleteButton() {
        if(DeleteScore==null)return;
        int index=current is Song s ? sources.FindIndex(x=>ReferenceEquals(x,s)) : -1;
        bool can=current is TileScore || index>=protectedCount;
        DeleteScore.IsEnabled=can;
        DeleteScore.ToolTip=current==null ? "请先选择曲谱" : can
            ? (current is TileScore ? "从本次音乐地砖列表移除所选 MIDI，原文件保留" : "从曲库和音乐地砖移除所选曲谱，原文件保留")
            : "内置曲谱不可删除";
    }
    void SelectSource() {
        Stop();
        if(current!=null && plan!=null && SourceBox.Items.Cast<object>().Any(x=>ReferenceEquals(x,current)))drafts[current]=Capture();
        current=SourceBox.SelectedItem;
        UpdateDeleteButton();
        undo.Clear();redo.Clear();
        if(current==null)return;
        var score=current is TileScore midi ? midi : TileScore.From((Song)current);
        updating=true;
        MidiTools.Visibility=score.Midi?Visibility.Visible:Visibility.Collapsed;
        tracks=score.Midi ? [0,..score.Hits.Select(n=>n.Track).Distinct().Order()] : [0];
        TrackBox.ItemsSource=tracks.Select(i=>i==0 ? (score.Midi?"全部音轨":"曲库旋律") : $"音轨 {i}").ToArray();
        TrackBox.IsEnabled=score.Midi;Voicing.IsEnabled=score.Midi;
        updating=false;
        if(drafts.TryGetValue(current,out var draft)){Restore(draft);return;}
        try {Restore(new(Tiles.Build(score,new())));}
        catch(Exception ex) when(ex is InvalidOperationException) {
            // Still allow the user to select a shorter range for an unusually long MIDI.
            Restore(new(new TilePlan(score,new(),Tiles.Recommend(score.Bpm,new()),0,[],0,0,0)));
            Notice(ex.Message,true);
        }
    }
    static double Seconds(TextBox box) {
        if(string.IsNullOrWhiteSpace(box.Text))return 0;
        if(!double.TryParse(box.Text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double v)
            || !double.IsFinite(v) || v<0)throw new InvalidOperationException("时间请填写非负秒数，例如 12.5。");
        return v;
    }
    void SetBand(bool narrow){
        if(plan==null)return;
        int low=0;
        if(narrow){
            int[] weights=new int[128];
            var c=plan.Config;
            foreach(var n in plan.Source.Hits)
                if((c.Track==0||n.Track==c.Track) && n.Ms>=c.Start*1000 && (c.End==0 || n.Ms<c.End*1000))
                    weights[n.Pitch]+=n.Strength;
            low=Enumerable.Range(0,116).MaxBy(p=>weights.Skip(p).Take(13).Sum());
        }
        updating=true;
        Lower.SelectedIndex=low;Upper.SelectedIndex=narrow?low+12:127;
        updating=false;Rebuild();
    }
    void Rebuild(){
        if(updating || plan==null)return;
        Stop();
        try{
            bool half=Half.IsChecked==true;
            double cells=Density.SelectedIndex<=0 ? 0 : densities[Density.SelectedIndex-1];
            if(!Tiles.Beats(half).Contains(cells))cells=0;
            var options=new TileConfig(Motion.SelectedIndex==1,half,Dual.IsChecked==true,cells,
                PitchShift.SelectedIndex==0?null:PitchShift.SelectedIndex-13,tracks[TrackBox.SelectedIndex],
                Seconds(ClipStart),Seconds(ClipEnd),Simulate.IsChecked==true,Lower.SelectedIndex,Upper.SelectedIndex,Voicing.SelectedIndex);
            if(options==plan.Config && plan.Bricks.Length>0)return;
            var next=Tiles.Build(plan.Source,options);
            Remember();
            Restore(new(next));
        }catch(InvalidOperationException ex){
            SyncControls();Notice(ex.Message,true);
        }
    }
    void SyncControls() {
        if(plan==null)return;
        updating=true;
        var c=plan.Config;
        Motion.SelectedIndex=c.Run?1:0;
        Half.IsChecked=c.Half;Dual.IsChecked=c.Dual;Simulate.IsChecked=c.Simulate;
        TrackBox.SelectedIndex=Array.IndexOf(tracks,c.Track);
        PitchShift.SelectedIndex=c.Transpose is int k?k+13:0;
        Lower.SelectedIndex=c.Low;Upper.SelectedIndex=c.High;Voicing.SelectedIndex=c.Pick;
        ClipStart.Text=c.Start.ToString(CultureInfo.InvariantCulture);
        ClipEnd.Text=c.End==0?"":c.End.ToString(CultureInfo.InvariantCulture);
        densities=Tiles.Beats(c.Half);
        Density.ItemsSource=new[]{$"自动 · {Tiles.Recommend(plan.Source.Bpm,c):0.#}"}.Concat(densities.Select(d=>d.ToString("0.#"))).ToArray();
        Density.SelectedIndex=Array.IndexOf(densities,c.PerBeat)+1;
        updating=false;
    }
    Snapshot Capture()=>new(plan!,Board.Slot,Board.Lane,edited);
    void Remember(){
        undo.Add(Capture());
        if(undo.Count>60)undo.RemoveAt(0);
        redo.Clear();
    }
    void Restore(Snapshot next) {
        Stop();
        bool reset=plan?.Config!=next.Plan.Config || plan.Source!=next.Plan.Source;
        plan=Board.Plan=next.Plan;edited=next.Edited;
        if(reset) {SyncControls();Pan.Value=0;}
        UpdateInfo();
        Select(next.Slot,next.Lane,false);
    }
    internal void History(bool forward) {
        var from=forward?redo:undo;
        if(from.Count==0 || plan==null)return;
        (forward?undo:redo).Add(Capture());
        var item=from[^1];from.RemoveAt(from.Count-1);
        Restore(item);Board.Focus();
    }
    void UpdateInfo(){
        if(plan==null)return;
        Counts.Text=plan.Stats+(edited?"   ·   已编辑":"");
        Info.Text=$"原曲 {plan.Source.Bpm:0.#} BPM   ·   {plan.Tuning}   ·   顺移 {plan.Moved}   省略 {plan.Skipped}   半音近似 {plan.Approx}";
        Info.ToolTip=Info.Text+"。统计基于生成时的旋律，过密音符最多顺移 1 格。";
        Notice(plan.Config.Dual?"从 0 格沿两排接缝移动。每块砖占 1 格，空白处留空。":"从 0 格向右读。点击格位，再点下方色块或按数字 1–8 改音。");
        for(int i=0;i<8;i++)stock[i].Text=plan.Count(i)+" 块";
        Undo.IsEnabled=undo.Count>0;Redo.IsEnabled=redo.Count>0;
        Play.IsEnabled=CopyButton.IsEnabled=FromHere.IsEnabled=plan.Bricks.Length>0;
        ExportButton.IsEnabled=!exporting && plan.Bricks.Length>0;
        Range();Board.InvalidateVisual();
    }
    void Notice(string s,bool warning=false) {
        Hint.Text=s;Hint.ToolTip=s;
        Hint.Foreground=warning?Brushes.Firebrick:(Brush)FindResource("Muted");
    }
    void Range() {
        Pan.ViewportSize=Board.View;Pan.LargeChange=Board.View*.85;
        Pan.Maximum=Max(0,Max((plan?.Length??0)+12,Board.Slot+4)-Board.View);
        Board.InvalidateVisual();
    }
    void Zoom(int dir){
        Board.Cell=Clamp(Board.Cell+dir*8,36,92);Range();Reveal(Board.Playhead>=0?Board.Playhead:Board.Slot);
    }
    void Jump(double x){
        int slot=Board.MapSlot(x)/Step*Step;
        Pan.Value=Max(0,slot-Board.View/2);
        Select(slot,Board.Lane);
    }
    void Reveal(double slot){
        if(slot<Pan.Value || slot+2>Pan.Value+Board.View)
            Pan.Value=Max(0,slot-Board.View*.2);
    }
    internal void Select(int slot,int lane,bool focus=true) {
        if(plan==null)return;
        Board.Slot=Clamp(slot,0,Tiles.Limit);
        Board.Lane=plan.Config.Dual?Clamp(lane,0,1):0;
        var brick=plan.At(Board.Slot,Board.Lane);
        Selection.Text=$"{(Board.Lane==0?"主排":"副排")}  ·  {Tiles.Pos(Board.Slot)} 格  ·  "+(brick.HasValue?Tiles.Names[brick.Value.Key]:"空位");
        Erase.IsEnabled=BackStep.IsEnabled=NextStep.IsEnabled=brick.HasValue;
        Range();Reveal(Board.Slot);
        if(focus)Board.Focus();
    }
    internal void Edit(string action,int n=0,bool sound=true) {
        if(plan==null)return;
        Stop();
        try{
            var next=plan.Edit(Board.Slot,Board.Lane,action,n);
            if(next==plan)return;
            Remember();
            int slot=Board.Slot+(action is "move" or "space" ? n : 0);
            Restore(new(next,slot,Board.Lane,true));
            Board.Focus();
            if(action=="set" && sound)Audition(n);
        }catch(InvalidOperationException ex){Notice(ex.Message,true);}
    }

    internal void Stop(){
        clock.Stop();preview=PreviewState.Idle;
        preparation?.Cancel();preparation=null;
        var old=player;player=null;
        var path=previewPath;previewPath=null;
        try{old?.Close();}finally{if(path!=null)_=RemoveWave(path);}
        Board.Playhead=-1;Board.InvalidateVisual();
        Play.Content="试听踩砖";StopButton.IsEnabled=false;
        StatusChanged?.Invoke("音乐地砖");
    }
    static async Task RemoveWave(string path) {
        // Windows may briefly retain the file while the media pipeline shuts down.
        for(int i=0;i<7;i++){
            try{File.Delete(path);return;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                await Task.Delay(30<<i).ConfigureAwait(false);
            }
        }
    }
    async void Output(TileAudio audio,bool follow) {
        using var loading=new CancellationTokenSource();
        preparation=loading;
        string path=Path.Combine(Path.GetTempPath(),"StarKeys-tiles-"+Guid.NewGuid().ToString("N")+".wav");
        if(follow){
            preview=PreviewState.Preparing;
            Play.Content="取消";StopButton.IsEnabled=true;StatusChanged?.Invoke("准备试听");
        }
        try {
            await Task.Run(()=>audio.WriteWave(path,loading.Token),loading.Token);
            if(loading.IsCancellationRequested)return;
            var device=player=new MediaPlayer{Volume=PreviewVolume};
            previewPath=path;
            device.MediaOpened+=(_,_)=>{
                if(player!=device)return;
                device.Volume=PreviewVolume;
                device.Play();
                if(follow){
                    preview=PreviewState.Playing;clock.Start();Play.Content="暂停";
                    StatusChanged?.Invoke("踩砖试听");
                }
            };
            device.MediaEnded+=(_,_)=>{if(player==device)Stop();};
            device.MediaFailed+=(_,e)=>{
                if(player!=device)return;
                Stop();Notice("无法播放地砖试听文件。"+e.ErrorException.Message,true);
            };
            device.Open(new Uri(path,UriKind.Absolute));
        }catch(Exception ex){
            if(!loading.IsCancellationRequested){
                Stop();Notice("无法准备地砖试听。"+ex.Message,true);
            }
        }finally{
            if(preparation==loading)preparation=null;
            if(previewPath!=path)_=RemoveWave(path);
        }
    }
    void Audition(int key){
        if(plan!=null)Output(new TileAudio([new Brick(0,0,key)],plan.Config,0),false);
    }
    void Begin(int slot) {
        Stop();
        if(plan==null || !plan.Bricks.Any(b=>b.Slot>=slot)) { Notice("选中位置之后没有音砖。",true);return; }
        origin=slot;
        Output(new TileAudio(plan.Bricks,plan.Config,slot),true);
    }
    void TogglePlay(){
        if(preview==PreviewState.Preparing){Stop();return;}
        if(preview==PreviewState.Idle || player==null){Begin(0);return;}
        try{
            if(preview==PreviewState.Playing){player.Pause();preview=PreviewState.Paused;clock.Stop();Play.Content="继续";StatusChanged?.Invoke("已暂停");}
            else{player.Play();preview=PreviewState.Playing;clock.Start();Play.Content="暂停";StatusChanged?.Invoke("踩砖试听");}
        }catch{Stop();Notice("请检查音频设备后重试。",true);}
    }

    internal void Copy(){
        if(plan==null || plan.Bricks.Length==0)return;
        try{Clipboard.SetText(TileArt.ListText(plan));Notice("已复制坐标、唱名和每种地砖的用量。");}
        catch(Exception ex){Notice("复制失败，"+ex.Message,true);}
    }
    internal async void Export(){
        if(exporting || plan==null || plan.Bricks.Length==0)return;
        Stop();
        var snapshot=plan;
        var rows=TileArt.Rows(snapshot);
        int pages=(rows.Length-2)/TileArt.PageRows+1;
        var dialog=new SaveFileDialog{Filter="地砖蓝图 PNG|*.png",FileName=plan.Source.Name+"-音乐地砖.png",
            Title=pages==1?"导出铺设蓝图":$"导出 {pages} 张铺设蓝图（自动添加页码）"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        exporting=true;
        ExportButton.IsEnabled=false;
        try{
            string root=Path.Combine(Path.GetDirectoryName(dialog.FileName)!,Path.GetFileNameWithoutExtension(dialog.FileName));
            string[] files=Enumerable.Range(1,pages).Select(i=>pages==1?dialog.FileName:$"{root}-{i:00}.png").ToArray();
            if(pages>1 && files.Any(File.Exists))throw new IOException("存在同名分页，请换个文件名。");
            for(int i=0;i<pages;i++){
                Notice($"正在导出《{snapshot.Source.Name}》 · 第 {i+1} / {pages} 页");
                await Dispatcher.Yield(DispatcherPriority.Background);
                string temp=files[i]+"."+Guid.NewGuid()+".tmp";
                try{
                    TileArt.SavePage(snapshot,rows,i,pages,temp);
                    File.Move(temp,files[i],pages==1);
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
            Notice($"已导出 {pages} 张蓝图，首张为 {files[0]}");
        }catch(Exception ex){Notice("导出失败，"+ex.Message,true);}
        finally {exporting=false;ExportButton.IsEnabled=plan?.Bricks.Length>0;}
    }
    internal bool Shortcut(KeyEventArgs e){
        if(plan==null)return false;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(Keyboard.FocusedElement is ComboBox box && box.IsDropDownOpen)return false;
        if(key==Key.Escape){Stop();Board.Focus();return true;}
        if(Keyboard.FocusedElement is TextBox) {
            if(key!=Key.Enter)return false;
            Rebuild();Board.Focus();return true;
        }
        if(Keyboard.Modifiers==ModifierKeys.Control){
            switch(key){
                case Key.Z: History(false);break;
                case Key.Y: History(true);break;
                case Key.C: Copy();break;
                case Key.S: Export();break;
                case Key.O: ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));break;
                default:return false;
            }
            return true;
        }
        if(key==Key.Space){TogglePlay();return true;}
        if(VolumeSlider.IsKeyboardFocusWithin)return false;
        if(!Board.IsKeyboardFocused && Keyboard.FocusedElement is ComboBox or Button)return false;
        if(key is >=Key.NumPad1 and <=Key.NumPad8)key=Key.D1+(key-Key.NumPad1);
        switch(key){
            case >= Key.D1 and <=Key.D8:Edit("set",key-Key.D1);break;
            case Key.Left:case Key.Right:
                int delta=key==Key.Left?-Step:Step;
                if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))Edit("move",delta);
                else Select(Board.Slot+delta,Board.Lane);
                break;
            case Key.Up:case Key.Down:Select(Board.Slot,key==Key.Up?0:1);break;
            case Key.Delete:case Key.Back:Edit("remove");break;
            case Key.OemPlus:case Key.Add:Edit("space",Step);break;
            case Key.OemMinus:case Key.Subtract:Edit("space",-Step);break;
            case Key.Enter:Begin(Board.Slot);break;
            default:return false;
        }
        return true;
    }
}
