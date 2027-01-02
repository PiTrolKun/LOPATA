import {Euler,Quaternion,Vector3} from 'three';
import {jointLimits,solveTarget} from './naturalPose.mjs';

const rad=Math.PI/180;
const namePattern=/^(?:lumbar|head|(?:shoulder|elbow|hand|hip|knee|foot)[LR])$/;
const vector=a=>Array.isArray(a)&&a.length===3&&a.every(Number.isFinite);
function active(o,name){
 const value=o.joints?.[name];
 if(value==null)return null;
 if(!vector(value))throw Error('Invalid joint rotation');
 return value.some(v=>v%360!==0)?value:null;
}
export function rotateJoint(next,joint,axis,degrees){
 if(!namePattern.test(joint)||![0,1,2].includes(axis)||!Number.isFinite(degrees))throw Error('Invalid joint rotation');
 const key='rotate_'+joint;
 next.joints??={};
 const angles=(next.joints[key]??[0,0,0]).slice();
 const limit=jointLimits(next,joint,axis);
 angles[axis]=limit?Math.max(limit[0],Math.min(limit[1],degrees)):degrees;
 next.joints[key]=angles;
 return next;
}
export function setIKTarget(next,joint,target,currentSample=null,pole=null){
 if(!/^(?:foot|hand)[LR]$/.test(joint)||!vector(target))throw Error('Invalid IK point');
 const side=joint.at(-1),arm=joint.startsWith('hand');
 const joints=next.joints??={};
 // The new goal takes over the two preceding bones. Keep the terminal twist.
 for(const jointName of arm?['shoulder','elbow']:['hip','knee'])delete joints['rotate_'+jointName+side];
 const basis=arm&&active(next,'rotate_lumbar');
 if(basis)joints['basis_'+joint]=basis.slice();else delete joints['basis_'+joint];
 const natural=next.naturalPose!==false;
 const hint='pole_'+joint,bend='bend_'+joint;
 delete joints[bend];
 if(natural&&currentSample){
   const [base,mid,tip]=solveTarget(currentSample,joint,target,pole);
   const upper=mid.clone().sub(base),lower=tip.clone().sub(mid);
   const normal=new Vector3().crossVectors(upper,lower).normalize();
   joints[bend]=normal.multiplyScalar(upper.angleTo(lower)/rad).toArray();
   // The IK solve in posture.mjs runs before torso rotation.
   if(basis)upper.applyQuaternion(rotation(basis)(1).invert());
   joints[hint]=upper.toArray();
   joints[joint]=tip.toArray();
 }else{
   if(natural)joints[hint]=vector(pole)?pole.slice():[side==='L'?.23:-.23,arm?.45:-1,arm?-1:0];
   else delete joints[hint];
   joints[joint]=target.slice();
 }
 return next;
}
const ramp=(x,start,end)=>{
 const t=Math.max(0,Math.min(1,(x-start)/(end-start)));
 return t*t*(3-2*t);
};
// Extrinsic X, Y, Z in the actor frame. Blend rotations instead of positions
// so a large bend does not collapse the transverse radius at the joint.
function rotation(angles){
 const e=new Euler(...angles.map(v=>(v%360)*rad),'ZYX');
 const q=new Quaternion().setFromEuler(e);
 const partial=new Quaternion(),tmp=new Euler(0,0,0,'ZYX');
 return weight=>weight>=1?q:partial.setFromEuler(tmp.set(e.x*weight,e.y*weight,e.z*weight,'ZYX'));
}
function rotatePoint(p,center,q){
 return p.sub(center).applyQuaternion(q).add(center);
}
// Bone centres are inferred on the current torso before limbs and props move.
// Use the central strip only, so a large abdominal bulge cannot push the spine forward.
export function centre(b,v,station){
 const p=new Vector3(),sample=new Vector3();
 let mass=0;
 for(let i=0;i<b.n;i++){
   const k=i*3;
   const distance=Math.abs(b.f.r[i]-station);
   if(distance>=17||b.f.limb[i]>.12)continue;
   const weight=(1-distance/17)*(1-ramp(Math.abs(b.a.base[k]),.023,.059));
   p.addScaledVector(sample.fromArray(v,k),weight);mass+=weight;
 }
 if(!mass)throw Error('Missing torso landmark');
 return p.divideScalar(mass);
}
export function bindGoal(o,joint,pivot,dest){
 const basis=active(o,'basis_'+joint);
 const p=new Vector3().fromArray(dest);
 return basis?rotatePoint(p,pivot,rotation(basis)(1).invert()):p;
}
export function movesAnchor(o,arm,side){
 return arm?(active(o,'rotate_lumbar')||active(o,'rotate_shoulder'+side)||active(o,'rotate_elbow'+side)):
   (active(o,'rotate_hip'+side)||active(o,'rotate_knee'+side));
}
function influence(b,i,kind,arm,side){
 const {r,limb}=b.f,s=r[i];
 if(kind==='head')return b.f.head[i];
 // Upper arms, fingers and the attached scalp translate rigidly with the chest.
 if(kind==='lumbar')return i>=b.n?1:Math.max(limb[i],ramp(s,474,288));
 const lateral=b.a.base[i*3]*side;
 if(lateral<=0)return 0;
 if(arm){
   if(kind==='shoulder')return limb[i];
   return limb[i]*(kind==='hand'?ramp(s,438,481):ramp(s,303,374));
 }
 const leg=1-limb[i];
 if(kind==='hip')return leg*ramp(s,420,548)*(1-(1-ramp(lateral,0,.052))*(1-ramp(s,515,584)));
 return leg*(kind==='foot'?ramp(s,922,966):ramp(s,660,770));
}
function rotateBranch(b,sample,joints,o,kind,descendants,arm=false,side=''){
 const key=kind+side,angles=active(o,'rotate_'+key);
 if(!angles)return;
 const q=rotation(angles),center=joints[key],v=sample.v;
 const direction=side==='L'?1:-1,point=new Vector3();
 const count=side?b.n:b.N;
 let nearest=Infinity,ballWeight=0;
 const ball=sample.contact?new Vector3(...sample.contact.center):null;
 for(let i=0;i<count;i++){
   const w=influence(b,i,kind,arm,direction);
   if(!ball&&w<=0)continue;
   point.fromArray(v,i*3);
   if(ball){
     const dist=point.distanceToSquared(ball);
     if(dist<nearest){nearest=dist;ballWeight=w}
   }
   if(w>0)rotatePoint(point,center,q(w)).toArray(v,i*3);
 }
 if(ball&&ballWeight>0)rotatePoint(ball,center,q(ballWeight)).toArray(sample.contact.center);
 for(const child of descendants)rotatePoint(joints[child],center,q(1));
}

export function rotateTorso(b,sample,joints,o){
 rotateBranch(b,sample,joints,o,'lumbar',
   ['head','shoulderL','elbowL','handL','shoulderR','elbowR','handR']);
 rotateBranch(b,sample,joints,o,'head',[]);
}
export function rotateLimb(b,sample,joints,o,arm,side){
 const root=arm?'shoulder':'hip',middle=arm?'elbow':'knee',tip=arm?'hand':'foot';
 const end=tip+side,mid=middle+side;
 rotateBranch(b,sample,joints,o,root,[mid,end],arm,side);
 rotateBranch(b,sample,joints,o,middle,[end],arm,side);
 return [joints[root+side],joints[mid],joints[end]];
}
export function rotateEnd(b,sample,joints,o,arm,side){
 rotateBranch(b,sample,joints,o,arm?'hand':'foot',[],arm,side);
}
