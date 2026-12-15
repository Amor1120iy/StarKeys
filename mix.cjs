const fs=require('fs'),song=require('./茶太 · 团子大家族（全曲 100拍）.json')
const rate=24000,w=new Float32Array(rate*273),tau=2*Math.PI
function tone(start,duration,midi,lead){
 let t0=Math.round(rate*start/1000),len=Math.round(rate*duration/1000),f=440*2**((midi-69)/12)
 for(let i=0;i<len;i++){
   let t=i/rate,remain=(len-i)/rate
   let phase=tau*t*f+(lead?.12*Math.sin(tau*5*t)*Math.min(1,t*4):0)
   let env=Math.min(1,t/(lead?.016:.005),remain/(lead?.035:.08))
   let sample=lead?.34*(.77+.23*Math.exp(-5*t))*(Math.sin(phase)+.13*Math.sin(2*phase)+.05*Math.sin(3*phase)):.115*Math.exp(-2.9*t)*(Math.sin(phase)+.45*Math.sin(2*phase)*Math.exp(-2*t)+.17*Math.sin(3*phase))
   w[t0+i]+=env*sample
 }
}
for(let n of song.Melody)tone(n.Ms,n.Length,72+[0,2,4,5,7,9,11][n.Key],true)
for(let n of song.Chords)[[0,4,7],[2,5,9],[4,7,11],[5,9,12],[-5,-1,2],[-3,0,4],[-5,-1,2,5]][n.Key].forEach((v,j)=>tone(n.Ms+j*15,n.Length+135,60+v,false))
for(let i=3900;i<w.length;i++)w[i]=Math.tanh(w[i]+.075*w[i-3900]+.045*w[i-2150])
fs.writeFileSync('duet.raw',Buffer.from(w.buffer))
