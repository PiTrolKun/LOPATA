import {defaultScene} from './canvas/schema.mjs';
import {detect,landmarks,ratios,combine,estimate} from './fit-core.mjs';
import {fitMeasures} from './fit-views.mjs';

// Fixed RGBA raster, independent of GPU, antialiasing and font settings. Height
// from crown to sole is 500 px. At y = 252 each wrist is one pixel off the hip.
// The front figure's left cuff touches x = 0, so that edge is not backdrop.
function sheet(){
 const width=900,height=560,data=new Uint8ClampedArray(width*height*4);
 for(let i=3;i<data.length;i+=4)data[i]=255;
 const widths=[[0,6,6],[9,17,18],[36,19,21],[59,11,13],[74,13,16],
   [95,59,32],[108,71,38],[123,55,43],[139,50,48],[178,46,37],[205,55,41],
   [235,64,42],[252,65,41],[269,63,38],[301,58,33],[366,42,18],[401,40,20],
   [469,31,11],[486,32,12],[500,43,29]];
 for(let y=0;y<=500;y++){
   const k=widths.findIndex(row=>row[0]>=y);
   const half=axis=>{
     if(k===0)return widths[0][axis];
     const a=widths[k-1],b=widths[k];
     return Math.round(a[axis]+(b[axis]-a[axis])*(y-a[0])/(b[0]-a[0]));
   };
   for(const cx of [150,450,750]){
     const side=cx===450;
     for(let dx=cx===150?-150:-85;dx<=85;dx++){
       const x=Math.abs(dx);
       const cuff=cx===150&&y>=235&&y<=277&&dx<=-67;
       const arm=cuff||(!side&&y>=108&&y<=289&&x>=Math.min(67,50+Math.floor((y-108)/8))&&x<=Math.min(81,71+Math.floor((y-108)/8)));
       if(!arm&&(x>half(side?2:1)||(!side&&y>278&&x<Math.min(12,1+Math.floor((y-278)/9)))))continue;
       const i=((30+y)*width+cx+dx)*4;
       data[i]=196;data[i+1]=150;data[i+2]=122;
     }
   }
 }
 return {width,height,data};
}

export async function probeFit(view){
 const raster=sheet();
 const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',raster.data));
 const hash=Array.from(digest,x=>x.toString(16).padStart(2,'0')).join('').toUpperCase();
 const found=detect(raster);
 const samples=found.boxes.map((box,i)=>{
   const frame={...box,side:['front','right','back'][i]||'unknown'};
   frame.points=landmarks(found,frame);
   return {values:ratios(frame,found.w/found.h)};
 });
 const {goals,conflicts}=combine(samples);
 const scene=defaultScene(),actor=scene.objects[0];
 const measure=async()=>{
   await view.setScene(scene);
   return fitMeasures(view,actor);
 };
 const before=await measure();
 const changed=await estimate(actor,goals,measure);
 const after=await measure();
 return {hash,views:found.boxes.length,conflicts:conflicts.length,samples,goals,before,after,changed};
}
