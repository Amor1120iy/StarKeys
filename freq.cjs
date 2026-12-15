const fs=require('fs'),x=new Float32Array(fs.readFileSync('dango.raw').buffer),N=4096,R=11025;
let re=new Float64Array(N),im=re.slice(),win=re.map((_,i)=>i<2400?.5-.5*Math.cos(2*Math.PI*i/2400):0),rev=re.map((_,i)=>parseInt(i.toString(2).padStart(12,'0').split('').reverse().join(''),2)),co=re.map((_,i)=>Math.cos(i*2*Math.PI/N)),si=re.map((_,i)=>Math.sin(i*2*Math.PI/N))
let out=[]
for(let t=0;t<x.length/R;t+=.02){
 im.fill(0);let p=Math.round(t*R)-1200
 for(let j=0;j<N;j++)re[rev[j]]=(x[p+j]||0)*win[j]
 for(let h=1;h<N;h*=2)for(let j=0;j<N;j+=2*h)for(let k=j;k<j+h;k++){
 let a=(k-j)*N/(2*h),b=k+h,u=re[b]*co[a]-im[b]*si[a],v=im[b]*co[a]+re[b]*si[a]
 re[b]=re[k]-u;im[b]=im[k]-v;re[k]+=u;im[k]+=v
 }
 for(let k=0;k<1600;k++)re[k]=Math.sqrt(re[k]**2+im[k]**2)
 let peaks=[]
 for(let k=14;k<1500;k++){
 let l=re[k-1],r=re[k+1],v=re[k];if(v<.15||v<l||v<=r)continue
 let m=69+12*Math.log2((k+.5*(l-r)/(l+r-2*v))*R/N/440)
 peaks.push([Math.round(m*10)/10,Math.round(v*100)/100])
 }
 out.push(peaks.sort((a,b)=>b[1]-a[1]).slice(0,32))
}
fs.writeFileSync('peaks.json',JSON.stringify(out))
