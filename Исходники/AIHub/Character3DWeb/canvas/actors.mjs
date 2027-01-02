import {compress} from './contactScene.mjs';
import {hair} from './hair.mjs';
import {tintLips} from './lips.mjs';
import {uniform,jacket} from './tailor.mjs';
import {openKit} from './base-kit.mjs';
import {previewMask} from './part-mask.mjs';
import {garmentSupports} from './clothContact.mjs';
import {drape,fabricSettings} from './fabric.mjs';
import {skirt} from './skirt.mjs';
import * as T from 'three';
import {fields} from './engine.mjs';
import {regionAt,validColor,garment} from './schema.mjs';
import {shape,dimensions} from './posture.mjs';
import {applySculpt} from './sculpt.mjs';
import packed from './adult.json' with {type:'json'};

export const loadBody=()=>fields('adult',packed.body,packed.fields);
export const material=(color,roughness=.68,metalness=0)=>
 new T.MeshStandardMaterial({color:validColor(color),roughness,metalness,side:T.DoubleSide});
export function disposeObject(o){
 const garbage=new Set();
 o.traverse(child=>{
   if(child.geometry)garbage.add(child.geometry);
   if(child.material)for(const m of [].concat(child.material))garbage.add(m);
 });
 garbage.forEach(item=>item.dispose());
 o.removeFromParent();
}
export function mesh(root,name,geo,mat,position=[0,0,0]){
 const obj=new T.Mesh(geo,mat);
 obj.name=name;
 obj.position.fromArray(position);
 root.add(obj);
 return obj;
}
function makeGroups(geo,buckets){
 const indices=[];
 for(let id=0;id<buckets.length;id++){
   if(!buckets[id].length)continue;
   geo.addGroup(indices.length,buckets[id].length,id);
   for(const j of buckets[id])indices.push(j);
 }
 geo.setIndex(indices);
}
function surface(position,buckets){
 const geo=new T.BufferGeometry();
 geo.setAttribute('position',new T.BufferAttribute(position,3));
 makeGroups(geo,buckets);
 geo.computeVertexNormals();
 geo.computeBoundingBox();
 geo.computeBoundingSphere();
 return geo;
}
function coat(b,v,body,gar,g,o,supports){
 const settings=fabricSettings(gar.fabric);
 const pattern=jacket(b,gar,settings,o.pose);
 const {positions,fabric}=drape(b,v,body.attributes.normal.array,pattern,o,gar,settings,supports);
 g.userData.fabric=fabric;
 const part=mesh(g,'jacket',surface(positions,pattern.buckets),[material(gar.jacketColor),material(gar.trim),material('#e9cc85'),material('#263648')]);
 part.userData.body=pattern.source;
}
export function actor(b,o,g,targets,items=[]){
 const result=shape(b,o,targets);
 const mask=applySculpt(b,result.v,o.sculpt,o);
 if(items.length)compress(b,result.v,g,o,items);
 const gar={...garment,...o.clothes};
 const pattern=o.clothes?.cut==='open'?openKit(b,o.kind):uniform(b,gar),{slots,buckets}=pattern;
 const val={base:o.color,ruby:gar.hair,brow:gar.hair,cloth:gar.top,pants:gar.bottom,binding:gar.trim,zip:gar.trim,shoe:'#202d39',panelSoft:'#26516a'};
 const geo=surface(pattern.fit(result.v),buckets);
 const mats=slots.map((s,i)=>material(validColor(val[s],'#'+b.raw.palette[i]),s==='ruby'?.45:s==='base'?.73:.62,s==='binding'||s==='zip'?.37:0));
 tintLips(b,geo,slots,mats);
 const skin=mesh(g,'body',geo,mats);
 skin.userData.body=pattern.source;
 if(o.partPreview)previewMask(b,skin,o.partPreview);
 if(gar.hairVisible!==false)hair(b,result.v,gar.hairGravity===false?{...o,gravity:false}:o,g);
 const supports=gar.jacket||gar.skirt?.visible?garmentSupports(g,o,result,items):[];
 if(gar.jacket)coat(b,result.v,geo,gar,g,o,supports);
 if(gar.skirt?.visible){
   const {positions,buckets,fabric}=skirt(b,result,o,gar,supports);
   (g.userData.fabric??={}).skirt=fabric;
   mesh(g,'skirt',surface(positions,buckets),[material(gar.skirt.color||'#647597'),material(gar.trim)]);
 }
 if(result.contact?.imprint)g.userData.imprint=result.contact.imprint;
 if(result.contact&&!o.hideProbe){
   const {center,radius}=result.contact;
   const ball=mesh(g,'support',new T.SphereGeometry(radius,40,28),material('#44c8ba',.4,.15),center);
   ball.userData.site=true;
 }
 Object.assign(g.userData,{skin,result,mask});
}
export function bounds(g){
 const box=new T.Box3();
 g.updateMatrixWorld(true);
 g.traverse(o=>{
   if(!o.isMesh||o.userData.helper)return;
   if(!o.geometry.boundingBox)o.geometry.computeBoundingBox();
   box.union(o.geometry.boundingBox.clone().applyMatrix4(o.matrixWorld));
 });
 return box;
}
export function measureObject(b,g){
 if(!g)return {};
 const d=g.userData;
 if(d.result)return d.measures??=dimensions(b,d.result.v,g.scale.toArray());
 const size=bounds(g).getSize(new T.Vector3());
 return {height:size.z,waist:size.x,depth:size.y,hips:size.x,chest:size.x,shoulders:size.x};
}
export function applyTransform(group,o){
 group.position.fromArray(o.position);
 group.rotation.set(...o.rotation.map(t=>t*Math.PI/180));
 group.scale.fromArray(o.scale);
 group.visible=o.visible!==false;
 group.userData.id=o.id;
 group.updateMatrixWorld(true);
 delete group.userData.measures;
}
export function regionBounds(b,g,region){
 if(!g?.userData.skin)return g?bounds(g):null;
 const box=new T.Box3();
 const v=g.userData.result.v;
 const p=new T.Vector3();
 for(let i=0;i<b.N;i++){
   if(regionAt(b,i)===region)box.expandByPoint(p.fromArray(v,i*3));
 }
 return box.isEmpty()?bounds(g):box.applyMatrix4(g.matrixWorld);
}
