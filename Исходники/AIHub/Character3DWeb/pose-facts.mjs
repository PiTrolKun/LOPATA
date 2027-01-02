// Only send facts about the framed actor. Never infer a visible face from a visible head.
function actor(scene){
 const people=scene.objects.filter(o=>o.visible!==false&&(o.kind==='male'||o.kind==='female'));
 return people.length===1?people[0]:null;
}

const delta=(a,b)=>a.map((v,i)=>v-b[i]);
const dot=(a,b)=>a.reduce((s,v,i)=>s+v*b[i],0);
const unit=a=>{const n=Math.hypot(...a);return n>1e-8?a.map(v=>v/n):[0,0,0]};
function facing(left,right,lumbar,pelvis,eye){
 // The hip order on screen reverses in a handstand. Use the pelvis plane in
 // camera space instead. Leave oblique and overhead views undecided.
 const lateral=unit(delta(left,right)),[x,y,z]=lateral,[u,v,w]=unit(delta(lumbar,pelvis));
 const normal=unit([y*w-z*v,z*u-x*w,x*v-y*u]);
 const direction=dot(normal,eye);
 if(Math.abs(direction)>.82)return direction>0?'front':'rear';
 return Math.abs(dot(lateral,eye))>.88?'side':'unknown';
}

function thighAt(hip,knee,y){
 const t=(y-hip[1])/(knee[1]-hip[1]);
 return t>=0&&t<=1?hip[0]+t*(knee[0]-hip[0]):NaN;
}

export function projectedPoseFacts(scene,pose){
 const person=actor(scene);
 if(!person)return;
 const m=pose.camera.worldToView;
 if(m.length!==16||!m.every(Number.isFinite))return;
 const points=new Map();
 for(const j of pose.joints){
   if(j.objectId!==person.id)continue;
   if(j.world.length!==3||j.pixel.length!==2||!j.world.every(Number.isFinite)||!j.pixel.every(Number.isFinite))return;
   const [x,y,z]=j.world;
   const view=[0,1,2].map(i=>m[i]*x+m[i+4]*y+m[i+8]*z+m[i+12]);
   points.set(j.id,{...j,view});
 }
 const [hips,waist,l,r,kl,kr,head,spine,sl,sr]=
   ['pelvis','lumbar','hipL','hipR','kneeL','kneeR','head','spine','shoulderL','shoulderR'].map(id=>points.get(id));
 if(!hips||!waist||!l||!r||!kl||!kr||!head||!spine||!sl||!sr||hips.outside)return;
 const eye=scene.camera.projection==='perspective'?unit(hips.view.map(v=>-v)):[0,0,1];
 const [x,y]=head.pixel,a=thighAt(l.pixel,kl.pixel,y),b=thighAt(r.pixel,kr.pixel,y);
 const tolerance=Math.hypot(...delta(l.view,r.view))*.15;
 return {
   view:facing(l.view,r.view,waist.view,hips.view,eye),
   headBetween:x>Math.min(a,b)&&x<Math.max(a,b),
   headBehind:head.view[2]<hips.view[2]-tolerance,
   headVisible:head.visible===true&&!head.outside&&!head.occluded,
   inverted:y>hips.pixel[1]&&y>spine.pixel[1],
   torsoHidden:[spine,sl,sr].every(j=>j.occluded===true)&&spine.view[2]<hips.view[2]-tolerance
 };
}

export function poseFacts(ctx,result,width,height){
 try{
   const p=ctx.project;
   if(ctx.pending||p.revision!==result.revision||p.branch!==result.branch||
      !actor(p.scene)||!(width>0&&height>0))return;
   return projectedPoseFacts(p.scene,ctx.view.pose(width,height));
 }catch{
   // A previous drawing can still be regenerated from its stored input images.
   return undefined;
 }
}
