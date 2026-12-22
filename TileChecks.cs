using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class TileChecks {
    static void Require(bool value,string why) { if(!value)throw new Exception(why); }
    static byte[] Midi(){
        // Two tracks, then a tempo change, running status, a black key dyad and a drum event.
        byte[] tempo=[0,255,81,3,7,161,32,96,255,81,3,15,66,64,0,255,47,0];
        byte[] notes=[0,0x90,60,80,0,60,0,96,62,96,96,64,92,96,65,95,96,67,81,96,69,79,96,71,96,96,72,101,
            96,66,109,0,50,75,0,0x99,42,97,0,255,47,0];
        return [.. "MThd"u8,0,0,0,6,0,1,0,2,0,96,.. "MTrk"u8,0,0,0,(byte)tempo.Length,..tempo,
            .. "MTrk"u8,0,0,0,(byte)notes.Length,..notes];
    }
    static byte[] V(int value){
        var bytes=new List<byte>{(byte)(value&127)};
        for(value>>=7;value>0;value>>=7)bytes.Insert(0,(byte)((value&127)|128));
        return [..bytes];
    }
    static byte[] TrackOf(params (long Tick,byte[] Data)[] events){
        var data=new List<byte>();long last=0;
        foreach(var e in events.OrderBy(e=>e.Tick)){
            data.AddRange(V((int)(e.Tick-last)));data.AddRange(e.Data);last=e.Tick;
        }
        data.AddRange([0,255,47,0]);
        return [.."MTrk"u8,(byte)(data.Count>>24),(byte)(data.Count>>16),(byte)(data.Count>>8),(byte)data.Count,..data];
    }
    static byte[] Tempo(int micros)=>[255,81,3,(byte)(micros>>16),(byte)(micros>>8),(byte)micros];
    static byte[] On(int channel,int pitch,int velocity)=>[(byte)(0x90|channel),(byte)pitch,(byte)velocity];
    static byte[] Off(int channel,int pitch)=>[(byte)(0x80|channel),(byte)pitch,0];
    static byte[] PlaybackMidi(){
        // G 大调旋律 + G–C–D–G 伴奏 + 鼓轨；前两拍 120 BPM，后两拍 60 BPM。
        const int ppq=480;
        byte[] tempo=TrackOf((0L,Tempo(500000)),(1920L,Tempo(1000000)));
        int[] melody=[67,69,71,72,74,76,78,79];
        var melodyEvents=new List<(long Tick,byte[] Data)>();
        for(int i=0;i<melody.Length;i++){
            melodyEvents.Add((i*480L,On(0,melody[i],90)));
            melodyEvents.Add((i*480L+400,Off(0,melody[i])));
        }
        byte[] lead=TrackOf(melodyEvents.ToArray());
        int[][] chords=[[55,59,62],[60,64,67],[62,66,69],[55,59,62]];
        var chordEvents=new List<(long Tick,byte[] Data)>();
        for(int i=0;i<chords.Length;i++)foreach(int pitch in chords[i]){
            chordEvents.Add((i*960L,On(1,pitch,80)));
            chordEvents.Add((i*960L+900,Off(1,pitch)));
        }
        byte[] harmony=TrackOf(chordEvents.ToArray());
        byte[] drums=TrackOf((0L,On(9,36,110)),(120L,Off(9,36)),(480L,On(9,38,100)),(600L,Off(9,38)));
        return [.."MThd"u8,0,0,0,6,0,1,0,4,(byte)(ppq>>8),(byte)(ppq&255),..tempo,..lead,..harmony,..drums];
    }
    static void CheckRests(List<string> log) {
        // Include an empty start, adjacent notes, a half-cell rest, stacked and staggered
        // notes, and a long rest. Each slot is half a brick.
        Brick[] both=[new(0,0,0),new(3,0,2),new(3,1,4),new(5,0,7),
                         new(8,0,5),new(9,1,3),new(15,0,1),new(31,0,6)];
        foreach(bool run in new[]{false,true})foreach(bool dual in new[]{false,true})foreach(int start in new[]{0,2}){
            var pattern=both.Where(b=>dual || b.Lane==0).ToArray();
            var cfg=new TileConfig(Run:run,Dual:dual);
            var provider=new TileAudio(pattern,cfg,start);
            int rate=provider.WaveFormat.SampleRate;
            int At(int slot)=>(int)Math.Round((slot-start)*rate/(2*cfg.Speed));
            int length=At(pattern[^1].Slot+2);
            float[] all=new float[length+rate], buffer=new float[1003];
            int total=0;
            while(true){
                Array.Fill(buffer,.75f);
                int n=provider.Read(buffer,3,997);
                if(n==0)break;
                Require(buffer[2]==.75f && buffer[3+n]==.75f,"sample provider overrun");
                Array.Copy(buffer,3,all,total,n);total+=n;
            }
            int silent=0;
            float maxRest=0;
            for(int s=start;s<pattern[^1].Slot+2;s++){
                var span=all.AsSpan(At(s),At(s+1)-At(s));
                float peak=0;
                foreach(float v in span) peak=Math.Max(peak,Math.Abs(v));
                if(pattern.Any(b=>b.Slot>=start && s>=b.Slot && s<b.Slot+2))
                    Require(peak>.02f,"missing note at slot "+s);
                else {maxRest=Math.Max(maxRest,peak);silent+=span.Length;}
            }
            log.Add($"Run={run}, dual={dual}, start={start}, rest samples={silent}, peak={maxRest:G5}, extra frames={total-length}");
            Require(maxRest==0 && length==total,"non-silent gap or trailing sound");
            foreach(var brick in pattern.Where(b=>b.Slot>=start)){
                if(!pattern.Any(b=>b.Slot==brick.Slot-1 && b.Slot>=start))
                    Require(all[At(brick.Slot)]==0 && all[At(brick.Slot)+1] is >-.0001f and <.0001f,"abrupt attack");
                if(!pattern.Any(b=>b.Slot==brick.Slot+1))
                    Require(all[At(brick.Slot+2)-1]==0 && Math.Abs(all[At(brick.Slot+2)-2])<.0001,"abrupt release");
            }
        }
    }
    static void CheckMix(List<string> log) {
        var config=new TileConfig(Dual:true);
        float[] Render(params Brick[] notes) {
            var audio=new TileAudio(notes,config,0);
            float[] samples=new float[audio.WaveFormat.SampleRate];
            int n=audio.Read(samples,0,samples.Length);
            return samples[..n];
        }
        var lead=Render(new Brick(0,0,0));
        foreach(int key in new[]{1,4}){
            var second=Render(new Brick(0,1,key));
            Require(second.SequenceEqual(Render(new Brick(0,0,key))),"solo second lane volume");
            float gain=key==1?.20f:.34f;
            var both=Render(new(0,0,0),new(0,1,key));
            float peak=both.Max(s=>Math.Abs(s));
            Require(peak<.33f && peak>.1f,"duet peak");
            for(int i=0;i<both.Length;i++)
                Require(Math.Abs(both[i]-lead[i]-gain*second[i])<.000001f,"duet balance");
            log.Add($"Duet interval {Tiles.Pitches[key]-60} semitones, secondary gain={gain}, peak={peak:F4}");
        }
    }
    static void RunCore(List<string> log) {
        var bytes=Midi();var source=TileMidi.Parse(bytes,"测试曲");
        byte[] type0=[.. "MThd"u8,0,0,0,6,0,0,0,1,0,96,.. "MTrk"u8,0,0,0,12,0,0x90,60,64,96,0x80,60,0,0,255,47,0];
        Require(TileMidi.Parse(type0,"单轨").Hits.Single().Pitch==60,"format zero");
        Require(source.Hits.Length==10 && source.Hits[2].Ms==1500 && source.Hits[2].Beat==2 && source.Bpm==60,"tempo and drum filtering");
        for(int i=0;i<bytes.Length;i++){
            try{TileMidi.Parse(bytes[..i],"截断");throw new Exception("accepted incomplete MIDI");}
            catch(InvalidDataException){}
        }
        var playback=MidiPlayback.Parse(PlaybackMidi(),"MIDI 自动演奏测试");
        Require(playback.Midi && playback.Arranged && playback.Bpm is double mainBpm && Math.Abs(mainBpm-120)<.01,"MIDI playback metadata");
        Require(string.Join(",",playback.Melody.Select(n=>n.Key))=="0,1,2,3,4,5,6,0","MIDI melody transposition: "+string.Join(",",playback.Melody.Select(n=>n.Key)));
        Require(Math.Abs(playback.Melody[0].Ms)<2 && Math.Abs(playback.Melody[0].Length-417)<=2,"MIDI first note duration");
        Require(Math.Abs(playback.Melody[4].Ms-2000)<=2 && Math.Abs(playback.Melody[4].Length-833)<=2,"MIDI tempo change timing");
        string chordKeys=string.Join(",",playback.Chords.Select(n=>n.Key));
        Require(chordKeys=="0,3,4,0","MIDI chord progression: "+chordKeys);
        Require(playback.Chords.Zip(playback.Chords.Skip(1)).All(p=>p.First.Ms+p.First.Length<=p.Second.Ms),"MIDI chords overlap");
        using(var midiAudio=Duet.Render(playback,1,default))Require(midiAudio.Length>1000,"MIDI duet render");
        string midiJson=System.Text.Json.JsonSerializer.Serialize(playback);
        Require(midiJson.Contains("\"Midi\":true") && System.Text.Json.JsonSerializer.Deserialize<Song>(midiJson)!.Midi,"MIDI saved flag");
        string legacyJson=System.Text.Json.JsonSerializer.Serialize(new Song("旧曲谱",playback.Melody,playback.Chords));
        Require(!legacyJson.Contains("\"Midi\""),"legacy score JSON changed");
        var dangling=MidiPlayback.Parse(Midi(),"未写松键");
        Require(dangling.Melody.Length>0 && dangling.Chords.Length>0,"MIDI dangling notes");
        byte[] playbackBytes=PlaybackMidi();
        for(int i=0;i<playbackBytes.Length;i++){
            try{MidiPlayback.Parse(playbackBytes[..i],"截断");throw new Exception("accepted incomplete playback MIDI");}
            catch(InvalidDataException){}
        }
        log.Add("MIDI auto-play: key transposition, tempo map, note durations, chord Viterbi, dangling notes, render and truncation OK");
        var config=new TileConfig(Dual:true,PerBeat:2.5,Transpose:0);
        var plan=Tiles.Build(source,config);
        var excerpt=Tiles.Build(TileScore.From(Duet.Reference),new TileConfig(Dual:true,End:8));
        var audio=new TileAudio(excerpt.Bricks,excerpt.Config,0);
        NAudio.Wave.WaveFileWriter.CreateWaveFile16("tile-preview.wav",audio);
        CheckRests(log);
        CheckMix(log);
        for(int i=0;i<8;i++)Require(plan.At(5*i,0)?.Key==i,"C4-C5 "+i);
        Require(plan.At(40,0)?.Key==3 && plan.At(40,1)?.Key==4,"simulated F sharp");
        Require(Tiles.Build(source,config with {Start=1.5,End=2}).At(0,0)?.Key==2,"tempo clip");
        Require(Tiles.Build(source,config with {Simulate=false}).At(40,1)?.Key==1,"harmony");
        var moved=plan.Edit(5,0,"move",1);
        Require(moved.At(6,0)?.Key==1 && moved.At(5,0)==null,"half nudge");
        Require(moved.Edit(6,0,"space",-1).At(5,0)?.Key==1,"ripple");
        try{plan.Edit(1,0,"set",2);throw new Exception("overlap");}catch(InvalidOperationException){}
        var dense=new TileScore("密集",120,Enumerable.Range(0,30).Select(i=>new TileHit(i*55,i*.11,60,80,1)).ToArray(),true);
        var compressed=Tiles.Build(dense,new(PerBeat:1));
        Require(compressed.Skipped>0 && compressed.Moved>0,"collision stats");
        Require(TileArt.ListText(plan).Contains("Do′")&&TileArt.ListText(plan).Contains("2.5"),"clipboard");
        var stream=new TileAudio(plan.Bricks,plan.Config,0);
        int read,total=0;float peak=0;
        float[] a=new float[1030];
        while((read=stream.Read(a,2,1024))>0) {
            total+=read;
            peak=Math.Max(peak,a.Max());
            Require(a.All(x=>float.IsFinite(x)&&Math.Abs(x)<1),"audio clipping");
        }
        Require(peak>.1 && total==(int)Math.Round(stream.WaveFormat.SampleRate*plan.Seconds),"preview sync");
        log.Add($"MIDI, tempo, chords, all eight notes, half-grid, collision, text export and preview OK ({total} frames)");
        // Round-trip a known scale through the real audio decoder. Seven-key notes
        // are unchanged but the floor must keep C5 distinct from C4.
        string test=Path.Combine(Environment.CurrentDirectory,"octave.wav");
        using(var wave=new NAudio.Wave.WaveFileWriter(test,new NAudio.Wave.WaveFormat(44100,16,1))){
            foreach(int pitch in Tiles.Pitches) {
                double hz=440*Math.Pow(2,(pitch-69)/12.0);
                for(int i=0;i<22050;i++) wave.WriteSample(i>=18900?0:(float)(.6*Math.Sin(2*Math.PI*hz*i/44100)));
            }
        }
        foreach(bool arranged in new[]{true,false}){
            var octave=Music.Read(test,default,_=>{},arranged);
            var input=TileScore.From(octave);
            log.Add($"Audio register ({arranged}): "+string.Join(",",input.Hits.Select(n=>n.Pitch)));
            Require(input.Hits.First().Pitch==60 && input.Hits.Last().Pitch==72 && octave.Melody[^1].Key==0,"audio octave");
        }
        foreach(bool run in new[]{true,false})foreach(bool half in new[]{true,false})foreach(bool dual in new[]{true,false}){
            var p=Tiles.Build(TileScore.From(Duet.Reference),new(run,half,dual));
            foreach(var row in p.Bricks.GroupBy(b=>b.Lane)){
                int last=-2;
                foreach(var brick in row){
                    Require(brick.Slot-last>=2 && brick.Slot%p.Config.Step==0 && brick.Key is >=0 and <8,"physical limits");
                    last=brick.Slot;
                }
            }
            Require(p.Bricks.Length>=500 && p.Config.Dual==p.Bricks.Any(b=>b.Lane==1),"plan size or secondary lane");
            var rows=TileArt.Rows(p);
            Require(rows[0]==0 && rows[^1]==p.Length && rows.Zip(rows.Skip(1)).All(q=>q.First<q.Second),"pagination");
            log.Add($"{p.Tuning} · {p.Stats}");
        }
    }
    internal static void Run(){
        var log=new List<string>();
        var loop=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(async ()=>{
            try{
                RunCore(log);
                var temp=Directory.CreateTempSubdirectory("StarKeys-tiles-");
                var ui=new Studio(temp.FullName);
                var view=(FrameworkElement)ui.Content;
                var tiles=ui.TilePage;
                void Render(string name,int width=1160,int height=754){
                    view.Measure(new Size(width,height));view.Arrange(new Rect(0,0,width,height));view.UpdateLayout();
                    var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream=File.Create(name+".png");
                    encoder.Save(stream);
                }
                void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                void Switch(CheckBox b){
                    b.IsChecked=b.IsChecked!=true;
                    b.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                }
                async Task Ready(){
                    using var timeout=new CancellationTokenSource(8000);
                    while(!ui.Add.IsEnabled)await Task.Delay(20,timeout.Token);
                }
                ui.Measure(new Size(1160,754));ui.Arrange(new Rect(0,0,1160,754));ui.UpdateLayout();
                Click(ui.TileNav);
                Render("tile-home");
                Require(tiles.Plan!.Source.Name=="团子大家族" && tiles.Board.ActualHeight>=125,"default tiles");
                Switch(tiles.Dual);
                Render("tiles");
                Require(tiles.Board.MapHeight>0 && tiles.Board.MapSlot(tiles.Board.ActualWidth/2)>100,"overview");
                if(Environment.GetEnvironmentVariable("STARKEYS_CHECK_AUDIO")=="1"){
                    async Task Until(Func<bool> condition,string why){
                        var deadline=DateTime.UtcNow.AddSeconds(7);
                        while(!condition()){
                            Require(DateTime.UtcNow<deadline,why+" · "+tiles.Hint.Text);
                            await Task.Delay(20);
                        }
                    }
                    Require(tiles.PreviewVolume==.55,"default preview volume");
                    tiles.PreviewVolume=0;
                    try{
                        Click(tiles.Play);Click(tiles.Play);
                        Require(!tiles.StopButton.IsEnabled && tiles.Board.Playhead<0,"cancel preparation");
                        tiles.ClipEnd.Text="8";Click(tiles.ApplyClip);
                        Click(tiles.Play);
                        await Until(()=>tiles.Board.Playhead>1,"play WAV");
                        var path=tiles.PreviewPath!;
                        Require(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes("tile-preview.wav")),"player WAV differs from reference");
                        Click(tiles.Play);
                        double at=tiles.Board.Playhead;
                        await Task.Delay(150);
                        Require((string)tiles.Play.Content=="继续" && tiles.Board.Playhead==at,"pause");
                        Click(tiles.Play);
                        await Until(()=>tiles.Board.Playhead>at+.5,"resume");
                        Click(tiles.StopButton);
                        Require(tiles.Board.Playhead<0,"stop");
                        await Until(()=>!File.Exists(path),"remove stopped WAV");
                        tiles.Select(3,0);Click(tiles.FromHere);
                        await Until(()=>tiles.Board.Playhead>3,"start at selection");
                        var selected=tiles.PreviewPath!;
                        tiles.Select(tiles.Plan!.Bricks[^1].Slot,0);Click(tiles.FromHere);
                        await Until(()=>tiles.PreviewPath!=null,"start last note");
                        var last=tiles.PreviewPath!;
                        await Until(()=>!tiles.StopButton.IsEnabled && !File.Exists(selected) && !File.Exists(last),"finish last note");
                        Require(!tiles.Hint.Text.Contains("无法"),"last note: "+tiles.Hint.Text);
                        Click(tiles.ResetClip);
                        tiles.Select(0,0);tiles.Edit("set",7);
                        await Until(()=>tiles.PreviewPath!=null,"single note");
                        var single=tiles.PreviewPath!;
                        await Until(()=>tiles.PreviewPath==null && !File.Exists(single),"single note ended");
                        Require(!tiles.Hint.Text.Contains("无法"),"single note: "+tiles.Hint.Text);
                        tiles.History(false);
                        log.Add("MediaPlayer muted playback, byte-identical WAV, cancel, pause, resume, stop, seek, single note and cleanup passed.");
                    }finally{tiles.Stop();tiles.PreviewVolume=.55;}
                }
                Render("tiles-small",1044,670);
                Require(tiles.Plan.Config.Dual && tiles.Plan.Count(4)>0,"dual UI");
                tiles.SourceBox.SelectedIndex=1;
                Require(tiles.Plan!.Bricks.Length==42 && tiles.Plan.PerBeat==2.5,"小星星");
                tiles.Select(0,0);tiles.Edit("set",7,false);tiles.History(false);
                Require(tiles.Plan.At(0,0)?.Key==0,"undo");
                tiles.History(true);
                Click(ui.OnlineNav);Require(tiles.Visibility==Visibility.Collapsed,"leave tiles");
                Click(ui.TileNav);
                Require(tiles.Plan.At(0,0)?.Key==7 && ui.OnlinePage.Visibility==Visibility.Collapsed,"restore edits");
                tiles.History(false);
                Switch(tiles.Dual);tiles.Motion.SelectedIndex=1;
                var plan=tiles.Plan;
                var rows=TileArt.Rows(plan);
                string png=Path.Combine(temp.FullName,"sample.png");
                TileArt.SavePage(plan,rows,0,1,png);
                File.Copy(png,"tiles-example.png",true);
                Require(File.ReadAllBytes(png).Take(4).SequenceEqual(new byte[]{137,80,78,71}),"PNG");
                tiles.ClipStart.Text="1";tiles.ClipEnd.Text="4";Click(tiles.ApplyClip);
                Require(tiles.Plan!.Config.Start==1 && tiles.Plan.Bricks.Length<plan.Bricks.Length,"clip UI");
                Switch(tiles.Half);
                Require(tiles.Plan.Bricks.All(x=>x.Slot%2==0),"grid UI");
                Click(ui.HomeNav);
                Require(ui.Library.Items.Count==2 && ui.Library.SelectedIndex==0 && ui.PlayerPage.Visibility==Visibility.Visible,"player library isolation");
                string midi=Path.Combine(temp.FullName,"八音音阶.MID");
                File.WriteAllBytes(midi,Midi());
                string midi2=Path.Combine(temp.FullName,"八音音阶2.MID");
                File.WriteAllBytes(midi2,Midi());
                ui.ImportDrop([midi,midi2]);
                await Ready();
                Require(tiles.Visibility!=Visibility.Visible && ui.PlayerPage.Visibility==Visibility.Visible && ui.Library.Items.Count==4,"MIDI import from library creates scores");
                var firstMidi=(Song)ui.Library.Items[2];
                var secondMidi=(Song)ui.Library.Items[3];
                Require(firstMidi.Midi && secondMidi.Midi && secondMidi.Name=="八音音阶2" && firstMidi.Melody.Length>0 && firstMidi.Chords.Length>0,"MIDI auto-play score saved");
                Require(ReferenceEquals(ui.Library.SelectedItem,secondMidi) && ui.Summary.Text.Contains("MIDI 自动演奏") && ui.Delete.IsEnabled,"MIDI player selection");
                Require(File.Exists(Path.Combine(temp.FullName,firstMidi.Name+".json")) && File.Exists(Path.Combine(temp.FullName,secondMidi.Name+".json")),"MIDI score files");
                Click(ui.TileNav);
                Require(tiles.Visibility==Visibility.Visible && tiles.SourceBox.Items.Count==4 && ReferenceEquals(tiles.SourceBox.SelectedItem,secondMidi),"library scores visible in tiles");
                ui.ImportDrop([midi]);
                await Ready();
                Require(tiles.Visibility==Visibility.Visible && tiles.Plan!.Source.Midi && tiles.SourceBox.Items.Count==5 && ui.Library.Items.Count==4,"MIDI import while tiles visible");
                Require(tiles.DeleteScore.IsEnabled && tiles.DeleteScore.Content as string=="删除曲子","tile MIDI delete enabled");
                ui.ImportDrop([midi]);
                await Ready();
                Require(tiles.Visibility==Visibility.Visible && tiles.Plan!.Source.Midi && tiles.SourceBox.Items.Count==6 && tiles.SourceBox.SelectedItem is TileScore,"duplicate tile MIDI import");
                var deletedTile=tiles.SelectedScore;
                Click(tiles.DeleteScore);Click(ui.ConfirmChoice);
                var remainingTile=tiles.SourceBox.Items.Cast<object>().OfType<TileScore>().SingleOrDefault();
                Require(tiles.SourceBox.Items.Count==5 && File.Exists(midi) && remainingTile!=null &&
                    !ReferenceEquals(remainingTile,deletedTile),"delete one duplicate tile MIDI");
                tiles.SourceBox.SelectedItem=remainingTile;
                Require(tiles.Plan!.Source.Midi && tiles.DeleteScore.IsEnabled,"remaining duplicate tile MIDI selected");
                Switch(tiles.Dual);
                Render("tile-midi-min",1044,670);
                Require(tiles.Board.ActualHeight>102,"MIDI minimum size");
                Require(tiles.TrackBox.Items.Count==2 && tiles.Plan.Config.Dual,"MIDI settings");
                Click(tiles.Octave);
                Require(tiles.Plan.Config.High-tiles.Plan.Config.Low==12,"octave range");
                Render("tile-midi");
                Require(tiles.DeleteScore.Content as string=="删除曲子","tile MIDI delete label");
                Click(tiles.DeleteScore);
                Require(ui.DialogTitle.Text=="移除这份地砖曲谱？" && ui.ConfirmChoice.Content as string=="移除曲子","tile MIDI delete dialog");
                Click(ui.CancelChoice);
                Require(tiles.SourceBox.Items.Count==5 && tiles.Plan!.Source.Midi,"tile MIDI delete cancel");
                Click(tiles.DeleteScore);Click(ui.ConfirmChoice);
                Require(tiles.SourceBox.Items.Count==4 && ui.Library.Items.Count==4 && File.Exists(midi) && !tiles.DeleteScore.IsEnabled,"tile MIDI delete confirm");
                tiles.SourceBox.SelectedItem=secondMidi;
                Require(tiles.DeleteScore.IsEnabled && tiles.Plan!.Source.Name==secondMidi.Name,"saved score selected in tiles");
                Click(tiles.DeleteScore);
                Require(ui.DialogTitle.Text=="从曲库移除这份曲谱？","saved score delete dialog from tiles");
                Click(ui.ConfirmChoice);
                Require(ui.Library.Items.Count==3 && tiles.SourceBox.Items.Count==3 && !File.Exists(Path.Combine(temp.FullName,secondMidi.Name+".json")) && File.Exists(midi),"saved score removed from library and tiles");
                Require(ReferenceEquals(tiles.SourceBox.SelectedItem,ui.Library.Items[0]) && !tiles.DeleteScore.IsEnabled,"builtin selected after delete");
                tiles.SourceBox.SelectedItem=ui.Library.Items[1];
                Require(!tiles.DeleteScore.IsEnabled,"builtin score protected in tiles");
                tiles.SourceBox.SelectedItem=firstMidi;
                Require(tiles.DeleteScore.IsEnabled,"remaining saved score deletable");
                Click(tiles.DeleteScore);Click(ui.ConfirmChoice);
                Require(ui.Library.Items.Count==2 && tiles.SourceBox.Items.Count==2 && ReferenceEquals(ui.Library.SelectedItem,ui.Library.Items[0]) && !tiles.DeleteScore.IsEnabled,"delete non-selected saved score from tiles");
                ui.ImportDrop([Path.GetFullPath("octave.wav")]);
                await Ready();
                Require(tiles.Visibility==Visibility.Visible && ui.Library.Items.Count==3 &&
                    tiles.Plan.Source.Name=="octave" && tiles.Plan.Bricks.Last().Key==7,"audio import directly to tiles");
                Require(Studio.MusicFiles([midi,Path.ChangeExtension(midi,".midi")]).Length==2,"MIDI filters");
                Click(ui.HomeNav);
                log.Add("Two builtins, PNG export, clip, navigation, undo/redo, MIDI auto-play import, tile score deletion and drag-drop passed.");
                log.Add("PASS");
            } catch(Exception e) {log.Add(e.ToString());Environment.ExitCode=1;}
            finally { File.WriteAllLines("tile-checks.log",log);loop.Continue=false; }
        });
        Dispatcher.PushFrame(loop);
    }
}
