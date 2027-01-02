// Coordinates in the project always refer to the unmodified, EXIF-oriented source.
import {depthRows,depthPoint,segments,jointRatios} from './fit-views.mjs';
export const clamp=(n,lo=0,hi=1)=>Math.max(lo,Math.min(hi,n));
const median=values=>values.sort((a,b)=>a-b)[Math.floor(values.length/2)];
export const round=n=>Math.round(n*1e5)/1e5;
export const profile=v=>v.side==='left'||v.side==='right';
export const frontal=v=>v.side==='front'||v.side==='back';
export const sides=['front','right','back','left','angle','unknown'];
export const rect=(x,y,w,h)=>({x:round(clamp(x)),y:round(clamp(y)),w:round(clamp(w,.01,1-x)),h:round(clamp(h,.01,1-y))});
export const validRect=b=>b&&[b.x,b.y,b.w,b.h].every(Number.isFinite)&&b.x>=0&&b.y>=0&&b.w>=.005&&b.h>=.005&&b.x+b.w<=1.0001&&b.y+b.h<=1.0001;
export const regions=[
 ['shoulders','shoulder',.215],['chest','rib',.277],['waist','waist',.355],['hips','hip',.504],
 ...depthRows,['chestDepth','chest',.277],['depth','tummy',.410]
];
export const measurements=[...regions,...segments];

// Estimate the backdrop along each scanline. A photo with an ambiguous background
// falls back to one editable frame rather than silently inventing three subjects.
export function detect({width:w,height:h,data:pixels}){
 const mask=new Uint8Array(w*h),counts=new Uint16Array(w);
 // Sleeves and cuffs can touch either edge. On a studio backdrop a single
 // contaminated edge pixel would otherwise turn the entire row into foreground.
 function backdrop(x){
   const lines=Array.from({length:h},(_,y)=>(y*w+x)*4);
   const bg=[0,1,2,3].map(c=>median(lines.map(i=>pixels[i+c])));
   return lines.filter(i=>bg.every((v,c)=>Math.abs(v-pixels[i+c])<12)).length>h*.7?bg:null;
 }
 const left=backdrop(0),right=backdrop(w-1);
 for(let y=0;y<h;y++){
   const base=y*w, a=left||pixels.subarray(base*4,base*4+4),b=right||pixels.subarray((base+w-1)*4,(base+w)*4);
   for(let x=0;x<w;x++){
     const i=(base+x)*4,t=x/Math.max(1,w-1);
     if(pixels[i+3]<45)continue;
     let gap=0;
     for(let c=0;c<3;c++)gap+=Math.abs(pixels[i+c]-a[c]*(1-t)-b[c]*t);
     if(gap>65||pixels[i+3]-a[3]*(1-t)-b[3]*t>80){mask[base+x]=1;counts[x]++}
   }
 }
 const runs=[];
 let start=-1,end=-1;
 function close(){
   if(start>=0&&end-start>=Math.max(2,.038*h))runs.push([start,end+1]);
   start=end=-1;
 }
 // If hands bridge two views, look for three separate full-height cores.
 // Keep the conservative single frame when the secondary pass is ambiguous.
 let usable=false;
 for(const fraction of [.062,.16,.25]){
   runs.length=0;
   for(let x=0;x<w;x++){
     if(counts[x]>h*fraction){
       if(start<0) start=x;
       end=x;
     }else if(start>=0&&x-end>Math.max(1,.012*w))close();
   }
   close();
   usable=runs.length>1&&runs.length<=6&&runs.every(([l,r])=>
     (r-l)>.065*w&&counts.subarray(l,r).some(v=>v>h*.25));
   if(fraction>.062)usable=usable&&runs.length===3&&runs.every(([l,r],i)=>
     Math.abs((l+r)/(2*w)-(i+.5)/3)<.12&&counts.subarray(l,r).some(v=>v>h*.45));
   if(usable)break;
 }
 const boxes=(usable?runs:[[0,w]]).map(([l,r],i,all)=>{
   const x0=i?(all[i-1][1]+l)/2/w:0, x1=i<all.length-1?(r+all[i+1][0])/2/w:1;
   return rect(x0,0,x1-x0,1);
 });
 return {w,h,mask,boxes,uncertain:!usable};
}

export function paintMask({w,h},mask,s){
 const r=Math.max(1,Math.round(s.size*Math.max(w,h)));
 const x=Math.round(s.x*w),y=Math.round(s.y*h);
 for(let j=Math.max(0,y-r);j<=Math.min(h-1,y+r);j++){
   const dx=Math.round(Math.sqrt(Math.max(0,r*r-(j-y)**2)));
   mask.fill(s.value,j*w+Math.max(0,x-dx),j*w+Math.min(w,x+dx+1));
 }
}

