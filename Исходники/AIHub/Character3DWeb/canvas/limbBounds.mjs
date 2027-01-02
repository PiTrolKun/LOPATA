import {Vector3,Matrix3,Matrix4,Quaternion} from 'three';
import {supports} from './contactScene.mjs';

// The IK solver uses actor-local metres *before* the sitting/stepping offset.
// Compute distances in that space even when a prop and its owner are scaled differently.
export function localJoint(sample,key){
 const p=sample.joints[key].clone();p.z-=sample.down;return p;
}
function furniture(g,sample,item){
 const map=item.inverse.clone().multiply(g.matrixWorld).multiply(new Matrix4().makeTranslation(0,0,sample.down));
 const transpose=new Matrix3().setFromMatrix4(map).transpose();
 const q=new Vector3(),n=new Vector3(),h=item.half;
 return (p,out)=>{
   q.copy(p).applyMatrix4(map);
   let dist;
   if(item.sphere){
     dist=q.length()-h.x;
     if(q.lengthSq()>1e-14)n.copy(q).normalize();else n.set(0,0,1);
   }else{
     const x=Math.abs(q.x)-h.x,y=Math.abs(q.y)-h.y,z=Math.abs(q.z)-h.z;
     dist=Math.max(x,y,z);
     if(dist>0){
       n.set(Math.sign(q.x)*Math.max(x,0),Math.sign(q.y)*Math.max(y,0),Math.sign(q.z)*Math.max(z,0));
       dist=n.length();n.divideScalar(dist);
     }else if(dist===x)n.set(Math.sign(q.x)||1,0,0);
     else if(dist===y)n.set(0,Math.sign(q.y)||1,0);
     else n.set(0,0,Math.sign(q.z)||1);
   }
   n.applyMatrix3(transpose);
   const length=Math.max(n.length(),1e-10);
   out.copy(n).divideScalar(length);
   return dist/length;
 };
}

// Cross sections from the current posed mesh. Supporting lines in the plane
// normal to each bone follow local fat, muscle, length and sculpt edits.
function legSection(b,sample,side,lower){
 const a=localJoint(sample,(lower?'knee':'hip')+side),z=localJoint(sample,(lower?'foot':'knee')+side);
 const axis=z.clone().sub(a),len=Math.max(.001,axis.length());axis.divideScalar(len);
 const down=new Vector3(0,0,-1);
 const orient=new Quaternion().setFromUnitVectors(down,axis);
 const back=new Vector3(0,1,0).applyQuaternion(orient),right=new Vector3(1,0,0).applyQuaternion(orient);
 const angles=16,steps=12,sign=side==='L'?1:-1;
 const normals=Array.from({length:angles},(_,i)=>{
   const theta=i*2*Math.PI/angles;
   return right.clone().multiplyScalar(Math.cos(theta)).addScaledVector(back,Math.sin(theta));
 });
 const bands=Array.from({length:steps+1},()=>new Float64Array(angles));
 const delta=new Vector3();
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i];
   if(r<(lower?685:459)||r>(lower?957:746)||b.f.limb[i]>.25||b.a.base[3*i]*sign<=0)continue;
   delta.fromArray(sample.v,3*i);delta.z-=sample.down;delta.sub(a);
   const t=Math.round(delta.dot(axis)*steps/len);
   if(t<0||t>steps)continue;
   const band=bands[t];
   for(let j=0;j<angles;j++)band[j]=Math.max(band[j],delta.dot(normals[j]));
 }
 for(let i=0;i<=steps;i++)for(let j=0;j<angles;j++){
   if(bands[i][j]<=0)bands[i][j]=bands[i-1]?.[j]||bands[i+1]?.[j]||.03;
 }
 function distance(p,out){
   const q=delta.copy(p).sub(a),along=q.dot(axis),t=Math.min(steps,Math.max(0,along*steps/len));
   const index=Math.min(steps-1,Math.floor(t)),f=t-index;
   let d=-Infinity,face=0;
   for(let j=0;j<angles;j++){
     const x=q.dot(normals[j])-((1-f)*bands[index][j]+f*bands[index+1][j]);
     if(x>d){d=x;face=j}
   }
   const end=Math.max(-along,along-len);
   if(end>d){out.copy(axis).multiplyScalar(along<0?-1:1);return end}
   out.copy(normals[face]);
   return d;
 }
 return {distance,a,z,back,right};
}

// Follow the bent spine with overlapping ellipsoids. A flat cap at the hip
// alone would let a hand aimed down at a thigh pass through the pelvis first.
function trunk(b,sample){
 const stations=[255,310,360,411,468].map(r=>({r,min:new Vector3(Infinity,Infinity,Infinity),
   max:new Vector3(-Infinity,-Infinity,-Infinity)}));
 const q=new Vector3();
 for(let i=0;i<b.n;i++){
   if(b.f.limb[i]>.12||b.f.r[i]<233||b.f.r[i]>490)continue;
   q.fromArray(sample.v,i*3);q.z-=sample.down;
   for(const s of stations)if(Math.abs(b.f.r[i]-s.r)<21){s.min.min(q);s.max.max(q)}
 }
 for(const s of stations){
   s.center=s.min.clone().lerp(s.max,.5);
   const radii=s.max.clone().sub(s.min).multiplyScalar(.49);
   radii.max(new Vector3(.04,.081,.081));
   s.factor=new Vector3(1,1,1).divide(radii);
 }
 const projected=new Vector3();
 return (p,out)=>{
   let best=Infinity;
   for(const {center,factor} of stations){
     const len=q.copy(p).sub(center).multiply(factor).length();
     if(len<1e-8){out.set(1,0,0);return -1/factor.x}
     projected.copy(q).multiply(factor);
     const size=projected.length(),d=(len-1)*len/size;
     if(d<best){best=d;out.copy(projected).divideScalar(size)}
   }
   return best;
 };
}
export function limbBounds(b,scene,groups,o,joint){
 const owner=groups.get(o.id),sample=owner.userData.result;
 owner.updateMatrixWorld(true);
 const list=[],thigh={};
 if(joint.startsWith('hand'))list.push(trunk(b,sample));
 for(const side of ['L','R']){
   if(joint==='foot'+side)continue;
   thigh[side]=legSection(b,sample,side,false);
   list.push(thigh[side].distance,legSection(b,sample,side,true).distance);
 }
 if(o.collision!=='off'){
   for(const item of supports(scene,groups))if(item.id!==o.ignoreSupport)list.push(furniture(owner,sample,item));
   if(sample.contact){
     const center=new Vector3(...sample.contact.center);
     center.z-=sample.down;
     list.push((p,n)=>{n.subVectors(p,center);const d=n.length();n.normalize();return d-sample.contact.radius});
   }
 }
 const n=new Vector3();
 function distance(p,out){
   let best=Infinity;
   for(const test of list){
     const d=test(p,n);
     if(d<best){best=d;out.copy(n)}
   }
   return best;
 }
 return {distance,thigh,sample};
}
