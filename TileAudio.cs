using NAudio.Wave;
using static System.Math;

// Render in bounded blocks. The player only opens a finished 16-bit PCM WAV.
sealed class TileAudio : ISampleProvider {
    // Both movement speeds have a whole number of samples per half-cell at 48 kHz.
    const int Rate=48000;
    static readonly float[][] walking=Bank(new TileConfig());
    static readonly float[][] running=Bank(new TileConfig(Run:true));
    readonly float[][] sounds;
    readonly (int sample,int key,float gain)[] events;
    int cursor, first;
    public WaveFormat WaveFormat {get;}=WaveFormat.CreateIeeeFloatWaveFormat(Rate,1);

    public TileAudio(IEnumerable<Brick> bricks,TileConfig config,int start) {
        sounds=config.Run ? running : walking;
        int half=sounds[0].Length/2;
        var notes=bricks.Where(b=>b.Slot>=start).ToArray();
        var firstLane=notes.Where(b=>b.Lane==0).ToDictionary(b=>b.Slot,b=>b.Key);
        float Gain(Brick b){
            if(b.Lane==0)return 1;
            // A secondary tile can overlap either half of a lead tile. Leave a
            // solo tile alone. Closely spaced notes need less accompaniment.
            float gain=1;
            for(int slot=b.Slot-1;slot<=b.Slot+1;slot++){
                if(!firstLane.TryGetValue(slot,out int lead))continue;
                int interval=Abs(Tiles.Pitches[lead]-Tiles.Pitches[b.Key]);
                gain=Min(gain,interval<=2?.20f:.34f);
            }
            return gain;
        }
        events=notes.Select(b=>((b.Slot-start)*half,b.Key,Gain(b))).ToArray();
    }
    static float[][] Bank(TileConfig config) {
        int half=(int)Round(Rate/(2*config.Speed));
        return Tiles.Pitches.Select(p=>Tone(p,2*half)).ToArray();
    }
    static float[] Tone(int pitch,int length) {
        var a=new float[length];
        double freq=440*Pow(2,(pitch-69)/12.0);
        int attack=Rate*10/1000, release=Min(Rate*58/1000,length/3);
        // Fade each voice independently before its own right edge. A staggered
        // second lane may still be sounding when this one enters a rest.
        static double Fade(double x)=>.5-.5*Cos(PI*x);
        for(int i=0;i<a.Length;i++){
            double t=i/(double)Rate,p=t*freq*2*PI;
            int remaining=length-1-i;
            double env=Exp(-5.8*t);
            if(i<attack)env*=Fade(i/(double)attack);
            if(remaining<release)env*=Fade(remaining/(double)release);
            a[i]=(float)(env*(.24*Sin(p)+.026*Sin(2*p)*Exp(-9*t)+.005*Sin(3*p)*Exp(-18*t)));
        }
        return a;
    }
    public int Read(float[] buffer,int offset,int count) {
        if(events.Length==0)return 0;
        int n=Min(count,events[^1].sample+sounds[0].Length-cursor);
        if(n<=0)return 0;
        Array.Clear(buffer,offset,n);
        while(first<events.Length && events[first].sample+sounds[0].Length<=cursor)first++;
        for(int i=first;i<events.Length && events[i].sample<cursor+n;i++){
            var (sample,key,gain)=events[i];
            var a=sounds[key];
            int delta=cursor-sample, stop=Min(n,a.Length-delta);
            for(int j=Max(0,-delta);j<stop;j++)buffer[offset+j]+=gain*a[delta+j];
        }
        cursor+=n;
        return n;
    }

    internal void WriteWave(string path,CancellationToken token) {
        var pcm=new NAudio.Wave.SampleProviders.SampleToWaveProvider16(this);
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
        using var writer=new WaveFileWriter(file,pcm.WaveFormat);
        var buffer=new byte[65536];
        while(true) {
            token.ThrowIfCancellationRequested();
            int n=pcm.Read(buffer,0,buffer.Length);
            if(n==0)break;
            writer.Write(buffer,0,n);
        }
    }
}
