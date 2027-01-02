import {Quaternion,Vector3} from 'three';

// Editor limits in degrees relative to the chosen pose. The actor looks towards -Y.
// In particular X folds the torso forward, flexes a knee and extends an elbow.
const ranges={
 lumbar:[[-38,138],[-47,47],[-72,72]],head:[[-59,63],[-45,45],[-83,83]],
 shoulder:[[-178,65],[-175,51],[-94,94]],hand:[[-78,82],[-39,39],[-85,85]],
 hip:[[-128,38],[-63,35],[-52,52]],foot:[[-54,40],[-30,30],[-37,37]]
};
const clamp=(v,lo,hi)=>Math.max(lo,Math.min(hi,v));
const radians=Math.PI/180;
const flex=arm=>arm?150:147;
const mirror=([lo,hi])=>[-hi,-lo];
const shifted=([lo,hi],by)=>[Math.min(0,lo-by),Math.max(0,hi-by)];
const vector=a=>Array.isArray(a)&&a.length===3&&a.every(Number.isFinite);
const sideOf=joint=>joint.endsWith('L')?1:-1;
const project=(v,n)=>v.addScaledVector(n,-v.dot(n));

export function jointLimits(o,joint,axis){
 if(o.naturalPose===false)return null;
 const part=joint.replace(/[LR]$/,''),side=sideOf(joint),inverted=o.pose==='hands';
 const overhead=inverted||o.pose==='raised';
 let range=ranges[part]?.[axis];
 if(part==='elbow'||part==='knee'){
   const arm=part==='elbow',tip=(arm?'hand':'foot')+joint.at(-1),bend=o.joints?.['bend_'+tip];
   let normal=new Vector3(arm?(overhead&&!inverted?1:-1):(inverted?-1:1),0,0);
   let angle=arm?(o.pose==='cross'?85:o.pose==='sit'?29:0):
     o.pose==='sit'?89:o.pose==='step'?38:o.pose==='stair'&&side<0?66:0;
   if(vector(bend)){
     const v=new Vector3(...bend);
     angle=v.length();
     if(angle>1)normal=v.normalize();
   }
   const weight=normal.getComponent(axis);
   if(Math.abs(weight)>.55){
     range=shifted([arm?-7:-4,flex(arm)],angle);
     if(weight<0)range=mirror(range);
   }else{
     const lateral=axis===2?(arm?80:23):(arm?16:10);
     range=[-lateral,lateral];
   }
 }else if(!range)return null;
 else if(part==='head')range=shifted(range,axis===0?o.joints?.head?.[1]??0:axis===2?o.joints?.head?.[0]??0:0);
 else if(part==='shoulder'){
   if(axis===0&&overhead)range=inverted?[-190,25]:[-25,190];
   if(axis===1&&side*(overhead?-1:1)<0)range=mirror(range);
 }else if(part==='hip'){
   if(axis===0&&o.pose==='sit')range=shifted(range,-89);
   if((axis===0&&inverted)||(axis===1&&side<0))range=mirror(range);
 }else if(axis===0&&inverted)range=mirror(range);
 // A pose from an older project can already lie outside the limit. Allow the
 // next gesture to come back towards it without snapping on the first pixel.
 const last=o.joints?.['rotate_'+joint]?.[axis]??0;
 return [Math.min(last,range[0]),Math.max(last,range[1])];
}

export function setHeadAngles(next,angles){
 if(!vector(angles))throw Error('Invalid head angles');
 const j=next.joints??={},prior=j.head??[0,0,0];
 const value=angles.slice();
 if(next.naturalPose!==false)for(const [i,axis] of [[0,2],[1,0]]){
   const [lo,hi]=shifted(ranges.head[axis],j.rotate_head?.[axis]??0);
   value[i]=clamp(value[i],Math.min(lo,prior[i]),Math.max(hi,prior[i]));
 }
 // Legacy drags pivoted around a fixed height. Mark only newly authored
 // rotations, so the neck follows the actual head in an inverted or leaning pose.
 if(next.naturalPose!==false&&(!j.head||!prior.some(x=>x)))j.anchor_head=[1,0,0];
 j.head=value;
 return next;
}

function planeDirection(direction,pole,arm,side,inverted){
 const lateral=new Vector3(inverted?-1:1,0,0);
 const front=new Vector3().crossVectors(direction,lateral);
 const guide=project(pole.clone(),direction);
 if(guide.lengthSq()<1e-12){
   if(arm)project(guide.copy(lateral).multiplyScalar(side),direction);
   if(guide.lengthSq()<1e-12)guide.copy(front);
   if(guide.lengthSq()<1e-12)guide.set(0,0,-1);
 }
 guide.normalize();
 if(!arm&&front.lengthSq()>1e-6){
   // Keep the knee in the front sector of the leg, even after a pole reversal.
   front.normalize();
   const across=new Vector3().crossVectors(direction,front);
   const angle=clamp(Math.atan2(guide.dot(across),guide.dot(front)),-29*radians,29*radians);
   guide.copy(front).multiplyScalar(Math.cos(angle)).addScaledVector(across,Math.sin(angle));
 }
 return guide;
}

