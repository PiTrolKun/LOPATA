import {sweep,guardLimb} from './contactScene.mjs';
import {limbDrag} from './obstacles.mjs';
import * as T from 'three';
import {viewport,cursor,orbit,shifted,zoomed,deltaAt} from './camera.mjs';
import {clamp,rotateJoint,setIKTarget,setHeadAngles} from './posture.mjs';
import {poseLayout,pickPose,turnGesture} from './poseRings.mjs';
import {isBody,isLocked,regionFor,regionAt} from './schema.mjs';
import {createStroke,poseKey} from './sculpt.mjs';

export function gestures(ctx,callbacks){
 const {canvas,b,cfg}=ctx;
 const ray=new T.Raycaster(),controller=new AbortController();
 const band=document.createElement('div'),ring=document.createElement('div');
 for(const el of [band,ring]){
   Object.assign(el.style,{pointerEvents:'none',position:'absolute',display:'none',zIndex:'3',
     background:'#4cdfff13',border:'1px solid #50d6ff',borderRadius:el===ring?'50%':'0'});
   canvas.parentElement.append(el);
 }
 const where=(x,y)=>viewport(canvas,x,y,cfg.views);
 const listen=(target,type,fn)=>target.addEventListener(type,fn,{signal:controller.signal});
 let pending=null,last=null,queue=0,motion=null;
 function hitTest(e,r,camera,all=false){
   const layers=[];
   ray.setFromCamera(cursor(r,e.clientX,e.clientY),camera);
   const hits=ray.intersectObjects([...ctx.groups.values()].filter(g=>g.visible),true);
   for(const hit of hits){
     let root=hit.object;
     while(root&&!root.userData.id)root=root.parent;
     if(!root)continue;
     if(hit.object.name==='hair'||(cfg.sculptBare&&root.userData.id===cfg.id&&hit.object!==root.userData.skin))continue;
     const region=hit.object.userData.body?regionAt(b,hit.object.userData.body[hit.face.a]):hit.object.userData.site?'tummy':root.userData.id;
     if(!all)return {id:root.userData.id,hit,region,root};
     if(!layers.some(layer=>layer.id===root.userData.id&&layer.region===region))layers.push({id:root.userData.id,region});
   }
   return all?layers:{};
 }
 function poseHit(e,r,cam){
   return pickPose(poseLayout(ctx.groups.get(cfg.id),cam,r,ctx.pose.value()),e.clientX-r.x,e.clientY-r.y);
 }
 function start(e,keyboard){
   if(pending){if(e.button===0)confirm();else cancel();return}
   canvas.focus({preventScroll:true});
   const x=e.clientX,y=e.clientY,r=where(x,y);
   const cam=ctx.camera(r),view=ctx.desc(r);
   const tool=keyboard||(e.button===1&&e.shiftKey?'pan':e.button===1||e.button===2?'orbit':cfg.tool);
   if(!keyboard&&e.button===0&&tool==='pose'){
     const hit=poseHit(e,r,cam),scene=ctx.data;
     const o=scene.objects.find(item=>item.id===cfg.id);
     if(hit&&o){
       ctx.active=r.index;callbacks.onActive?.(r.index);
       const joint=hit.point?.id??ctx.pose.value(),root=ctx.groups.get(cfg.id);
       if(hit.point)ctx.pose.select(joint);
       if(isLocked(o,'pose'))return;
       const target=root.userData.result.joints[joint].clone().applyMatrix4(root.matrixWorld);
       const pick={root,id:o.id,region:joint==='head'?'head':null};
       if(hit.ring){
         const axis=hit.ring.axis,initial=o.joints?.['rotate_'+joint]?.[axis]??0;
         const turn=turnGesture(hit.ring,x-r.x,y-r.y,initial);
         ctx.turn={joint,axis,degrees:initial};
         pending={r,x,y,tool,cam,view,scene,o,target,pick,joint,turn,axis,initial};
         ctx.invalidate(false);
       }else{
         // Dragging a tip still solves the limb. A click alone only selects.
         if(!/^(?:hand[LR]|foot[LR]|head)$/.test(joint))return;
         pending={r,x,y,tool,cam,view,scene,o,target,pick,joint};
       }
       canvas.setPointerCapture(e.pointerId);
       return;
     }
     if(ctx.pose.value())ctx.pose.select(null);
   }
   if(!keyboard&&e.button===0&&tool!=='boxSelect'){
     const choice=hitTest(e,r,cam);
     if(choice.id&&choice.id!==cfg.id||choice.region&&tool==='select'&&(choice.region!==cfg.region||cfg.listing)){
       cfg.id=choice.id;
       if(choice.hit.object.userData.body)cfg.region=choice.region;
       callbacks.onSelect?.({id:choice.id,region:cfg.region});
       ctx.invalidate();
     }
   }
   ctx.active=r.index;
   callbacks.onActive?.(r.index);
   const pick=hitTest(e,r,cam);
   const scene=ctx.data;
   const o=scene.objects.find(i=>i.id===cfg.id);
   if(!keyboard&&!pick.hit&&['select','move','pose','sculpt','scale','rotate'].includes(tool))return;
   const target=pick.hit?.point??new T.Vector3(...view.target);
   pending={keyboard,r,x,y,tool,cam,view,scene,o,target,pick,prev:{strength:cfg.strength,radius:cfg.radius},right:e.button===2};
   if(!keyboard)canvas.setPointerCapture(e.pointerId);
 }
 function move(e){
   const work=pending;
   if(!work)return;
   const {x,y,r,tool,cam,view,pick,target,scene,o}=work;
   const dx=e.clientX-x,dy=e.clientY-y;
   const scalar=(dx-dy)/152;
   if(!work.moved&&Math.hypot(dx,dy)<2)return;
      if(!work.moved && ['rotate','scale','move','select','pose','sculpt'].includes(tool)){
     // Maintain the working view through a drag. Refitting on every pixel
     // would track a translated object and cancel the visible movement.
     for(const name of cfg.views)if(name!=='camera'){
       const frame={...r,name};ctx.look(frame,ctx.desc(frame));
     }
   }
   work.moved=true;
   const d=deltaAt(cam,r,target,dx,dy);
   if(tool==='orbit'||tool==='pan'){
     ctx.look(r,tool==='orbit'?orbit(view,dx,dy):shifted(view,d.negate()));
     return;
   }
   if(tool==='radius'||tool==='strength'){
     cfg[tool]=clamp(work.prev[tool]*Math.exp(scalar),tool==='radius'?.004:.01,tool==='radius'?.75:2);
     callbacks.onBrush?.({radius:cfg.radius,strength:cfg.strength});
     cursorRing(e,r);
     return;
   }
   if(tool==='boxSelect'){
     const rect=canvas.getBoundingClientRect();
     Object.assign(band.style,{display:'block',left:Math.min(x,e.clientX)-rect.x+'px',top:Math.min(y,e.clientY)-rect.y+'px',width:Math.abs(dx)+'px',height:Math.abs(dy)+'px'});
     work.rect=band.getBoundingClientRect();
     return;
   }
   if(!o)return;
   const next=structuredClone(o),axis=['x','y','z'].indexOf(cfg.axis?.toLowerCase?.());
   if(axis>=0){
     const n=d.getComponent(axis);
     d.set(0,0,0).setComponent(axis,Math.abs(n)<.000001?scalar*.2:n);
   }
   if(tool==='select'&&isBody(o)){
     let key=cfg.region;
     if(key==='tummy'&&['front','back'].includes(r.name)&&Math.abs(dx)>Math.abs(dy))key='waist';
     if(key==='chest'&&['front','back'].includes(r.name))key='rib';
     const vertical=Math.abs(dy)>Math.abs(dx)*1.3;
     if(vertical)key=({tummy:'bellyHeight',hip:'seatHeight',chest:'chestHeight',head:'neckLength'})[key]||key;
     else if(key==='hip'&&['side','right','left'].includes(r.name))key='seat';
     if(!Object.hasOwn(o.params,key)||isLocked(o,key))return;
     const forward=['tummy','seat','chest'].includes(key);
     const local=pick.root.worldToLocal(target.clone().add(d)).sub(pick.root.worldToLocal(target.clone()));
     const step=['bellyHeight','seatHeight','chestHeight','neckLength'].includes(key)?local.z:forward?local.y*(key==='seat'?1:-1):local.x*Math.sign(pick.root.worldToLocal(target.clone()).x||1);
     next.params[key]+=step/(key==='tummy'?.03825:key==='waist'?.02465:.025);
   }else if(tool==='sculpt'){
     if(!isBody(o)||!pick.hit?.object.userData.body||isLocked(o,'sculpt'))return;
     const stroke=createStroke(pick.hit,{x,y},{x:e.clientX,y:e.clientY},d,cfg);
     if(cfg.brushScope==='pose')stroke.poseKey=poseKey(o);
     next.sculpt.push(stroke);
   }else if(tool==='pose'){
     if(isLocked(o,'pose'))return;
     if(work.turn){
       const degrees=work.turn(e.clientX-r.x,e.clientY-r.y,e.shiftKey);
       rotateJoint(next,work.joint,work.axis,degrees);
       ctx.turn.degrees=next.joints['rotate_'+work.joint][work.axis];
       if(o.collision!=='off'&&!work.guard&&/[LR]$/.test(work.joint)){
         const tip=(/^(shoulder|elbow|hand)/.test(work.joint)?'hand':'foot')+work.joint.at(-1);
         work.guard=guardLimb(b,scene,ctx.groups,o,tip);
       }
     }else if(o.kind==='cat'){
       const key=pick.hit.object.userData.joint??pick.hit.object.name.replace(/\d+$/,'');
       const joint=key==='paw'||key==='shin'||key==='leg'?pick.hit.object.parent.name:key;
       next.joints[joint]=[(o.joints?.[joint]?.[0]||0)+scalar*55,0,0];
     }else if(!isBody(o))return;
     else if(pick.region==='head'){
       const prior=o.joints?.head||[0,0,0];
       setHeadAngles(next,[prior[0]+dx*.3,prior[1]+dy*.3,0]);
     }else{
       const source=pick.hit?.object.userData.body;
       if(!work.joint&&!source)return;
       const side=source&&b.a.base[source[pick.hit.face.a]*3]>0?'L':'R';
       const key=work.joint??((['arm','shoulder','chest'].includes(pick.region)?'hand':'foot')+side);
       const {joints,down}=pick.root.userData.result;
       if(o.pins?.[key])return;
       if(!work.anchor)work.anchor=joints[key].clone().add(new T.Vector3(0,0,-down));
       const local=pick.root.worldToLocal(target.clone().add(d)).sub(pick.root.worldToLocal(target.clone()));
       const request=work.anchor.clone().add(local).toArray();
       if(o.naturalPose!==false){
         // Sweep from the last accepted pose. A chord back to mouse-down
         // would cut through the obstacle after the cursor has rounded it.
         work.solve??=limbDrag(b,scene,ctx.groups,o,key);
         work.sample=ctx.groups.get(o.id).userData.result;
         work.solve(next,request,work.sample);
       }else setIKTarget(next,key,request);
       if(o.collision!=='off'&&(work.solve||!work.guard)){
         work.limb=key;
         work.guard=guardLimb(b,scene,ctx.groups,o,key);
       }
     }
   }else if(['move','rotate','scale','select'].includes(tool)){
     const prop=tool==='scale'?'scale':tool==='rotate'?'rotation':'position';
     if(isLocked(o,prop))return;
     if(prop==='position'){
       for(const k of ['x','y','z'])if(isLocked(o,k))d[k]=0;
       work.sweep??=sweep(scene,ctx.groups,o.id);
       work.sweep(d);
     }
     next[prop]=o[prop].map((v,j)=>{
       if(isLocked(o,'xyz'[j])||axis>=0&&j!==axis)return v;
       if(prop==='position')return v+d.getComponent(j);
       if(prop==='scale')return clamp(v*Math.exp(scalar),.002,300);
       return j===(axis<0?2:axis)?v+scalar*80:v;
     });
   }else return;
   const change={...scene,objects:scene.objects.map(item=>item.id===o.id?next:item)};
   try{
     ctx.preview(change);
     if(work.guard){
       const key=work.limb;
       for(let pass=0;pass<3;pass++){
         const amount=work.guard(ctx.groups.get(o.id).userData.result.v);
         if(amount>=.9999)break;
         if(amount<=.0001||pass===2){
           if(work.turn)ctx.turn.degrees=work.accepted??work.initial;
           ctx.preview(work.change??scene);
           return;
         }
         if(work.turn){
           ctx.turn.degrees=Math.trunc((work.initial+(ctx.turn.degrees-work.initial)*amount*.992)*10)/10;
           rotateJoint(next,work.joint,work.axis,ctx.turn.degrees);
           ctx.turn.degrees=next.joints['rotate_'+work.joint][work.axis];
         }else{
           const request=new T.Vector3().fromArray(next.joints[key]);
           if(work.solve){
             const from=work.sample.joints[key].clone();from.z-=work.sample.down;
             work.solve(next,from.lerp(request,amount*.992).toArray(),work.sample);
           }else setIKTarget(next,key,work.anchor.clone().lerp(request,amount*.992).toArray());
         }
         ctx.preview(change);
       }
     }
     if(work.turn)work.accepted=ctx.turn.degrees;
     work.change=change;
   }catch(error){callbacks.onError?.(error.message)}
 }
 function flush(){
   if(queue)cancelAnimationFrame(queue);
   queue=0;
   if(motion){const e=motion;motion=null;move(e)}
 }
 function confirm(){
   flush();
   if(!pending)return;
   ctx.turn=null;
   const {change,cam,r,rect,right,moved,x,y,pick}=pending;
   pending=null;band.style.display='none';
   if(right&&!moved)callbacks.onContext?.({x,y,hits:hitTest({clientX:x,clientY:y},r,cam,true),id:pick.id??cfg.id,region:pick.region??cfg.region});
   if(rect){
     const ids=[];
     for(const [id,g] of ctx.groups)if(g.visible){
       const box=new T.Box3().setFromObject(g);
       const center=box.getCenter(new T.Vector3()).project(cam);
       const x=r.x+r.width*(center.x+1)*.5,y=r.y+r.height*(1-center.y)*.5;
       if(x>=rect.left&&x<=rect.right&&y>=rect.top&&y<=rect.bottom)ids.push(id);
     }
     if(ids.length)callbacks.onSelect?.({id:ids[0],ids,region:cfg.region});
   }
   if(change)callbacks.onCommit?.(structuredClone(change));
   ctx.invalidate();
 }
 function cancel(){
   if(queue)cancelAnimationFrame(queue);
   queue=0;motion=null;
   band.style.display=ring.style.display='none';
   if(!pending){if(cfg.tool==='pose'&&ctx.pose.value())ctx.pose.select(null);return}
   ctx.turn=null;
   const {scene,change,r,view,tool,prev}=pending;
   pending=null;
   if(change)ctx.preview(scene);
   if(tool==='orbit'||tool==='pan')ctx.look(r,view);
   if(tool==='strength'||tool==='radius'){
     Object.assign(cfg,prev);callbacks.onBrush?.(prev);
   }
   ctx.invalidate();
 }
 function cursorRing(e,r){
   const rect=canvas.getBoundingClientRect();
   const size=cfg.radius*r.height*2/ctx.desc(r).orthoHeight;
   Object.assign(ring.style,{display:'block',width:size+'px',height:size+'px',left:e.clientX-rect.x-size/2+'px',top:e.clientY-rect.y-size/2+'px'});
 }
 function begin(tool){
   if(pending)cancel();
   const rect=canvas.getBoundingClientRect();
   start(last??{clientX:rect.x+rect.width*(ctx.active+.5)/cfg.views.length,clientY:rect.y+rect.height*.5},tool);
 }
 listen(canvas,'contextmenu',e=>e.preventDefault());
 listen(canvas,'pointerdown',e=>{if(e.isPrimary){e.preventDefault();start(e)}});
 listen(canvas,'pointermove',e=>{
   last=e;
   if(cfg.tool==='pose'&&!pending){
     const r=where(e.clientX,e.clientY),hit=poseHit(e,r,ctx.camera(r));
     canvas.style.cursor=hit?.ring?'grab':hit?.point?'pointer':'default';
   }
   if(cfg.tool==='sculpt')cursorRing(e,where(e.clientX,e.clientY));else ring.style.display='none';
   if(!pending)return;
   motion=e;
   if(!queue)queue=requestAnimationFrame(flush);
 });
 listen(canvas,'pointerleave',()=>{last=null;ring.style.display='none'});
 listen(canvas,'pointercancel',cancel);
 listen(canvas,'pointerup',e=>{if(pending&&!pending.keyboard)confirm()});
 listen(window,'blur',cancel);
 listen(canvas,'wheel',e=>{
   e.preventDefault();
   const r=where(e.clientX,e.clientY);
   ctx.active=r.index;
   const factor=Math.exp(-Math.sign(e.deltaY)*.12);
   if(cfg.tool==='sculpt'&&hitTest(e,r,ctx.camera(r)).hit){
     cfg.radius=clamp(cfg.radius*factor,.004,.75);
     callbacks.onBrush?.({strength:cfg.strength,radius:cfg.radius});cursorRing(e,r);
   }else ctx.look(r,zoomed(ctx.desc(r),factor));
 });
 return {begin,confirm,cancel,dispose(){controller.abort();band.remove();ring.remove();if(queue)cancelAnimationFrame(queue)}};
}
