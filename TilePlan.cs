using static System.Math;
using System.Globalization;

readonly record struct TileHit(int Ms, double Beat, int Pitch, int Strength, int Track, int? Partner = null);

sealed record TileScore(string Name, double Bpm, TileHit[] Hits, bool Midi) {
    public override string ToString() => Midi ? "MIDI  ·  " + Name : Name;

    public static TileScore From(Song song) {
        double bpm = song.Bpm ?? 0;
        if (!double.IsFinite(bpm) || bpm < 20 || bpm > 500) {
            var gaps = song.Melody.Zip(song.Melody.Skip(1), (a,b) => b.Ms-a.Ms)
                .Where(x => x is >= 110 and <= 1500).Order().ToArray();
            bpm = gaps.Length == 0 ? 120 : 60000.0 / gaps[gaps.Length/2];
            while (bpm > 180) bpm /= 2;
            while (bpm < 65) bpm *= 2;
        }
        int chord = 0;
        var upper = (song.HighDo ?? []).ToHashSet();
        var result = new List<TileHit>();
        for (int i = 0; i < song.Melody.Length; i++) {
            var note = song.Melody[i];
            if (note.Key is < 0 or > 6 || note.Ms < 0) continue;
            int key = note.Key;
            if (key == 0 && (upper.Contains(i) || (song.HighDo == null && result.LastOrDefault().Pitch >= 69))) key = 7;
            while (chord+1 < song.Chords.Length && song.Chords[chord+1].Ms <= note.Ms+50) chord++;
            int? partner = null;
            if (chord < song.Chords.Length) {
                var h = song.Chords[chord];
                if (h.Key is >= 0 and <= 6 && note.Ms+50 >= h.Ms && note.Ms <= h.Ms+(long)h.Length+50) {
                    int root = h.Key == 6 ? 4 : h.Key;
                    partner = Tiles.Pitches[root == key%7 ? (root+2)%7 : root];
                }
            }
            result.Add(new(note.Ms, note.Ms*bpm/60000, Tiles.Pitches[key], 100, 0, partner));
        }
        return new(song.Name,bpm,result.ToArray(),false);
    }
}

record TileConfig(bool Run = false, bool Half = true, bool Dual = false, double PerBeat = 0,
    int? Transpose = null, int Track = 0, double Start = 0, double End = 0, bool Simulate = true,
    int Low = 0, int High = 127, int Pick = 0) {
    public double Speed => 20 / (Run ? 2.70 : 3.85);
    public int Step => Half ? 1 : 2;
    public string Mode => Run ? "跑步" : "走路";
}

// Use half-cells as the only position unit. Every brick occupies [Slot, Slot+2).
readonly record struct Brick(int Slot, int Lane, int Key);
sealed record TilePlan(TileScore Source, TileConfig Config, double PerBeat, int Transpose,
    Brick[] Bricks, int Moved, int Skipped, int Approx) {
    public int Length => Bricks.Length == 0 ? 0 : Bricks[^1].Slot + 2;
    public double Bpm => 60 * Config.Speed / PerBeat;
    public double Seconds => Length / (2*Config.Speed);
    public string Stats => $"{Tiles.Pos(Length)} 格   ·   {Bricks.Length} 块   ·   {Seconds:0.#} 秒";
    public string Tuning => $"{Config.Mode}   ·   {PerBeat:0.#} 格/拍   ·   {Bpm:0.#} BPM   ·   移调 {Transpose:+0;-0;0}";
    public int Count(int key) => Bricks.Count(b => b.Key == key);
    public Brick? At(int slot, int lane) {
        foreach (var b in Bricks) {
            if (b.Slot > slot) break;
            if (b.Slot == slot && b.Lane == lane) return b;
        }
        return null;
    }

    public TilePlan Edit(int slot, int lane, string action, int value = 0) {
        var list = Bricks.ToList();
        int index = list.FindIndex(b=>b.Slot==slot && b.Lane==lane);
        switch (action) {
            case "set":
                if (value is < 0 or > 7 || lane < 0 || lane > (Config.Dual?1:0)) throw new InvalidOperationException("音砖超出范围。");
                if (index >= 0) list.RemoveAt(index);
                list.Add(new(slot,lane,value));
                break;
            case "remove":
                if (index < 0) return this;
                list.RemoveAt(index);
                break;
            case "move":
                if (index < 0) throw new InvalidOperationException("请先选中要移动的音砖。");
                list[index] = list[index] with { Slot=slot+value };
                break;
            case "space":
                if (!list.Any(b=>b.Slot>=slot)) return this;
                for (int i=0; i<list.Count; i++)
                    if (list[i].Slot>=slot) list[i]=list[i] with {Slot=list[i].Slot+value};
                break;
            default: throw new ArgumentException(nameof(action));
        }
        list.Sort((a,b)=>a.Slot!=b.Slot ? a.Slot.CompareTo(b.Slot) : a.Lane.CompareTo(b.Lane));
        int[] last = [-2,-2];
        foreach (var b in list) {
            if (b.Slot<0 || b.Slot>Tiles.Limit || b.Slot%Config.Step!=0)
                throw new InvalidOperationException("已到达铺设边界。");
            if (b.Slot-last[b.Lane]<2)
                throw new InvalidOperationException("这里会重叠。每块地砖占 1 格，请先插入空位。");
            last[b.Lane]=b.Slot;
        }
        return this with {Bricks=list.ToArray()};
    }
}

