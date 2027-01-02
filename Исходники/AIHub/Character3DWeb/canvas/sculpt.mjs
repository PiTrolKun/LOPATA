import {selectionMask} from './part-mask.mjs';
import {Vector3} from 'three';
import {clamp,smooth} from './posture.mjs';

function adjacency(b){
 const graph=Array.from({length:b.N},()=>[]);
 for(let i=0;i<b.a.tri.length;i++){
   const j=b.a.tri[i],k=b.a.tri[i%3===2?i-2:i+1];
   graph[j].push(k);
   graph[k].push(j);
 }
 return graph;
}
// Strokes are attached to a triangle vertex in the rest mesh. This keeps edits
// on the same anatomical surface when changing pose. Mask strokes are reversible too.
export const poseKey=o=>JSON.stringify([o.pose,o.joints||{},o.hands||{},o.pins||{},
  ...(o.digits&&Object.keys(o.digits).length?[o.digits]:[])]);
export function applySculpt(b,v,strokes=[],o={}){
 const current=strokes.length?poseKey(o):'';
 if(strokes.length===0)return null;
 if(!Array.isArray(strokes)||strokes.length>2000)throw Error('Stroke limit');
 const p=b.a.base, mask=new Float32Array(b.N);
 for(const stroke of strokes){
   if(stroke.muted||stroke.poseKey&&stroke.poseKey!==current)continue;
   const gain=Number.isFinite(stroke.gain)?clamp(stroke.gain,0,1):1;
   const {at,radius,delta,mode,mirror,strength,falloff=.6}=stroke;
   if(!Number.isInteger(at)||at<0||at>=b.N||!Number.isFinite(radius)||radius<=0||
    !Number.isFinite(strength)||!Number.isFinite(falloff)||delta?.length!==3||!delta.every(Number.isFinite))throw Error('Invalid stroke');
   const [x,y,z]=[p[3*at],p[3*at+1],p[3*at+2]];
   const area=stroke.partRegion?selectionMask(b,stroke.partRegion,stroke.partSide):null;
   const copy=mode==='smooth'?v.slice():null;
   if(copy&&!b.neighbours)b.neighbours=adjacency(b);
   for(let i=0;i<b.N;i++){
     if((at<b.n)!==(i<b.n))continue;
     const j=i*3;
     const sign=mirror && x*p[j]<0?-1:1;
     const dist=((p[j]-x*sign)**2+(p[j+1]-y)**2+(p[j+2]-z)**2)/(radius*radius);
     if(dist>=1)continue;
     const weight=gain*smooth(Math.sqrt(dist),1,.8*(1-clamp(falloff,0,1)));
     if(mode==='mask'||mode==='erase'){
       mask[i]=clamp(mask[i]+(mode==='mask'?1:-1)*weight,0,1);
       continue;
     }
     const w=weight*(1-mask[i])*(area?area[i]??0:1);
     for(let q=0;q<3;q++){
       let d=delta[q]*(q?1:sign);
       if(copy){
         const row=b.neighbours[i];
         if(!row.length)continue;
         d=(row.reduce((total,t)=>total+copy[3*t+q],0)/row.length-copy[j+q])*Math.min(1,strength);
       }
       v[j+q]+=d*w;
     }
   }
 }
 return mask;
}
export function createStroke(hit,eventStart,eventEnd,delta,cfg){
 const {face,object,point}=hit;
 const p=object.worldToLocal(point.clone()),v=object.geometry.attributes.position;
 const ids=[face.a,face.b,face.c];
 const distance=id=>new Vector3().fromBufferAttribute(v,id).distanceToSquared(p);
 ids.sort((a,b)=>distance(a)-distance(b));
 const power=clamp(cfg.strength,.001,3);
 const mode=cfg.brush||'pull';
 const raw=object.worldToLocal(delta.clone().add(point)).sub(p);
 if(mode==='inflate'||mode==='press'){
   const dy=eventStart.y-eventEnd.y;
   raw.copy(face.normal).multiplyScalar((mode==='inflate'?1:-1)*power*(.012+Math.abs(dy)*.001));
 }else raw.multiplyScalar(power);
 return {at:object.userData.body[ids[0]],radius:cfg.radius,mirror:cfg.mirror!==false,strength:power,falloff:cfg.falloff??.6,mode,delta:raw.toArray()};
}
