import {Vector3,Quaternion,Euler,Matrix4} from 'three';
import {solveTarget,setIKTarget,shape} from './posture.mjs';
import {limbBounds,localJoint} from './limbBounds.mjs';
import {applySculpt} from './sculpt.mjs';

const signOf=key=>key.endsWith('L')?1:-1;
const rotation=angles=>new Quaternion().setFromEuler(new Euler(...(angles??[0,0,0]).map(x=>x*Math.PI/180),'ZYX'));
const relative=(p,v,i,down)=>{p.fromArray(v,3*i);p.z-=down;return p};

// Actual vertices of the chosen knee or posterior thigh. A bent leg carries
// its axes with it. Keep a range of surface points to accommodate a short arm.
function contactPatch(b,env,zone){
 const rear=zone.startsWith('thighBack'),side=zone.at(-1),sign=signOf(side);
 const {a,z,back,right}=env.thigh[side],{v,down}=env.sample;
 const patch=[],center=new Vector3(),radial=new Vector3();
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i];
   if(r<(rear?547:684)||r>(rear?639:730)||b.f.limb[i]>.12||b.a.base[3*i]*sign<=0)continue;
   const point=relative(new Vector3(),v,i,down);
   center.lerpVectors(a,z,(r-492)/220);
   radial.subVectors(point,center).normalize();
   if(radial.dot(back)*(rear?1:-1)<.54)continue;
   const sideWeight=radial.dot(right)*sign;
   patch.push({point,r,sideWeight});
 }
 return patch;
}

// Predict the wrist-to-finger offsets using the same two bone rotation as
// posture.mjs. Only a sparse cloud is needed in the search. Check the dense
// deformed hand again before reporting a distance to the caller.
export function handCloud(b,o,joint){
 const sign=signOf(joint),orig=shape(b,{...o,joints:{},pose:['reach','cross','sit'].includes(o.pose)?'stand':o.pose});
 const wrist=orig.joints[joint],arm=wrist.clone().sub(orig.joints['elbow'+joint.at(-1)]).normalize();
 const torso=rotation(o.joints?.rotate_lumbar),inverse=torso.clone().invert(),end=rotation(o.joints?.['rotate_'+joint]);
 const offsets=[],cells=new Set(),p=new Vector3();
 for(let i=0;i<b.n;i++){
   if(b.f.r[i]<470||b.f.limb[i]<.8||b.a.base[3*i]*sign<=0)continue;
   p.fromArray(orig.v,i*3).sub(wrist);
   const id=Math.round(p.x*90)+Math.round(p.y*90)*256+Math.round(p.z*90)*65536;
   if(cells.has(id))continue;
   cells.add(id);
   offsets.push({v:p.clone(),station:b.f.r[i]});
 }
 const q=new Quaternion(),direction=new Vector3();
 return (elbow,tip,visit,orient=null)=>{
   direction.subVectors(tip,elbow).normalize().applyQuaternion(inverse);
   q.setFromUnitVectors(arm,direction).premultiply(torso);
   if(orient){if(!orient(q))return}
   else q.premultiply(end);
   for(const offset of offsets)visit(p.copy(offset.v).applyQuaternion(q).add(tip),offset.station);
 };
}

// A knee rest uses the broad side of the palm. Follow the local thigh axis
// and choose the least wrist correction among reachable elbow positions.
function palmRest(env,patch,hand,joint){
 const sign=signOf(joint),{a,z,back,right}=env.thigh[joint.at(-1)];
 const axis=z.clone().sub(a).normalize(),n=new Vector3(),p=new Vector3();
 const frame=(normal,down)=>new Quaternion().setFromRotationMatrix(
   new Matrix4().makeBasis(normal,down,normal.clone().cross(down)));
 const origin=frame(new Vector3(-sign,0,0),new Vector3(0,-.17,-1).normalize()).invert();
 let best;
 for(const sideWeight of [.81,.68,.54,.36])for(const r of [695,710]){
   const rank=x=>Math.abs(x.r-r)*.002+Math.abs(x.sideWeight-sideWeight)*.11;
   const target=patch.reduce((a,b)=>rank(a)<rank(b)?a:b).point;
   const out=right.clone().multiplyScalar(sign*sideWeight).addScaledVector(back,-Math.sqrt(1-sideWeight**2));
   for(const tilt of [0,.38,-.38,.68,-.68,-.82]){
     const fingers=axis.clone().applyAxisAngle(out,sign*tilt);
     const desired=frame(out.clone().negate(),fingers).multiply(origin);
     const goal=target.clone().addScaledVector(fingers,-.064).addScaledVector(out,.014);
     for(let deg=-85;deg<=85;deg+=5){
       const angle=deg*Math.PI/180,pole=[sign*Math.cos(angle),-Math.sin(angle),0];
       const [s,e,w]=solveTarget(env.sample,joint,goal.toArray(),pole);
       if(goal.distanceTo(w)>.007||sign*e.x<.11)continue;
       let angles,gap=Infinity,depth=0,turn;
       const check=(point,radius)=>{depth=Math.max(depth,radius-env.distance(point,n))};
       hand(e,w,(point,station)=>{
         if(station>=483&&station<=514)gap=Math.min(gap,point.distanceTo(target));
         check(point,.001);
       },q=>{
         const delta=desired.clone().multiply(q.clone().invert());
         angles=new Euler().setFromQuaternion(delta,'ZYX').toArray().slice(0,3).map(v=>v*180/Math.PI);
         turn=delta.angleTo(new Quaternion());
         if(turn>1.65||Math.abs(angles[0])>75||Math.abs(angles[1])>38||Math.abs(angles[2])>84)return false;
         q.copy(desired);
         return true;
       });
       if(gap>.023||depth>.012)continue;
       for(let j=2;j<=6;j++)check(p.lerpVectors(s,e,j/6),.04);
       for(let j=1;j<=6;j++)check(p.lerpVectors(e,w,j/6),.04-.002*j);
       if(depth>.012)continue;
       const cost=gap+depth*3+turn*.007+Math.max(0,.307-sign*e.x)*.35+Math.abs(tilt)*.004;
       if(!best||cost<best.cost)best={cost,tip:w,pole,angles};
     }
   }
 }
 return best;
}