// A two-link triangle with an inner radius as well as an outer one. A target at
// the shoulder or hip cannot collapse the joint, and an unreachable one does
// not scale either segment. All coordinates here are local, before sit/step.
export function solveLimited(chain,goal,pole,arm){
 const [a,e,f]=chain,upper=a.distanceTo(e),lower=e.distanceTo(f);
 const heading=goal.clone().sub(a),length=heading.length();
 if(length<1e-7)heading.subVectors(f,a);
 if(heading.lengthSq()<1e-12)heading.set(0,0,-1);
 heading.normalize();
 const inner=Math.sqrt(upper*upper+lower*lower+2*upper*lower*Math.cos(flex(arm)*radians));
 const radius=clamp(length,inner,upper+lower);
 const along=(upper*upper-lower*lower+radius*radius)/(2*Math.max(radius,1e-9));
 const height=Math.sqrt(Math.max(0,upper*upper-along*along));
 const guide=project(pole.clone(),heading);
 if(guide.lengthSq()<1e-12)guide.set(1,0,0).cross(heading);
 if(guide.lengthSq()<1e-12)guide.set(0,0,1).cross(heading);
 return [a,a.clone().addScaledVector(heading,along).addScaledVector(guide.normalize(),height),
     a.clone().addScaledVector(heading,radius)];
}

// Preserve the current bend plane by transporting it to the new direction.
// An obstacle search may supply a preferred elbow direction instead.
export function solveTarget(sample,joint,target,pole=null){
 const arm=joint.startsWith('hand'),side=joint.at(-1),j=sample.joints;
 const local=key=>{const p=j[key+side].clone();p.z-=sample.down??0;return p};
 const chain=[local(arm?'shoulder':'hip'),local(arm?'elbow':'knee'),local(arm?'hand':'foot')];
 const [a,e,f]=chain,previous=f.clone().sub(a).normalize(),direction=new Vector3(...target).sub(a);
 const inverted=j.hipL.z>j.lumbar.z;
 const radius=direction.length(),upper=e.distanceTo(a),lower=e.distanceTo(f);
 const min=Math.sqrt(upper*upper+lower*lower+2*upper*lower*Math.cos(flex(arm)*radians));
 if(radius<1e-7)direction.copy(previous);
 direction.normalize();
 if(radius<min){
   // Through the centre of the joint, an infinitesimal cursor step would flip
   // the whole bend plane. Rotate progressively inside the unreachable ball.
   const arc=new Quaternion().setFromUnitVectors(previous,direction);
   direction.copy(previous).applyQuaternion(new Quaternion().slerp(arc,radius/Math.max(min,1e-8)));
 }
 if(arm){
   // Keep the rear overhead sector out of reach, relative to the bent chest
   // (never world Z). A straight handstand still lies outside this cone.
   const across=j.shoulderL.clone().sub(j.shoulderR).normalize();
   const up=project(j.shoulderL.clone().lerp(j.shoulderR,.5).sub(j.lumbar),across).normalize();
   const behind=up.clone().cross(across).multiplyScalar(Math.cos(31*radians)).addScaledVector(up,Math.sin(31*radians));
   const limit=Math.cos(52*radians);
   if(direction.dot(behind)>limit){
     project(direction,behind);
     if(direction.lengthSq()<1e-10)direction.copy(across).multiplyScalar(sideOf(joint));
     direction.setLength(Math.sin(52*radians)).addScaledVector(behind,limit);
   }
 }else{
   const flip=inverted?-1:1;
   const sideAngle=clamp(Math.asin(clamp(direction.x*flip*sideOf(joint),-1,1)),-33*radians,62*radians);
   const d=clamp(radius,min,upper+lower);
   const offset=Math.acos(clamp((upper*upper+d*d-lower*lower)/Math.max(1e-9,2*upper*d),-1,1));
   const sagittal=clamp(Math.atan2(direction.y,-direction.z*flip),offset-128*radians,offset+38*radians);
   direction.set(flip*sideOf(joint)*Math.sin(sideAngle),Math.sin(sagittal)*Math.cos(sideAngle),
     -flip*Math.cos(sagittal)*Math.cos(sideAngle));
 }
 const transport=new Quaternion().setFromUnitVectors(previous,direction);
 const guide=vector(pole)?new Vector3(...pole):project(e.clone().sub(a),previous).applyQuaternion(transport);
 return solveLimited(chain,a.clone().addScaledVector(direction,radius),
   planeDirection(direction,guide,arm,sideOf(joint),inverted),arm);
}
