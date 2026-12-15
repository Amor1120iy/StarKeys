const a=require('./peaks.json'), pcs='CcDdEFfGgAaB'
function bins(t,d,lo=30,hi=83){
 let c=Array(100).fill(0)
 for(let i=Math.max(0,Math.round(50*t));i<Math.round(50*(t+d));i++)for(let [m,p] of a[i]||[])if(m>=lo-.5&&m<hi+.5)c[Math.round(m)]+=p
 return c
}
function sort(c){return c.map((v,i)=>[i,v]).sort((a,b)=>b[1]-a[1])}
const name=i=>pcs[i%12]+(Math.floor(i/12)-1)
function show(t,d,n){for(let i=0;i<n;i++){let c=sort(bins(t+i*d,d));console.log((t+i*d).toFixed(2),c.slice(0,5).map(([m,v])=>name(m)+':'+Math.round(v/d/50)).join(' '))}}
function bpm(t,d){
 let b=a.slice(t*50,(t+d)*50).map((row,i)=>row.reduce((s,[m,v])=>s+Math.max(0,v-((a[t*50+i-3]||[]).find(([n])=>Math.abs(n-m)<.65)?.[1]||0)),0))
 let res=[]
 for(let f=65;f<210;f+=.05){
 let r=0,j=0
 b.forEach((v,i)=>{r+=v*Math.cos(2*Math.PI*f*i/3000);j+=v*Math.sin(2*Math.PI*f*i/3000)})
 res.push([f,Math.hypot(r,j),Math.atan2(j,r)*30/Math.PI/f])
 }
 let best=[];for(let row of res.sort((a,b)=>b[1]-a[1]))if(best.every(([f])=>Math.abs(f-row[0])>2)&&best.length<4)best.push(row)
 console.log(t,best.map(row=>row.map(x=>x.toFixed(3)).join('/')).join(' '))
}
eval(process.argv[2])
