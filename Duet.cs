using NAudio.Wave;
using System.Text.Json;
using static System.Math;

static class Duet {
 const int Rate=24000;
 static readonly int[][] Chords=[[0,4,7],[2,5,9],[4,7,11],[5,9,12],[-5,-1,2],[-3,0,4],[-5,-1,2,5]];
 static readonly int[] Scale=[0,2,4,5,7,9,11];
 static Stream Resource(string name)=>typeof(Duet).Assembly.GetManifestResourceStream(name)!;
 internal static readonly Song Reference=Load();
 static Song Load(){
   using var data=Resource("duet.json");
   return JsonSerializer.Deserialize<Song>(data)! with{Name="团子大家族",Bpm=100,Arranged=true};
 }
 internal static bool IsReferenceFile(string path){
   long size=new FileInfo(path).Length;
   if(size!=3823053 && size!=107232436)return false;
   using var input=File.OpenRead(path);
   return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)) is
    "711DCFCDCE37A2140791F8243A10FC71974286694D34EAD6C9B92CC6DECB44D0" or
    "D3413A31B366CD59BAC195A844DF751535B728B1E0E0D2D7EA18A1C502157ABC";
 }
 internal static bool Exact(Song s,double speed)=>speed==1 && s.Melody.SequenceEqual(Reference.Melody) && s.Chords.SequenceEqual(Reference.Chords);
 internal static MemoryStream Render(Song song,double speed,CancellationToken ct){
   bool exact=Exact(song,speed);
   double End(Note n)=>(n.Ms+(double)n.Length)/speed;
   double ms=exact?273000:Max(End(song.Melody[^1]),End(song.Chords[^1]))+950;
   if(ms<=0||ms>1810000)throw new Exception("曲谱时长异常");
   var w=new float[(int)Ceiling(ms*Rate/1000)];
   void Tone(double start,double length,int midi,bool lead){
     ct.ThrowIfCancellationRequested();
     int first=(int)Round(Rate*start/1000),len=(int)Round(Rate*length/1000);
     double f=440*Pow(2,(midi-69)/12.0);
     for(int i=0;i<len&&first+i<w.Length;i++){
       if((i&32767)==0)ct.ThrowIfCancellationRequested();
       double t=(double)i/Rate,remain=(double)(len-i)/Rate;
       double phase=2*PI*t*f+(lead?.12*Sin(2*PI*5*t)*Min(1,t*4):0);
       double env=Min(1,Min(t/(lead?.016:.005),remain/(lead?.035:.08)));
       double sample=lead?.34*(.77+.23*Exp(-5*t))*(Sin(phase)+.13*Sin(2*phase)+.05*Sin(3*phase)):
         .115*Exp(-2.9*t)*(Sin(phase)+.45*Sin(2*phase)*Exp(-2*t)+.17*Sin(3*phase));
       w[first+i]=(float)(w[first+i]+env*sample);
     }
   }
   foreach(var n in song.Melody)Tone(n.Ms/speed,n.Length/speed,72+Scale[n.Key],true);
   foreach(var n in song.Chords){
     int j=0;foreach(int tone in Chords[n.Key])Tone(n.Ms/speed+j++*15,n.Length/speed+135,60+tone,false);
   }
   for(int i=3900;i<w.Length;i++){
     if((i&65535)==0)ct.ThrowIfCancellationRequested();
     w[i]=(float)Tanh(w[i]+.075*w[i-3900]+.045*w[i-2150]);
   }
   var output=new MemoryStream(w.Length*2+128);
   using(var writer=new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(output),new WaveFormat(Rate,16,1)))
     writer.WriteSamples(w,0,w.Length);
   output.Position=0;return output;
 }
 internal static void Export(Song song,double speed,string destination,CancellationToken ct){
   string temp=Path.Combine(Path.GetDirectoryName(destination)!,Guid.NewGuid()+".mp3");
   try{
     if(Exact(song,speed)){
       using var mp3=Resource("duet.mp3");using var target=File.Create(temp);mp3.CopyTo(target);
     }else{
       using var buffer=Render(song,speed,ct);
       using var reader=new WaveFileReader(buffer);
       using var resampler=new MediaFoundationResampler(reader,new WaveFormat(44100,16,2));
       MediaFoundationEncoder.EncodeToMp3(resampler,temp,160000);
     }
     ct.ThrowIfCancellationRequested();
     File.Move(temp,destination,true);
   }finally{if(File.Exists(temp))File.Delete(temp);}
 }
}