export function setBodyContact(b,scene,groups,next,joint,zone){
 if(!/^hand[LR]$/.test(joint)||!/^(knee|thighBack)[LR]$/.test(zone)||next.pins?.[joint])return {ok:false};
 const env=limbBounds(b,scene,groups,next,joint),patch=contactPatch(b,env,zone);
 if(!patch.length)return {ok:false};
 const rear=zone.startsWith('thighBack'),side=joint.at(-1),sign=signOf(joint);
 const sample=env.sample,shoulder=localJoint(sample,'shoulder'+side);
 const hand=handCloud(b,next,joint);
 const p=new Vector3(),n=new Vector3(),shift=new Vector3();
 let best=null;
 function attempt(goal,pole,target){
   const chain=solveTarget(sample,joint,goal.toArray(),pole);
   let dist=Infinity,depth=0;
   shift.set(0,0,0);
   function check(point,radius){
     const gap=radius-env.distance(point,n);
     if(gap>depth){depth=gap;shift.copy(n).multiplyScalar(gap+.002)}
   }
   for(let j=2;j<=6;j++)check(p.lerpVectors(chain[0],chain[1],j/6),.04);
   for(let j=1;j<=6;j++)check(p.lerpVectors(chain[1],chain[2],j/6),.04-.002*j);
   hand(chain[1],chain[2],q=>{
     dist=Math.min(dist,target.distanceToSquared(q));
     check(q,.003);
   });
   const cost=Math.sqrt(dist)+depth*6+.08*Math.max(0,.17-sign*chain[1].x);
   if(!best||cost<best.cost)best={cost,pole,tip:chain[2],target};
   return depth;
 }
 for(const lateral of [.34,.7])for(const station of rear?[580,616]:[705,689]){
   const rank=q=>Math.abs(q.r-station)*.002+Math.abs(q.sideWeight-lateral)*.09;
   const target=patch.reduce((a,b)=>rank(a)<rank(b)?a:b).point;
   for(const pole of [[sign,.44,.17],[sign,.03,-.83],[sign,.21,1]]){
     for(const length of [.08,.12,.155]){
       const aim=shoulder.clone().sub(target).normalize();
       const goal=target.clone().addScaledVector(aim,length);
       goal.x+=sign*(rear?.084:.022);
       goal.y+=rear?.023:-.019;
       for(let repeat=0;repeat<3;repeat++){
         if(attempt(goal,pole,target)<.001)break;
         goal.add(shift);
       }
     }
   }
 }
 // Refine from a feasible pose toward the patch, without changing bone lengths.
 for(const step of [.03,.015,.007,.003,.0015])for(let i=0;i<3;i++){
   const {tip,pole,target}=best;
   for(const d of [step,-step])attempt(tip.clone().setComponent(i,tip.getComponent(i)+d),pole,target);
 }
 if(!rear&&side===zone.at(-1)&&(!next.hands?.[side]||next.hands[side]==='open')){
   const palm=palmRest(env,patch,hand,joint);
   if(palm){
     const candidate={...next};
     const result=checkContact(candidate,palm);
     if(result.ok){next.joints=candidate.joints;return result}
   }
 }
 return checkContact(next,best);
 function checkContact(next,best){
 let final,clearance=-Infinity;
 const goal=best.tip.clone();
 for(let pass=0;pass<4;pass++){
   // The dedicated contact action always records the solved bend plane. This
   // does not change the checkbox or constrain subsequent free manipulation.
   const candidate={...next,naturalPose:true,joints:{...next.joints}};
   if(best.angles)candidate.joints['rotate_'+joint]=best.angles;
   setIKTarget(candidate,joint,goal.toArray(),sample,best.pole);
   const posed=shape(b,candidate);
   if(candidate.sculpt?.length)applySculpt(b,posed.v,candidate.sculpt);
   let closest=Infinity;
   for(let i=0;i<b.n;i++){
     if(b.f.r[i]<283||b.f.limb[i]<.8||b.a.base[3*i]*sign<=0)continue;
     const d=env.distance(relative(p,posed.v,i,posed.down),n);
     if(d<closest){closest=d;shift.copy(n)}
   }
   if(closest>clearance){final=posed;next.joints=candidate.joints;clearance=closest}
   if(closest>=.0005)break;
   goal.addScaledVector(shift,.0015-closest);
 }
 const owner=groups.get(next.id);
 let gap=Infinity,point;
 const world=patch.map(({point})=>owner.localToWorld(point.clone().add(new Vector3(0,0,sample.down))));
 for(let i=0;i<b.n;i++){
   if(b.f.r[i]<470||b.f.limb[i]<.8||b.a.base[3*i]*sign<=0)continue;
   p.fromArray(final.v,i*3).applyMatrix4(owner.matrixWorld);
   for(const ref of world){
     const d=p.distanceToSquared(ref);
     if(d<gap){gap=d;point=ref}
   }
 }
 gap=Math.sqrt(gap);
 return {ok:gap<=.02&&clearance>=-.001,gap,point:point?.toArray()};
 }
}
