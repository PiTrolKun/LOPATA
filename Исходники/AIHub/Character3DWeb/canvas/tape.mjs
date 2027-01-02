import {Vector3} from 'three';

// Trace the template's anatomical section through each deformed triangle.
// These are surface paths, not elliptical approximations or garment sizes.
const rows={shoulderDepth:[215,1,true],waistDepth:[355,1],hipDepth:[504,1],waist:[355,0],depth:[410,1],hips:[504,0],chest:[277,0],chestDepth:[277,1],
 shoulders:[215,0,true],waistLoop:[355],chestLoop:[277],hipsLoop:[504],bellyLoop:[410],projection:[410,1]};
export function tape(b,g,key){
 const v=g?.userData?.result?.v;
 if(!v||!Object.hasOwn(rows,key))return;
 const [r,axis,arms]=rows[key],tri=b.body,points=[],s=g.scale;
 let length=0,lo,hi;
 for(let j=0;j<tri.length;j+=3){
   const segment=[];
   for(let q=0;q<3;q++){
     const a=tri[j+q],c=tri[j+(q+1)%3];
     if(!arms&&(b.f.limb[a]>.47||b.f.limb[c]>.47))continue;
     const x=b.f.r[a],y=b.f.r[c];
     if((x<r)===(y<r))continue;
     const p=new Vector3().fromArray(v,3*a).lerp(new Vector3().fromArray(v,3*c),(r-x)/(y-x));
     segment.push(p);
     if(axis!==undefined){
       if(!lo||p.getComponent(axis)<lo.getComponent(axis))lo=p;
       if(!hi||p.getComponent(axis)>hi.getComponent(axis))hi=p;
     }
   }
   if(segment.length===2){
     points.push(...segment);length+=segment[0].clone().sub(segment[1]).multiply(s).length()
   }
 }
 if(!points.length)return;
 if(axis===undefined)return {value:length,points};
 if(key==='projection')hi=lo.clone().setY(0);
 else hi=lo.clone().setComponent(axis,hi.getComponent(axis));
 return {value:(hi.getComponent(axis)-lo.getComponent(axis))*s.getComponent(axis),points:[lo,hi],ends:true}
}
