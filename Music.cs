global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.IO;
global using System.Threading;
global using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Dsp;
using static System.Math;

record Note(int Ms,int Length,int Key);
record Song(string Name, Note[] Melody,Note[] Chords){
 // Additional octave information for the eight floor tiles. The seven game keys stay unchanged.
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
 public int[]? HighDo { get; init; }
 public double? Bpm { get; init; }
 public bool Arranged { get; init; }
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
 public bool Midi { get; init; }
 public override string ToString()=>Name;
 public Note[] Track(int mode)=>mode==1?Chords:Melody;
}
static partial class Music {
 public const string Keys="ASDFJKL";
 public static readonly string[][] Labels=[["1","2","3","4","5","6","7"],["C","Dm","Em","F","G","Am","G7"]];
 static readonly int[] Scale=[0,2,4,5,7,9,11];
 static readonly int[][] Triads=[[0,4,7],[2,5,9],[4,7,11],[5,9,12],[7,11,14],[9,12,16],[7,11,14,17]];
 const int Rate=11025,N=4096,Hop=441;
 record Frame(double Energy,int Pitch,double[] Chroma,double[] Lead,double[] Bass);
 static Frame Spectrum(float[] samples,int start,Complex[] a){
   double e=0;
   for(int i=0;i<N;i++){
     double s=i<1536 && start+i<samples.Length?samples[start+i]:0;
     e+=s*s;
     a[i]=new Complex{X=(float)(s*(.5-.5*Cos(2*PI*i/1536)))};
   }
   FastFourierTransform.FFT(true,12,a);
   double Power(int i)=>a[i].X*a[i].X+a[i].Y*a[i].Y;
   var bins=new double[12];var lead=new double[12];var bass=new double[12]; double best=0;int pitch=-1;
   for(int k=20;k<750;k++){
     double p=Power(k),l=Power(k-1),r=Power(k+1);
     if(p<=l || p<r || p<1e-10)continue;
     double hz=(k+.5*(l-r)/(l+r-2*p))*Rate/N;
     int m=(int)Round(69+12*Log2(hz/440));
     bins[m%12]+=Sqrt(p);
     double score=Sqrt(p)+.4*Sqrt(Power(k*2))+.2*Sqrt(Power(k*3));
     if(m<56)bass[m%12]+=Sqrt(p);
     if(m>=45 && m<=84)lead[m%12]=Max(lead[m%12],score*(m<56?.52:m>77?.72:1));
     if(hz>=125 && hz<1500 && score>best){best=score;pitch=m;}
   }
   return new(Sqrt(e/1536),pitch,bins,lead,bass);
 }
 public static Song Read(string path,CancellationToken ct,Action<int> progress,bool arrange=true){
   using var input=new MediaFoundationReader(path);
   return Read(input,Path.GetFileNameWithoutExtension(path),ct,progress,arrange);
 }
 internal static Song Read(MediaFoundationReader input,string name,CancellationToken ct,Action<int> progress,bool arrange=true,double minimumSeconds=0){
   if(input.TotalTime.TotalMinutes>15)throw new InvalidDataException("请导入 15 分钟以内的音频");
   using var res=new MediaFoundationResampler(input,new WaveFormat(Rate,16,1));
   var bytes=new byte[Rate*2]; var data=new List<float>();
   int n;
   while((n=res.Read(bytes,0,bytes.Length))>0){
     ct.ThrowIfCancellationRequested();
     if(data.Count+n/2>Rate*900)throw new InvalidDataException("请导入 15 分钟以内的音频");
     for(int i=0;i+1<n;i+=2)data.Add(BitConverter.ToInt16(bytes,i)/32768f);
   }
   // A truncated MP3 can still advertise the full track duration in its header.
   if(data.Count/(double)Rate<minimumSeconds)
     throw new InvalidDataException("音频不完整，请换个版本或导入本地文件。");
   var raw=data.ToArray();var a=new Complex[N];var frames=new List<Frame>();
   for(int i=0;i<raw.Length;i+=Hop){
     ct.ThrowIfCancellationRequested();
     frames.Add(Spectrum(raw,i,a));
     if(frames.Count%25==1)progress((int)((arrange?85L:100L)*i/raw.Length));
   }
   if(frames.Count<3)throw new Exception("音频太短");
   double gate=Max(.0003,frames.Max(f=>f.Energy)*.032);
   if(arrange)return Arrange(name,frames,gate,ct,progress);
   int[] pitches=frames.Select(f=>f.Energy<gate?-1:f.Pitch).ToArray();
   // Remove isolated pitch changes but retain attacks after a short decay.
   var clean=(int[])pitches.Clone();
   for(int i=1;i<pitches.Length-1;i++)if(pitches[i-1]==pitches[i+1])clean[i]=pitches[i-1];
   var lead=new List<Note>();var chords=new List<Note>();
   for(int i=0,j;i<clean.Length;i=j){
     j=i+1;
     while(j<clean.Length && clean[j]==clean[i]){
       if(j-i>=4 && frames[j].Energy>Max(gate,frames[j-1].Energy*1.55))break;
       j++;
     }
     if(clean[i]<0 || j-i<2)continue;
     int pc=clean[i]%12;
     int key=Enumerable.Range(0,7).MinBy(k=>Abs(Scale[k]-pc));
     lead.Add(new(i*40,(j-i)*40,key));
   }
   for(int i=0;i<frames.Count;i+=10){
     double[] c=new double[12];
     foreach(var f in frames.Skip(i).Take(10).Where(f=>f.Energy>=gate))
       for(int b=0;b<12;b++)c[b]+=f.Chroma[b];
     if(c.Sum()<.00001)continue;
     double Score(int k){
       var t=Triads[k];return (t.Sum(x=>c[x%12])+.13*c[t[0]])/Sqrt(t.Length);
     }
     int key=Enumerable.Range(0,7).MaxBy(Score);
     var prev=chords.LastOrDefault();
     int len=Min(10,frames.Count-i)*40;
     if(prev!=null && prev.Key==key && prev.Ms+prev.Length==i*40 && prev.Length<1200)
       chords[^1]=prev with{Length=prev.Length+len};
     else chords.Add(new(i*40,len,key));
   }
   if(lead.Count==0 || chords.Count==0)throw new Exception("未检测到稳定音高，请尝试更清晰的旋律");
   return WithOctave(new(name,lead.ToArray(),chords.ToArray()),frames,0);
 }
 static Song WithOctave(Song song,List<Frame> frames,int root){
   var register=new int?[song.Melody.Length];
   for(int i=0;i<register.Length;i++){
     var n=song.Melody[i];
     int[] evidence=frames.Skip(n.Ms/40).Take(Math.Max(2,n.Length/40)).Select(f=>f.Pitch)
       .Where(p=>p>=0 && Nearest(p,root)==n.Key)
       .Select(p=>(int)Round((p-root-Scale[n.Key])/12.0)).Order().ToArray();
     if(evidence.Length>0)register[i]=evidence[evidence.Length/2];
   }
   var votes=register.Select((oct,i)=>(oct,key:song.Melody[i].Key)).Where(x=>x.oct!=null).ToArray();
   if(votes.Length==0)return song;
   // Count an upper tonic in both possible octave windows.
   int low=Enumerable.Range(0,9).Reverse().MaxBy(k=>votes.Count(x=>x.oct==k || x.oct==k+1&&x.key==0));
   int[] high=Enumerable.Range(0,register.Length).Where(i=>song.Melody[i].Key==0 && register[i]>low).ToArray();
   return song with {HighDo=high};
 }
 public static MemoryStream Render(Note[] notes,int mode,double speed,bool legato=true){
   var output=new MemoryStream();
   using(var w=new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(output),new WaveFormat(Rate,16,1))){
     int cursor=0;
     for(int index=0;index<notes.Length;index++){
       var note=notes[index];
       int start=(int)(note.Ms*Rate/1000.0/speed);
       while(cursor<start){w.WriteSample(0);cursor++;}
       int len=mode==0?(int)(Rhythm.Hold(notes,index,mode,speed,legato)*Rate/1000.0):(int)(note.Length*Rate/1000.0/speed);
       int[] tones=mode==1?Triads[note.Key]:[Scale[note.Key]];
       var hz=tones.Select(t=>2*PI*261.6256*Pow(2,t/12.0)/Rate).ToArray();
       for(int i=0;i<len;i++){
         double v=0;foreach(double h in hz)v+=Sin(h*i)+.15*Sin(2*h*i);
         w.WriteSample((float)(.55*v/hz.Length*Min(1,Min(i,len-i)/(mode==0?48.0:90.0))*Exp(-2.4*i/Rate)));
         cursor++;
       }
     }
   }
   output.Position=0;return output;
 }
}


