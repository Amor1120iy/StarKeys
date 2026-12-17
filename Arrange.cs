using static System.Math;
static partial class Music {
 record Pulse(double Bpm,double Phase){
   public double Beat=>60000/Bpm;
   public int Snap(int ms){
     double step=Beat/4;
     double offset=Phase+Round((ms-Phase)/step)*step-ms;
     return Max(0,ms+(int)Round(Clamp(offset*.8,-42,42)));
   }
 }
 // Estimate attacks from positive changes across pitch classes, not just volume.
 static Pulse? FindPulse(double[] flux,CancellationToken ct){
   if(flux.Length<200)return null;
   double mean=flux.Average();
   if(mean<=0)return null;
   var onset=flux.Select(x=>Min(5,x/mean)).ToArray();
   double total=onset.Sum();
   double best=0,bpm=0,phase=0;
   for(int q=650;q<=1800;q++){
     if(q%20==0)ct.ThrowIfCancellationRequested();
     double f=q/10.0,w=2*PI*f/1500,cs=Cos(w),sn=Sin(w),x=1,y=0,r=0,j=0,r2=0,j2=0;
     foreach(double v in onset){
       r+=v*x;j+=v*y;r2+=v*(x*x-y*y);j2+=v*2*x*y;
       (x,y)=(x*cs-y*sn,x*sn+y*cs);
     }
     double strength=(Sqrt(r*r+j*j)+.48*Sqrt(r2*r2+j2*j2))/total;
     if(strength>best){best=strength;bpm=f;phase=Atan2(j,r)/w*40+40;}
   }
   if(best<Max(.115,2.7/Sqrt(total)))return null;
   return new(bpm,phase);
 }
 static int Tonality(List<Frame> frames,double gate){
   var mass=new double[12];var pitches=new double[128];
   foreach(var f in frames)if(f.Energy>=gate && f.Pitch>=0){
     double weight=f.Pitch<55?.28:f.Pitch>78?.45:1;
     mass[f.Pitch%12]+=weight;pitches[f.Pitch]+=weight;
   }
   // Prefer rotations that keep a contiguous octave of the lead playable.
   double Score(int root){
     double coverage=Scale.Sum(pc=>mass[(root+pc)%12]);
     double register=Enumerable.Range(3,5).Max(o=>{
       int low=o*12+root;
       return Scale.Sum(pc=>pitches[low+pc])+.35*pitches[low];
     });
     return coverage+register;
   }
   int best=Enumerable.Range(0,12).MaxBy(Score);
   return Score(0)>=Score(best)*.97?0:best;
 }
 static int Nearest(int pitch,int root)=>Enumerable.Range(0,7).MinBy(k=>{
   int diff=Abs((pitch-root+12)%12-Scale[k]);return Min(diff,12-diff);
 });
 static Song Arrange(string name,List<Frame> frames,double gate,CancellationToken ct,Action<int> progress){
   int count=frames.Count;
   var flux=new double[count];
   for(int i=1;i<count;i++)for(int p=0;p<12;p++)
     flux[i]+=Max(0,frames[i].Chroma[p]-frames[i-1].Chroma[p]);
   var pulse=FindPulse(flux,ct);
   progress(90);
   int root=Tonality(frames,gate);
   double beat=pulse?.Beat??500;
   var back=new byte[count,8];var cost=new double[8];var next=new double[8];
   // Follow a continuous melodic line. A brief competing peak must outweigh
   // the cost of switching away from the current pitch and back again.
   for(int i=0;i<count;i++){
     if(i%200==0)ct.ThrowIfCancellationRequested();
     var f=frames[i];double peak=f.Lead.Max();
     bool silent=f.Energy<gate || peak<=0;
     var strength=new double[8];
     if(!silent)for(int pc=0;pc<12;pc++){
       int key=Nearest(pc,root);
       double weight=(Scale[key]+root)%12==pc?1:.78;
       strength[key]=Max(strength[key],weight*f.Lead[pc]/peak);
     }
     else strength[7]=1;
     for(int k=0;k<8;k++){
       double best=double.PositiveInfinity;
       for(int prev=0;prev<8;prev++){
         double score=cost[prev]+(k==prev?0:k==7||prev==7?.7:1.48+.055*Abs(k-prev));
         if(score<best){best=score;back[i,k]=(byte)prev;}
       }
       next[k]=best+1-strength[k]+(!silent&&k==7?.65:0);
     }
     (cost,next)=(next,cost);
   }
   var path=new int[count];
   int state=Array.IndexOf(cost,cost.Min());
   for(int i=count-1;i>=0;i--){path[i]=state;state=back[i,state];}
   progress(94);
   int Snap(int t)=>pulse?.Snap(t)??t;
   var lead=new List<Note>();var harmony=new List<Note>();
   for(int i=0,j;i<count;i=j){
     j=i+1;
     while(j<count && path[j]==path[i]){
       if(path[i]!=7 && (j-i)*40>=Max(145,beat*.32) && j+2<count && path[j+2]==path[i]
          && path[j+1]==path[i]){
         double dip=frames[j].Energy;
         if(dip<=frames[j-1].Energy && dip<frames[j+1].Energy && frames[j-2].Energy>dip*1.75 &&
            frames[j+2].Energy>Max(gate,dip)*1.75)break;
         if(flux[j]<flux[j-1] || flux[j]<flux[j+1]){j++;continue;}
         double trough=Min(frames[j-2].Energy,frames[j-1].Energy);
         if(frames[j+1].Energy>1.6*Max(gate,trough) && frames[j-3].Energy>trough*1.23)break;
       }
       j++;
     }
     if(path[i]==7 || j-i<2)continue;
     int start=Snap(i*40+40),end=Min(count*40,Snap(j*40+40));
     var prev=lead.LastOrDefault();
     if(prev!=null && start-prev.Ms<100)continue;
     if(prev!=null && start-prev.Ms-prev.Length<85){
       int gap=prev.Key==path[i]?32:12;
       lead[^1]=prev with{Length=start-prev.Ms-gap};
     }
     lead.Add(new(start,Max(60,end-start-14),path[i]));
   }
   // Two-beat chords for regular music. Use shorter windows for short exercises.
   double span=count<200?400:pulse==null?800:beat*2;
   double offset=pulse==null||count<200?0:pulse.Phase;
   while(offset>0)offset-=span;
   while(offset+span<160)offset+=span;
   for(double t=offset;t<count*40;t+=span){
     ct.ThrowIfCancellationRequested();
     int first=Max(0,(int)Round(t/40)),last=Min(count,(int)Round((t+span)/40));
     while(first<last && frames[first].Energy<gate)first++;
     while(last>first && frames[last-1].Energy<gate)last--;
     if(last-first<3)continue;
     var c=new double[12];var bass=new double[12];
     for(int i=first;i<last;i++)for(int p=0;p<12;p++){
       c[p]+=frames[i].Chroma[(p+root)%12];
       bass[p]+=frames[i].Bass[(p+root)%12];
     }
     if(c.Sum()<.00001)continue;
     double Score(int k){
       var triad=Triads[k];
       return (triad.Sum(p=>c[p%12])+.12*c[triad[0]]+.25*bass[triad[0]])/Sqrt(triad.Length);
     }
     int key=Enumerable.Range(0,7).MaxBy(Score);
     int start=Max(0,(int)Round(Max(t,first*40-20))),end=Min(last*40,(int)Round(t+span));
     var prev=harmony.LastOrDefault();
     if(prev!=null && key==prev.Key && start-prev.Ms-prev.Length<85 && end-prev.Ms<=Max(1200,span*2+1))
       harmony[^1]=prev with{Length=end-prev.Ms-24};
     else harmony.Add(new(start,end-start-24,key));
   }
   if(lead.Count==0 || harmony.Count==0)throw new Exception("未检测到稳定音高，请尝试更清晰的旋律");
   progress(100);
   return WithOctave(new(name,lead.ToArray(),harmony.ToArray()){Bpm=pulse?.Bpm,Arranged=true},frames,root);
 }
}



