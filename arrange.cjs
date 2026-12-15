const fs=require('fs'),a=require('./peaks.json')
const Name="茶太 · 团子大家族（全曲 100拍）",Melody=[],Chords=[]
const pcs=[63,65,67,68,70,72,74], names=['C','Dm','Em','F','G','Am','G7'], keys='ASDFJKL'
function line(base,seq,grid,end){
 if(seq.length!==grid.length)throw Error(seq)
 let start=grid.map((q,i)=>{
   let t=base+q*.3, m=pcs[seq[i]-1], best=0,shift=0
   function amp(f){return (a[f]||[]).reduce((s,[n,v])=>s+(Math.abs(n-m)<.7?v:Math.abs(n-m-12)<.7?v*.42:0),0)}
   for(let j=-3;j<=3;j++){
     let f=Math.round(t*50)+j,score=amp(f+2)-amp(f-2)-Math.abs(j)*4
     if(score>best){best=score;shift=j}
   }
   return Math.round(t*1000)+shift*10
 })
 for(let i=0;i<seq.length;i++){
   let dt=(start[i+1]??Math.round(1000*(base+.3*end)))-start[i]
   let gap=seq[i]===seq[i+1]?45:dt>850?125:dt>420?42:15
   Melody.push({Ms:start[i],Length:dt-gap,Key:+seq[i]-1})
 }
}
function verse(t,alt=false){
 let v=[0,1,2,4,6,8,10,12,14]
 line(t,'214455641',v,15.7)
 line(t+4.8,alt?'21445565':'214455664',alt?v.slice(0,8):[0,1,2,4,6,8,10,11,12],14.5)
 line(t+9.6,'214455641',v,15.7)
 line(t+14.4,'2144554',[0,1,2,4,6,7,8],11.9)
}
verse(.18);verse(19.4,true);verse(38.6,true)
for(let j=0;j<3;j++)line(57.86+j*4.8,j===2?'65424524124141':'65424524124',[0,1,2,3,5,6,7,8,10,12,14,16,19,20].slice(0,j===2?14:11),j===2?24:15.9)
function refrain(t,ending){
 for(let k of [0,9.6])line(t+k,'1245542456756',[0,1,2,3,4,6,7,8.9,10,11,12,13,14],16)
 line(t+4.8,'42455425476',[0,1,2,3,4,6,7,9,10,11,12],15.6)
 line(t+14.4,'43223434',[0,2,4,7,8,10,11,13],ending?19:15.8)
}
refrain(75.85,false);refrain(95.05,true)
for(let j=0;j<3;j++)line(115.49+j*4.8,j===1?'541456':'542456',[0,1,2,3,4,7],10)
line(128.67,'45623456',[0,1,3,5,8,10,12,15],16)
line(133.47,'12542452',[0,2,4,5,7,10,12,15],16)
line(138.27,'24541654',[0,2,4,5,7,10,12,15],16)
line(143.07,'45245214',[0,2,4,5,7,10,12,15],16)
line(147.87,'2451351',[0,2,4,5,7,10,13],20)
line(156.83,'23',[0,1],2)
for(let j=0;j<4;j++)refrain(157.48+j*19.2,j===3)
Melody.sort((x,y)=>x.Ms-y.Ms);Melody.pop();verse(233);verse(252.2)
const triads=[[0,4,7],[2,5,9],[4,7,11],[5,9,0],[7,11,2],[9,0,4],[7,11,2,5]]
function chord(t,d,preferred){
 let c=Array(12).fill(0),bass=Array(12).fill(0)
 for(let f=Math.round(50*t);f<50*(t+d);f++)for(let [n,v] of a[f]||[]){
   let p=(Math.round(n)+9)%12
   if(n<79)c[p]+=v*(n<58?2:1)
   if(n<52)bass[p]+=v
 }
 let sum=c.reduce((s,v)=>s+v,0)||1,bs=bass.reduce((s,v)=>s+v,0)||1
 let fit=triads.map((tri,k)=>tri.reduce((s,p)=>s+c[p],0)/sum*Math.sqrt(3/tri.length)+.32*bass[tri[0]]/bs+(preferred===k?.48:0))
 let Key=fit.indexOf(Math.max(...fit))
 Chords.push({Ms:Math.round(t*1000),Length:Math.round(d*1000)-35,Key})
}
function vc(t){[3,0,3,5,3,0,4,3].forEach((k,i)=>chord(t+2.4*i,2.4,k))}
vc(.18);vc(19.38);vc(38.58)
;[1,3,1,3,1,3,0].forEach((k,i)=>chord(57.78+i*2.4,2.4,k))
function cc(t){[2,1,3,5,5,1,3,1,2,1,3,5,5,4,6,3].forEach((k,i)=>chord(t+1.2*i,1.2,k))}
cc(75.84);cc(95.04)
;[3,5,3].forEach((k,i)=>chord(115.46+i*4.8,2.8,k))
;[1,1,3,3,5,5,3,3,0,0].forEach((k,i)=>chord(129.86+i*2.4,2.4,k))
for(let j=0;j<4;j++)cc(157.46+j*19.2)
Chords.pop();vc(233);vc(252.2)
for(let track of [Melody,Chords]){
 track.sort((x,y)=>x.Ms-y.Ms)
 for(let i=0;i<track.length-1;i++)track[i].Length=Math.min(track[i].Length,track[i+1].Ms-track[i].Ms-12)
 for(let [i,n] of track.entries())if(n.Key<0||n.Key>6||n.Length<70||n.Ms+n.Length>track[i+1]?.Ms){throw Error('overlap or invalid note '+i)}
 console.log(track.length,track.at(-1))
}
console.log(Chords.map(n=>names[n.Key]).join(' '))
fs.writeFileSync(Name+'.json',JSON.stringify({Name,Melody,Chords}))
fs.writeFileSync(Name+'.csv','\ufeff声部,起点毫秒,时长毫秒,音符,按键\r\n'+[Melody,Chords].flatMap((track,j)=>track.map(n=>[j?'尤克里里':'竖笛',n.Ms,n.Length,j?names[n.Key]:n.Key+1,keys[n.Key]].join(','))).join('\r\n'))


