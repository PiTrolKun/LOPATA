import {Vector3,Quaternion,Euler} from 'three';
import {baseState,geometry,poses as originals} from './engine.mjs';
import {poses} from './schema.mjs';
import {centre,bindGoal,movesAnchor,rotateTorso,rotateLimb,rotateEnd} from './jointRotation.mjs';
import {solveLimited} from './naturalPose.mjs';
export {solveTarget,jointLimits,setHeadAngles} from './naturalPose.mjs';
export {rotateJoint,setIKTarget} from './jointRotation.mjs';
export const clamp=(n,lo,hi)=>Math.max(lo,Math.min(hi,n));
export const smooth=(x,lo,hi)=>{let u=clamp((x-lo)/(hi-lo),0,1);return u*u*(3-2*u)};
const deg=Math.PI/180;
const point=(v,i)=>new Vector3().fromArray(v,i*3);
const dirs={L:1,R:-1};
const male={shoulder:.83,hip:-.67,chest:-1.29,rib:1.05,waist:1.23,arm:.32,armMass:.17,neck:1.36,legMass:-.05,
 chinWidth:2.1,cheekBone:.52,chinLift:-.93,tone:.61,seat:-.37,cap:.28,pecs:.76,height:.53,frame:.19,lipSize:-.56,head:.19};
const chainWeight=(b,i,arm)=>arm?b.f.limb[i]:1-b.f.limb[i];