static class Tiles {
    // Game palette, walking/running timings and grid options from PetitPlanet-Midi (MIT).
    public static readonly int[] Pitches = [60,62,64,65,67,69,71,72];
    public static readonly string[] Names = ["Do","Re","Mi","Fa","Sol","La","Ti","Do′"];
    public static readonly string[] Labels = ["1","2","3","4","5","6","7","高1"];
    public static readonly string[] Colors = ["#D589B8","#9586C9","#78B2DF","#74B88A","#C7CE6B","#DFD7A6","#F5CE62","#E58B8B"];
    public const int Limit = 60000;
    public static double[] Beats(bool half) => half ? [1,1.5,2,2.5,3,3.5,4,5,6,8] : [1,2,3,4,6,8];
    public static string Pos(int slot) => (slot*.5).ToString("0.#",CultureInfo.InvariantCulture);
    public static double Recommend(double bpm,TileConfig c) => Beats(c.Half)
        .MinBy(n => Abs(Log(60*c.Speed/n / Max(20,bpm))));

    static int Fold(int p) => p is >=60 and <=72 ? p : p>72 ? 72-(72-p+120)%12 : 60+((p%12)+12)%12;
    static int Key(int pitch) {
        int p=Fold(pitch), i=Array.BinarySearch(Pitches,p);
        return i>=0 ? i : ~i-1;
    }

    static int BestShift(List<TileHit> hits) {
        var bins=hits.GroupBy(n=>n.Pitch).Select(g=>(pitch:g.Key, count:g.Count())).ToArray();
        // Favour keeping white keys and the octave intact, then small shifts.
        return Enumerable.Range(-6,13).MinBy(shift=>bins.Sum(b=>{
            int p=b.pitch+shift;
            int penalty=Pitches.Contains(Fold(p)) ? 0 : 20;
            return (penalty + (p<60 || p>72 ? 1 : 0))*b.count;
        }) + Abs(shift)*.25);
    }

    static List<TileHit> Select(TileHit[] notes,TileConfig opt) {
        var result=new List<TileHit>();
        for (int i=0,j; i<notes.Length; i=j) {
            j=i+1;
            while(j<notes.Length && notes[j].Ms-notes[i].Ms<=28) j++;
            var lead=notes[i];
            int? prev=result.Count>0 ? result[^1].Pitch : null;
            double Weight(TileHit n) => opt.Pick switch {
                1=>n.Pitch, 2=>n.Strength, 3=>-n.Pitch,
                _=>n.Pitch*.8+n.Strength*.25-(prev is int p ? Min(16,Abs(n.Pitch-p))*.95 : 0)
            };
            for(int k=i+1;k<j;k++) if(Weight(notes[k])>Weight(lead)) lead=notes[k];
            int? harmony=lead.Partner;
            for(int k=i;k<j;k++) if(notes[k].Pitch!=lead.Pitch && (harmony==null || notes[k].Pitch>harmony)) harmony=notes[k].Pitch;
            result.Add(lead with {Partner=harmony});
        }
        return result;
    }

    public static TilePlan Build(TileScore source, TileConfig opt) {
        if (opt.Start<0 || (opt.End>0 && opt.Start>=opt.End) || opt.Low>opt.High)
            throw new InvalidOperationException("请检查起止时间和音域上下限。");
        var notes=source.Hits.Where(x=>(opt.Track==0 || x.Track==opt.Track)
            && x.Ms>=opt.Start*1000 && (opt.End==0 || x.Ms<opt.End*1000)
            && x.Pitch>=opt.Low && x.Pitch<=opt.High).ToArray();
        if(notes.Length==0) throw new InvalidOperationException("这一段没有音符，请换个音轨或调整时间和音域。");
        var melody=Select(notes,opt);
        int shift=opt.Transpose ?? (source.Midi ? BestShift(melody) : 0);
        double beat=opt.PerBeat>0 ? opt.PerBeat : Recommend(source.Bpm,opt);
        if(!Beats(opt.Half).Contains(beat)) throw new InvalidOperationException("请选择对应精度的每拍格数。");
        int moved=0, skipped=0, approx=0, last=-2;
        var bricks=new List<Brick>();
        foreach (var hit in melody) {
            double raw=(hit.Beat-melody[0].Beat)*beat*2;
            if (raw>Limit-2 || !double.IsFinite(raw)) throw new InvalidOperationException("路线过长，请缩短时间范围或减少每拍格数。");
            int slot=(int)Round(raw/opt.Step,MidpointRounding.AwayFromZero)*opt.Step;
            // Never compress a rest to recover accumulated drift. Move by at most one cell.
            if (slot<last+2) {
                if(last+2-slot>2){skipped++;continue;}
                moved++;slot=last+2;
            }
            last=slot;
            int pitch=hit.Pitch+shift, key=Key(pitch);
            bool black=Fold(pitch)!=Pitches[key];
            if (black) approx++;
            bricks.Add(new(slot,0,key));
            if (!opt.Dual) continue;
            int? other=black && opt.Simulate ? key+1 : hit.Partner is int h ? Key(h+shift) : null;
            if (other is int second && second!=key) bricks.Add(new(slot,1,second));
        }
        return new(source,opt,beat,shift,bricks.ToArray(),moved,skipped,approx);
    }
}