// Use nearby rows as evidence when the arms touch the torso at the chest
// line. Require two gaps, material beyond both gaps and a stable inner span.
function torsoSpan(w,mask,x0,x1,y,mid,height,a,b){
 const width=b-a;
 if(width<height*.19)return [a,b];
 const spans=[];
 for(let j=y;j<=y+height*.065;j++){
   const on=x=>mask[j*w+x]===1;
   let l=mid,r=mid;
   if(!on(mid))continue;
   while(l>x0&&on(l-1))l--;
   while(r+1<x1&&on(r+1))r++;
   if(r-l>width*.84||r-l<width*.44)continue;
   const step=Math.round(width*.1);
   if(!on(l-step)||!on(r+step)||l-step<x0||r+step>=x1)continue;
   spans.push([l,r]);
   if(spans.length>=Math.max(3,Math.round(height*.006)))
     return [median(spans.map(s=>s[0])),median(spans.map(s=>s[1]))];
 }
 return [a,b];
}

// A hanging lock of hair behind the shoulder can be separated by a very
// narrow gap. Ignore a rear fragment only if the gap recurs across rows.
function sideSpan(w,mask,y,height,a,b,reverse){
 const width=b-a,edges=[];
 const x=n=>reverse?b-n:a+n;
 const radius=Math.max(2,Math.round(height*.019));
 for(let row=y-radius;row<=y+radius;row++){
   const on=n=>mask[row*w+x(n)]===1;
   if(!on(Math.round(width*.5)))continue;
   let i=Math.round(width*.41);
   while(i>=0&&on(i))i--;
   if(i<width*.09||!on(i-Math.ceil(width*.05)))continue;
   edges.push(i+1);
 }
 if(edges.length<radius*1.12)return [a,b];
 const rear=median(edges);
 return reverse?[a,x(rear)]:[x(rear),b];
}

// Choose the tallest substantial connected silhouette for the height and
// central axis only. Isolated backdrop gradients need not move the crown.
// The editable mask and separated arm and foot pixels stay available.
function envelope(w,mask,x0,x1,y0,y1){
 const width=x1-x0,count=width*(y1-y0);
 const seen=new Uint8Array(count),stack=new Uint32Array(count);
 const parts=[];
 for(let y=y0;y<y1;y++)for(let x=x0;x<x1;x++){
   const root=(y-y0)*width+x-x0;
   if(seen[root]||!mask[y*w+x])continue;
   let top=y,end=y,left=x,right=x,len=1,size=0;
   stack[0]=root;seen[root]=1;
   while(len){
     const i=stack[--len],u=x0+i%width,v=y0+Math.floor(i/width);
     top=Math.min(top,v);end=Math.max(end,v);left=Math.min(left,u);right=Math.max(right,u);size++;
     for(let j=Math.max(y0,v-1);j<=Math.min(y1-1,v+1);j++){
       for(let k=Math.max(x0,u-1);k<=Math.min(x1-1,u+1);k++){
         const next=(j-y0)*width+k-x0;
         if(seen[next]||!mask[j*w+k])continue;
         seen[next]=1;stack[len++]=next;
       }
     }
   }
   if(size>count*.009&&end-top>(y1-y0)*.09)parts.push({top,end,left,right,size});
 }
 // Low-contrast garments can partition a single figure into several
 // substantial components. Rejoin those near the main body axis.
 parts.sort((a,b)=>b.size-a.size);
 if(!parts.length)return;
 const bounds={...parts[0]};
 if(bounds.end-bounds.top>(y1-y0)*.82)return bounds;
 for(const part of parts.slice(1)){
   const gap=Math.max(bounds.left-part.right,part.left-bounds.right);
   if(gap>width*.08)continue;
   bounds.top=Math.min(bounds.top,part.top);bounds.end=Math.max(bounds.end,part.end);
   bounds.left=Math.min(bounds.left,part.left);bounds.right=Math.max(bounds.right,part.right);
 }
 if(bounds.end-bounds.top>(y1-y0)*.65)return bounds;
}