function slice(b,v,r,arm,side){
 const p=new Vector3();
 let w=0;
 for(let i=0;i<b.n;i++){
   const k=i*3;
   if(Math.sign(b.a.base[k])!==side)continue;
   const q=chainWeight(b,i,arm)*Math.max(0,1-Math.abs(b.f.r[i]-r)/15);
   if(q<.1)continue;
   for(let j=0;j<3;j++)p.setComponent(j,p.getComponent(j)+q*v[k+j]);
   w+=q;
 }
 return p.multiplyScalar(1/Math.max(1,w));
}
function makeChain(b,v,side,arm){
 const pt=r=>slice(b,v,r,arm,side);
 const [root,joint,tip]=arm?[pt(222),pt(338),pt(462)]:[pt(492),pt(712),pt(945)];
 if(arm){
   root.x*=.88;
   root.z+=.021;
 }
 return [root,joint,tip];
}
// Two-bone solution in world metres. Keep segment lengths fixed and move the pole
// out of line before solving a nearly straight elbow or knee.
function solve([base,elbow,tip],goal,pole){
 const a=elbow.distanceTo(base), b=tip.distanceTo(elbow);
 const direct=goal.clone().sub(base), length=direct.length();
 const dist=clamp(length,Math.abs(a-b)+1e-4,a+b-1e-4);
 if(length<1e-6)direct.set(0,0,-1);
 direct.normalize();
 const x=(a*a-b*b+dist*dist)/(2*dist), y=Math.sqrt(Math.max(0,a*a-x*x));
 let guide=pole.clone().addScaledVector(direct,-pole.dot(direct));
 if(guide.lengthSq()<1e-6)guide.set(1,0,0).cross(direct);
 if(guide.lengthSq()<1e-6)guide.set(0,0,1).cross(direct);
 return [base,base.clone().addScaledVector(direct,x).addScaledVector(guide.normalize(),y),base.clone().addScaledVector(direct,dist)];
}
function rotateBetween(a,b){return new Quaternion().setFromUnitVectors(a.normalize(),b.normalize())}
function deform(b,v,chain,target,side,arm){
 const [a,e,f]=chain, [,e1,f1]=target;
 const q0=rotateBetween(e.clone().sub(a),e1.clone().sub(a)), q1=rotateBetween(f.clone().sub(e),f1.clone().sub(e1));
 const p=new Vector3(),u=new Vector3(),w=new Vector3();
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i],k=i*3;
   if(b.a.base[k]*side<0)continue;
   let union=chainWeight(b,i,arm);
   if(!arm)union*=smooth(r,424,533);
   if(union<.00001)continue;
   const flex=arm?smooth(r,304,371):smooth(r,656,764);
   p.fromArray(v,k);
   u.copy(p).sub(a).applyQuaternion(q0).add(a);
   w.copy(p).sub(e).applyQuaternion(q1).add(e1);
   const blended=u.lerp(w,flex);
   // Limit loss of surface at a large bend by restoring the transverse radius.
   const joint=1-4*(flex-.5)**2;
   if(joint>0){
     const old=p.distanceTo(e),cur=blended.distanceTo(e1);
     if(cur>.0001)blended.sub(e1).multiplyScalar(1+joint*.58*(Math.min(1.7,old/cur)-1)).add(e1);
   }
   p.lerp(blended,union).toArray(v,k);
 }
}
function fingers(b,v,side,gesture,adjust){
 if((!gesture||gesture==='open')&&!adjust)return;
 const full=gesture==='fist'||gesture==='point',bend=full?1.17:gesture==='grip'?.68:0;
 const av=slice(b,v,503,true,side);
 for(let i=0;i<b.n;i++){
   const k=3*i;
   if(b.a.base[k]*side<=0 || b.m.fore[i]<.08)continue;
   const r=b.f.r[i],x=v[k]-av.x,z=v[k+2]-av.z;
   const keep=gesture==='point'?b.m.digits[i*5]:0;
   let extra=0;
   if(adjust)for(let digit=0;digit<5;digit++)extra+=b.m.digits[i*5+digit]*clamp(Number(adjust[digit])||0,-60,90)*deg;
   const angle=side*clamp(bend*(1-keep)+extra,-.55,1.66)*smooth(r,490,558);
   v[k]=av.x+x*Math.cos(angle)+z*Math.sin(angle);
   v[k+2]=av.z+z*Math.cos(angle)-x*Math.sin(angle);
 }
}
// Estimate visible effort from the additional presets, rotations and supported
// limbs. The four measured templates keep their own weights in engine.mjs.
const loads={
  step:[.06,.04,.04,.10,.03,.19,.28,.37,.31],
  stair:[.05,.03,.02,.15,.02,.28,.48,.54,.35],
  sit:[.02,.02,.01,.09,.01,.07,.07,.05,.04],
  reach:[.42,.23,.1,.24,.15,.28,.18,.19,.15],
  cross:[.20,.31,.16,.13,.17,.10,.09,.12,.1]
};
function loadForPose(o){
  const magnitude=id=>Math.min(1,Math.hypot(...(o.joints?.[id]||[]))/90);
  const limb=(a,b)=>Math.max(...['L','R'].map(s=>Math.max(magnitude('rotate_'+a+s),magnitude('bend_'+b+s))));
  const bend=magnitude('rotate_lumbar'),arms=limb('elbow','hand'),shoulder=limb('shoulder','hand');
  const legs=limb('knee','foot'),hip=limb('hip','foot');
  const hands=['handR','handL'].filter(k=>o.pins?.[k]).length*.5;
  const boost=[.34*shoulder+.2*hands,.31*arms+.22*hands,.18*arms+.18*hands,.25*bend+.09*shoulder,
    .13*shoulder,.35*bend+.11*hip,.33*hip+.15*bend,.37*legs+.19*hip,.18*legs];
  return {presetLoad:loads[o.pose],boost}
}
export function shape(b,o,targets={}){
 if(!Object.hasOwn(poses,o.pose))throw Error('Unknown pose');
 const state=baseState(o.params,Object.hasOwn(originals,o.pose)?o.pose:'stand',o.gravity,o.load);
 if(o.kind==='male')for(const [k,val] of Object.entries(male))state.params[k]+=val;
 state.contact=o.contact;
 if(state.load==='auto')Object.assign(state,loadForPose(o));
 const downVector=new Vector3(...({left:[-1,0,0],right:[1,0,0],up:[0,0,1],front:[0,-1,0],back:[0,1,0]}[o.gravityDirection]||[0,0,-1]));
 if(o.rotation)downVector.applyQuaternion(new Quaternion().setFromEuler(new Euler(...o.rotation.map(x=>x*deg))).invert());
 if(o.pose==='hands'){downVector.x*=-1;downVector.z*=-1}
 state.gravityVector=downVector.toArray();
 state.pressureOff=o.pressureOff===true;
 state.dent=o.dent;
 const sample=geometry(b,state),v=sample.v;
 // Tummy depth redistributes soft volume in the flanks, but the fitting plane
 // at the waist is a separate constraint. Recover its actual mesh width by a
 // smooth lateral correction only around that plane, before pose and contact.
 if(state.params.tummy){
   const reference={...state,contact:'none',dent:null,params:{...state.params,tummy:0}};
   const key=JSON.stringify(reference),units=[1,1,1];
   if(b.waistRef?.key!==key){
     b.waistRef={key,width:section(b,geometry(b,reference).v,units,355,0)};
   }
   const width=section(b,v,units,355,0);
   const ratio=width>1e-6?b.waistRef.width/width-1:0;
   for(let i=0;i<b.n;i++){
     if(b.f.limb[i]>.47)continue;
     const r=b.f.r[i];
     const amount=ratio*smooth(r,307,347)*smooth(r,422,365);
     v[3*i]*=1+amount;
   }
 }
 const anchors={lumbar:centre(b,v,414),head:centre(b,v,149)},warnings=[];
 for(const side of ['L','R']){
   const s=dirs[side];
   if(!sample.over)fingers(b,v,s,o.hands?.[side],o.digits?.[side]);
   for(const arm of [false,true]){
     const joint=(arm?'hand':'foot')+side;
     const c=makeChain(b,v,s,arm);
     const [a,e,f]=c;
     let next=null;
     const dest=o.joints?.[joint];
     if(dest&&Array.isArray(dest)&&dest.length===3&&dest.every(Number.isFinite)){
       const pole=new Vector3(s*.23,arm?.45:-1,arm?-1:0);
       const goal=bindGoal(o,joint,anchors.lumbar,dest);
       // Only new protected edits carry a bend plane. Old scenes keep their
       // previous geometry until the user actually drags this limb.
       const hint=o.joints['pole_'+joint];
       next=Array.isArray(hint)&&hint.length===3&&hint.every(Number.isFinite)
         ?solveLimited(c,goal,new Vector3(...hint),arm):solve(c,goal,pole);
       if(next[2].distanceTo(goal)>.002)warnings.push(joint);
     }else if(o.pose==='reach'&&arm&&s<0){
       next=solve(c,new Vector3(a.x,-.42,1.216),new Vector3(-.26,.1,-1));
     }else if(o.pose==='cross'&&arm){
       next=solve(c,new Vector3(-s*.048,-.218,a.z-.196+s*.055),new Vector3(s*.82,-.26,-1));
     }else if(o.pose==='stair'&&!arm&&s<0){
       next=solve(c,new Vector3(a.x,-.36,f.z+.22),new Vector3(-.25,-1,0));
     }else if(o.pose==='step'&&!arm){
       next=solve(c,f.clone().add(new Vector3(0,s*.175,.058)),new Vector3(0,-1,0));
     }else if(o.pose==='sit'){
       if(!arm){
         const thigh=e.distanceTo(a),lower=f.distanceTo(e);
         const drop=-.008;
         const knee=a.clone().add(new Vector3(0,-Math.sqrt(Math.max(.0001,thigh*thigh-drop*drop)),drop));
         next=[a,knee,knee.clone().add(new Vector3(0,0,-lower))];
       }else{
         next=solve(c,new Vector3(s*.194,-.225,.969),new Vector3(.26*s,1,-1));
       }
     }
     if(targets[joint]&&!movesAnchor(o,arm,side)){
       const target=new Vector3(...targets[joint]),prior=next||c;
       if(prior[2].distanceTo(target)>1e-5){
         const pole=prior[1].clone().sub(a);
         if(pole.length()<1e-3)pole.set(.22*s,arm?.5:-1,arm?-1:0);
         next=solve(c,target,pole);
         if(next[2].distanceTo(target)>.002)warnings.push(joint);
       }
     }
     if(next)deform(b,v,c,next,s,arm);
     const [p0,p1,p2]=next||c;
     anchors[(arm?'shoulder':'hip')+side]=p0;
     anchors[(arm?'elbow':'knee')+side]=p1;
     anchors[joint]=p2;
   }
 }
 const h=o.joints?.head;
 if(h?.length===3&&h.every(Number.isFinite)){
   const turn=h[0]*deg,tilt=h[1]*deg;
   const pivot=o.joints.anchor_head?anchors.head:new Vector3(0,-.028,1.435);
   for(let i=0;i<b.N;i++){
     const w=b.f.head[i],k=i*3;
     if(!w)continue;
     const x=v[k]-pivot.x,y=v[k+1]-pivot.y,z=v[k+2]-pivot.z;
     const q=y*Math.cos(tilt*w)-z*Math.sin(tilt*w);
     v[k]=pivot.x+x*Math.cos(turn*w)-q*Math.sin(turn*w);
     v[k+1]=pivot.y+x*Math.sin(turn*w)+q*Math.cos(turn*w);
     v[k+2]=pivot.z+y*Math.sin(tilt*w)+z*Math.cos(tilt*w);
   }
 }
 // Apply the authored angles to the solved rest pose. Pinned tips have the
 // final say on location, but still allow rotation about the anchor itself.
 rotateTorso(b,sample,anchors,o);
 for(const side of ['L','R'])for(const arm of [false,true]){
   const joint=(arm?'hand':'foot')+side;
   const chain=rotateLimb(b,sample,anchors,o,arm,side);
   if(targets[joint]&&movesAnchor(o,arm,side)){
     const [a,e,f]=chain,target=new Vector3(...targets[joint]);
     if(f.distanceTo(target)>1e-5){
       const next=solve(chain,target,e.clone().sub(a));
       deform(b,v,chain,next,dirs[side],arm);
       anchors[(arm?'elbow':'knee')+side]=next[1];
       anchors[joint]=next[2];
       if(next[2].distanceTo(target)>.002&&!warnings.includes(joint))warnings.push(joint);
     }
   }
   rotateEnd(b,sample,anchors,o,arm,side);
 }
 const down=o.pose==='sit'?-.3589:o.pose==='step'?.018:0;
 if(down){
   for(let j=2;j<v.length;j+=3)v[j]+=down;
   for(const p of Object.values(anchors))p.z+=down;
   if(sample.contact)sample.contact.center[2]+=down;
 }
 sample.joints=anchors;
 sample.warnings=warnings;
 sample.down=down;
 return sample;
}
export function dimensions(b,v,scale){
 const line=(r,a,arm)=>section(b,v,scale,r,a,arm);
 let low=Infinity,high=-Infinity;
 for(let j=2;j<v.length;j+=3){low=Math.min(low,v[j]);high=Math.max(high,v[j])}
 return {height:(high-low)*scale[2],waist:line(355,0),depth:line(410,1),hips:line(504,0),chest:line(277,0),
   chestDepth:line(277,1),shoulders:line(215,0,true)};
}
function section(b,v,scale,r,a,arm=false){
   let lo=Infinity,hi=-Infinity;
   for(let t=0;t<b.body.length;t+=3){
     const tri=b.body;
     for(let q=0;q<3;q++){
       const i=tri[t+q],j=tri[t+(q+1)%3];
       if(!arm&&(b.f.limb[i]>.47||b.f.limb[j]>.47))continue;
       const x=b.f.r[i],y=b.f.r[j];
       if((x<r)===(y<r))continue;
       const l=v[i*3+a]+(v[j*3+a]-v[i*3+a])*(r-x)/(y-x);
       lo=Math.min(lo,l); hi=Math.max(hi,l);
     }
   }
   return Number.isFinite(hi-lo)?(hi-lo)*scale[a]:0;
 };
