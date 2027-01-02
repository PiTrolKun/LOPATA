import * as T from 'three';
import {mesh,material,applyTransform} from './actors.mjs';
export const paws=['frontL','frontR','hindL','hindR'];
const V=(...xyz)=>new T.Vector3(...xyz);
const angle=(o,key)=>T.MathUtils.degToRad(o.joints?.[key]?.[0]??0);
const pad=.023;
function bodyFrame(o){
 const seated=o.pose==='sit';
 const center=V(0,0,(seated?.174:.233)+(o.trunkLift??0));
 const orientation=new T.Quaternion().setFromEuler(new T.Euler((seated?-.53:0)+angle(o,'spine'),angle(o,'roll'),angle(o,'turn'),'ZYX'));
 return {center,orientation}
}
// All four chains have an independent reach and bend pole. A world-space pin
// persists when the trunk turns. Never stretch a segment to reach a distant pin.
export function pawPose(o,id){
 if(!paws.includes(id))throw Error('Unknown paw');
 const {center,orientation}=bodyFrame(o),front=id.startsWith('front'),side=id.endsWith('L')?1:-1;
 const sit=o.pose==='sit',stepping=o.pose==='step',swing=(front?1:-1)*side;
 const start=V(side*.068,front?-.14:.143,-.009).applyQuaternion(orientation).add(center);
 const end=V(side*.068,(front?-.144:.143)+(sit?(front?-.032:-.078):0)+(stepping?-.054*swing:0),
   pad+(stepping&&swing>0?.047:0));
 const group=new T.Group();applyTransform(group,o);
 const pin=o.pawAnchors?.[id];
 if(pin){
   if(!Array.isArray(pin)||pin.length!==3||!pin.every(Number.isFinite))throw Error('Invalid paw contact');
   end.copy(group.worldToLocal(V(...pin)));end.z+=pad;
 }
 const upper=front?.114:.124,lower=front?.111:.119;
 const line=end.clone().sub(start),d=line.length();
 if(!d)line.set(0,0,-1);else line.divideScalar(d);
 const reach=T.MathUtils.clamp(d,Math.abs(upper-lower)+1e-6,upper+lower-1e-6);
 const projection=(upper*upper-lower*lower+reach*reach)/(2*reach);
 const pole=V(0,front?1:-1,0).applyQuaternion(orientation);
 pole.addScaledVector(line,-pole.dot(line));
 if(pole.lengthSq()<1e-8)pole.crossVectors(line,Math.abs(line.x)<.9?V(1,0,0):V(0,1,0));
 const knee=start.clone().addScaledVector(line,projection)
  .addScaledVector(pole.normalize(),Math.sqrt(Math.max(0,upper*upper-projection*projection)));
 end.copy(start).addScaledVector(line,reach);
 if(!pin){
   const axis=V(1,0,0).applyQuaternion(orientation);
   const shank=end.clone().sub(knee).applyAxisAngle(axis,angle(o,id)+angle(o,'knee'+id));
   knee.sub(start).applyAxisAngle(axis,angle(o,id)).add(start);end.copy(knee).add(shank);
 }
 const contact=group.localToWorld(end.clone().sub(V(0,0,pad))).toArray();
 return {start,knee,end,contact,miss:Math.abs(d-reach),pinned:!!pin}
}
export function cat(root,o){
 const fur=material(o.color),cream=material('#fbddaa'),dark=material('#382e29'),pink=material('#df867a');
 const ball=(g,name,x,y,z,sx,sy,sz,c=fur,key=g.name)=>{
   const node=mesh(g,name,new T.SphereGeometry(1,28,18),c,[x,y,z]);
   node.scale.set(sx,sy,sz);node.userData.joint=key;return node;
 };
 const pivot=(parent,name,at,x=0)=>{
   const g=new T.Group();g.name=name;g.position.fromArray(at);
   g.rotation.x=x;parent.add(g);return g;
 };
 const {center,orientation}=bodyFrame(o);
 const trunk=pivot(root,'spine',center.toArray());trunk.quaternion.copy(orientation);
 ball(trunk,'body',0,0,0,.106,.242,.112);
 ball(trunk,'belly',0,-.135,-.016,.087,.113,.11,cream);
 const neck=pivot(trunk,'neck',[0,-.146,.053],(o.pose==='sit'?.53:0)+angle(o,'neck'));
 ball(neck,'neck',0,-.028,.026,.076,.073,.068);
 const head=pivot(neck,'head',[0,-.047,.051]);head.rotation.z=angle(o,'head');
 ball(head,'head',0,-.036,.026,.108,.103,.098);
 for(const side of [-1,1]){
   const tag=side>0?'L':'R';
   const ear=pivot(head,'ear'+tag,[side*.063,-.027,.1],Math.PI/2);
   ear.rotation.z=-side*.23+angle(o,'ear'+tag);
   mesh(ear,ear.name,new T.ConeGeometry(.05,.106,4),fur,[0,.033,0]).userData.joint=ear.name;
   ball(head,'eye'+tag,side*.043,-.124,.043,.018,.016,.024,dark);
   ball(head,'glint',side*.043-.004,-.139,.05,.004,.004,.005,cream);
   ball(head,'cheek',side*.022,-.129,.003,.035,.021,.027,cream);
 }
 ball(head,'nose',0,-.149,.013,.017,.012,.013,pink);
 const segment=(parent,id,from,to,w)=>{
   const v=to.clone().sub(from);
   ball(parent,id,...v.clone().multiplyScalar(.5).toArray(),w,w*1.1,v.length()*.5+w*.59)
     .quaternion.setFromUnitVectors(V(0,0,1),v.normalize());
 };
 for(const name of paws){
   const {start,knee,end}=pawPose(o,name);
   const leg=pivot(trunk,name,start.clone().sub(center).applyQuaternion(orientation.clone().invert()).toArray());
   leg.quaternion.copy(orientation).invert();
   segment(leg,'leg',start,knee,name.startsWith('front')?.039:.05);
   const joint=pivot(leg,'knee'+name,knee.clone().sub(start).toArray());
   segment(joint,'shin',knee,end,.03);
   const paw=pivot(joint,'paw'+name,end.clone().sub(knee).toArray());
   ball(paw,'paw',0,-.011,0,.037,.054,pad,cream,joint.name);
 }
 let tail=pivot(trunk,'tail',[0,.194,0],angle(o,'tail')+(o.pose==='sit'?.47:0));
 tail.rotation.z=angle(o,'sway');
 for(let i=0;i<9;i++){
   tail=pivot(tail,'tail'+i,[0,.034,0],.08+i*.021+angle(o,'tail'+i));
   ball(tail,'tail',0,0,0,.027,.039,.027,i>6?cream:fur);
 }
}
