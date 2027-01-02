import {Vector3,Quaternion} from 'three';
import {solveTarget,setIKTarget} from './posture.mjs';
import {localJoint,limbBounds} from './limbBounds.mjs';
import {handCloud} from './skinContact.mjs';
export {setBodyContact} from './skinContact.mjs';

// Dragging asks for a point. Preserve the existing bend where possible and
// change the pole before spending the remaining motion along a tangent.
export function limbDrag(b,scene,groups,o,joint){
 const env=limbBounds(b,scene,groups,o,joint),arm=joint.startsWith('hand'),side=joint.at(-1);
 const root=(arm?'shoulder':'hip')+side,mid=(arm?'elbow':'knee')+side;
 const p=new Vector3(),normal=new Vector3(),axis=new Vector3();
 const radius=arm?.029:.044;
 const hand=arm?handCloud(b,o,joint):null;
 function assess(sample,goal,pole,previous,destination){
   const chain=solveTarget(sample,joint,goal.toArray(),pole);
   let push=0;
   const shift=new Vector3();
   function test(point,width){
     const depth=width-env.distance(point,normal);
     if(depth>push){
       push=depth;
       shift.copy(normal).multiplyScalar(depth+.001);
     }
   }
   for(let i=0;i<2;i++)for(let j=i?1:3;j<=6;j++){
     const t=j/6;
     p.lerpVectors(chain[i],chain[i+1],t);
     const width=arm?(i?.045-.014*t:.045):(i?.058-.014*t:.074-.018*t);
     test(p,width);
   }
   hand?.(chain[1],chain[2],point=>test(point,.003));
   // A clear final elbow is not sufficient if it would sweep through a
   // support. Prefer the other side of the bend circle when necessary.
   const span=Math.min(32,Math.ceil(previous.distanceTo(chain[1])/.022));
   for(let i=1;i<span;i++)test(p.lerpVectors(previous,chain[1],i/span),arm?.038:.05);
   const score=push*28+chain[2].distanceTo(destination)+chain[1].distanceTo(previous)*.075;
   return {chain,pole,score,shift,push};
 }
 return (next,request,sample=env.sample)=>{
   const a=localJoint(sample,root),elbow=localJoint(sample,mid),tip=localJoint(sample,joint);
   const goal=tip.clone(),delta=solveTarget(sample,joint,request)[2].sub(tip);
   // Substeps also keep the target on the near side on a large mouse jump.
   const reach=a.distanceTo(elbow)+elbow.distanceTo(tip);
   delta.clampLength(0,reach*2);
   const steps=Math.max(1,Math.min(96,Math.ceil(delta.length()/(radius*.6))));
   delta.divideScalar(steps);
   for(let i=0;i<steps;i++){
     goal.add(delta);
     const depth=radius-env.distance(goal,normal);
     if(depth>0)goal.addScaledVector(normal,depth+.0005);
   }
   let best;
   const destination=goal.clone(),outward=side==='L'?1:-1;
   const rot=new Quaternion();
   for(let pass=0;pass<4;pass++){
     const initial=assess(sample,goal,null,elbow,destination);
     let choice=initial;
     if(initial.push>0){
       axis.subVectors(initial.chain[2],a).normalize();
       for(const angle of [15,-15,35,-35,60,-60,90,-90]){
         const pole=initial.chain[1].clone().sub(a).applyQuaternion(rot.setFromAxisAngle(axis,angle*Math.PI/180));
         const candidate=assess(sample,goal,pole.toArray(),elbow,destination);
         if(candidate.score<choice.score)choice=candidate;
         if(choice.push<=.0001)break;
       }
     }
     if(!best||choice.score<best.score)best=choice;
     if(choice.push<=.0001)break;
     goal.add(choice.shift);
   }
   if(best.push>.0001){
     // At a junction (knee/thigh, shoulder/table) a normal from one
     // surface may point into the next. Try the accessible lateral rim.
     for(const span of [.045,.09,.15,.23]){
       const edge=destination.clone();edge.x+=outward*span;
       for(const pole of [null,[outward,.3,-.25]]){
         const trial=assess(sample,edge,pole,elbow,destination);
         if(trial.score<best.score)best=trial;
       }
       if(best.push<=.0001)break;
     }
   }
   setIKTarget(next,joint,best.chain[2].toArray(),sample,best.pole);
 };
}