// Keep a middle segment when arms are separated from the torso. Brush labels for
// clothing and hair remain visible but have no weight in the measured body rows.
export function landmarks({w,h,mask},box){
 const x0=Math.floor(box.x*w),x1=Math.min(w,Math.ceil((box.x+box.w)*w));
 const y0=Math.floor(box.y*h),y1=Math.min(h,Math.ceil((box.y+box.h)*h));
 const found=envelope(w,mask,x0,x1,y0,y1);
 const {top,end,left,right}=found??{top:y0,end:y1-1,left:x0,right:x1-1};
 const mid=(left+right)/2;
 const point=(x,y,hidden=false)=>({x:round(x/w),y:round(y/h),hidden,origin:found?'image':'template'});
 const marks={head:point(mid,top),feet:point(mid,end)};
 for(const [key,,ratio] of regions){
   const y=Math.round(top+(end-top)*ratio);
   let a=x1,b=x0;
   for(let x=x0;x<x1;x++)if(mask[y*w+x]===1){a=Math.min(x,a);b=Math.max(x,b)}
   if(key!=='shoulders'&&mask[y*w+Math.round(mid)]===1&&!profile(box)){
     a=b=Math.round(mid);
     while(a>x0&&mask[y*w+a-1]===1)a--;
     while(b+1<x1&&mask[y*w+b+1]===1)b++;
   }
   if(found&&key==='chest'&&frontal(box))
     [a,b]=torsoSpan(w,mask,x0,x1,y,Math.round(mid),end-top,a,b);
   if(found&&key==='chestDepth'&&profile(box)&&b>a)
     [a,b]=sideSpan(w,mask,y,end-top,a,b,box.side==='left');
   const hidden=!found||b-a<.025*(end-top);
   if(hidden){a=mid-(right-left)*.3;b=mid+(right-left)*.3}
   marks[key+'A']=point(a,y,hidden);
   marks[key+'B']=point(b,y,hidden);
 }
 for(const [id,t] of [['elbow',.365],['wrist',.505],['knee',.73],['ankle',.94]]){
   const d=(right-left)*(t<.53?.44:.14);
   marks[id+'A']=point(mid-d,top+(end-top)*t);
   marks[id+'B']=point(mid+d,top+(end-top)*t);
 }
 return marks;
}

export function ratios(v,aspect){
 const result={},p=v.points;
 if(!p||p.head?.hidden||p.feet?.hidden||!p.head||!p.feet)return result;
 const full=p.feet.y-p.head.y;
 if(!(full>.04))return result;
 for(const [key] of regions){
   if(!(depthPoint(key)?profile(v):frontal(v)))continue;
   const a=p[key+'A'],b=p[key+'B'];
   if(!a||!b||a.hidden||b.hidden||Math.abs(a.y-b.y)>full*.06)continue;
   const ratio=(b.x-a.x)*aspect/full;
   if(Number.isFinite(ratio)&&ratio>.035&&ratio<1)result[key]=ratio;
 }
 if(frontal(v))Object.assign(result,jointRatios(p,full));
 return result;
}

export function combine(samples){
 const goals={},conflicts=[];
 for(const [key] of measurements){
   const matches=samples.filter(s=>s.values[key]!=null);
   if(!matches.length)continue;
   const first=matches.find(s=>s.primary);
   const list=matches.map(s=>s.values[key]),m=median(list);
   if(list.at(-1)-list[0]>.25*m){
     conflicts.push(key);
     if(!first)continue;
   }
   // Use both sides equally on an even number of compatible views.
   goals[key]=first?first.values[key]:list.length%2?m:(list[list.length/2-1]+m)*.5;
 }
 return {goals,conflicts};
}

// Derive the local response of the selected template instead of assuming dimensions
// or model-specific slider units. Only apply a trial if it reduces the target error.
export async function estimate(actor,goals,measure,section='all',height=0){
 const locked=k=>actor.locks?.includes(k)||actor.locks?.includes('all');
 const params=actor.params,changes=[];
 let current=await measure();
 for(const [key,k] of [...segments,['height','height'],...regions]){
   if(locked(k)||(section!=='all'&&section!==key))continue;
   const target=key==='height'?height:goals[key];
   if(!target)continue;
   const value=m=>key==='height'?m.height:m[key]/m.height;
   const p=params[k]??0,initial=value(current);
   if(!Number.isFinite(initial)||Math.abs(initial-target)<.001)continue;
   params[k]=p+.2;
   const derivative=(value(await measure())-initial)/.2;
   params[k]=p;
   if(!Number.isFinite(derivative)||Math.abs(derivative)<.0001)continue;
   const next=round(p+clamp((target-initial)/derivative,-2.5,2.5));
   if(Math.abs(next)>10000)continue;
   params[k]=next;
   const trial=await measure();
   if(Math.abs(value(trial)-target)<Math.abs(initial-target)){current=trial;changes.push(key)}
   else params[k]=p;
 }
 await measure();
 return changes;
}
