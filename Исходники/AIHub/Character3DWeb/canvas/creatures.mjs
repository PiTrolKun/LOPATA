import * as T from 'three';
import {viewport,cursor} from './camera.mjs';
import {assemble,inspectSurface,auditBudget} from './topology.mjs';
function fail(ru,en){throw Error(globalThis.document?.documentElement?.lang==='ru'?ru:en)}
const triple=v=>Array.isArray(v)&&v.length===3&&v.every(x=>Number.isFinite(x)&&Math.abs(x)<10000);
function hierarchy(rig){
 const nodes=new Map();
 if(!Array.isArray(rig.bones)||!rig.bones.length||rig.bones.length>48)
   fail('В модели должно быть от 1 до 48 суставов.','Expected 1 to 48 joints.');
 for(const bone of rig.bones){
   if(!bone.id||typeof bone.id!=='string'||nodes.has(bone.id)||!triple(bone.point)||!triple(bone.rotation)||
     (!bone.parent)!==(nodes.size===0)||!['center','left','right'].includes(bone.side??'center'))
     fail('У сустава неверный центр, поворот или код.','Invalid joint position, rotation or code.');
   nodes.set(bone.id,{bone,index:nodes.size,rest:new T.Vector3(...bone.point)});
 }
 function solve(node){
   if(node.world)return;
   if(node.busy)fail('Цикл в цепочке суставов.','Joint cycle detected.');
   node.busy=true;
   const {bone,rest}=node,world=new T.Matrix4();
   const parent=nodes.get(bone.parent);
   if(bone.parent&&!parent)fail('Потерян родитель сустава.','Missing parent joint.');
   if(parent){solve(parent);world.copy(parent.world);node.parent=parent}
   const [x,y,z]=bone.rotation.map(T.MathUtils.degToRad);
   world.multiply(new T.Matrix4().makeTranslation(rest.x,rest.y,rest.z))
    .multiply(new T.Matrix4().makeRotationFromEuler(new T.Euler(x,y,z,'XYZ')))
    .multiply(new T.Matrix4().makeTranslation(-rest.x,-rest.y,-rest.z));
   node.world=world;node.point=rest.clone().applyMatrix4(world);
   node.start=parent?.rest??rest;
   node.axis=rest.clone().sub(node.start);
   node.den=Math.max(node.axis.lengthSq(),1e-10);
 }
 for(const node of nodes.values())solve(node);
 return nodes
}
export function cloneSource(src){
 const copy=src.clone(true);
 copy.traverse(node=>{if(node.isMesh){node.geometry=node.geometry.clone();node.material=node.material.clone()}});
 return copy;
}
// The GLB is immutable. Every edit starts from its bind vertices; deformations
// use inverse bind centres expressed in the object's original Z-up space.
export function creature(g,obj){
 const rig=obj.rig,parts=[],bound=new T.Box3();
 if(rig&&rig.asset!==obj.asset)fail('Сетка изменилась. Требуется новая привязка.','The mesh changed. Bind it again.');
 const hierarchyMap=rig?hierarchy(rig):new Map();
 const list=Array.from(hierarchyMap.values());
 const strokes=rig?.strokes||[];
 if(!Array.isArray(strokes)||strokes.length>512)fail('Не более 512 штрихов на сетку.','At most 512 weight strokes per mesh.');
 let unbound=0,degenerate=0,open=0,nonmanifold=0,foreign=0;
 const diagnostics={};g.updateMatrixWorld(true);
 assemble(g,obj);
 const budget=auditBudget(),topology=JSON.stringify([obj.asset,rig?.joins??[]]);
 g.traverse(mesh=>{
   if(!mesh.isMesh)return;
   const part=mesh.userData.part,geo=mesh.geometry,position=geo.attributes.position;
   const n=position.count,rest=new Float32Array(n*3);
   const name=mesh.userData.partName||mesh.name;
   const local=mesh.matrixWorld.clone(),inverse=local.clone().invert();
   const box=new T.Box3(),p=new T.Vector3(),a=new T.Vector3(),b=new T.Vector3(),c=new T.Vector3();
   for(let i=0;i<n;i++){
     p.fromBufferAttribute(position,i).applyMatrix4(local);
     p.toArray(rest,i*3);box.expandByPoint(p);
   }
   bound.union(box);
   const info={id:part,name,count:n,min:box.min.toArray(),max:box.max.toArray(),seam:mesh.userData.seam};
   parts.push(info);
   mesh.userData.bindingKey=topology+'#'+part;
   if(obj.inspectTopology){
     const {rim,...audit}=inspectSurface(rest,geo.index.array,budget);
     info.audit=audit;
   }
   if(!rig){unbound+=n;return}
   const edges=new Map(),indices=geo.index.array;
   for(let j=0;j<indices.length;j+=3){
     a.fromArray(rest,indices[j]*3);b.fromArray(rest,indices[j+1]*3);c.fromArray(rest,indices[j+2]*3);
     if(b.sub(a).cross(c.sub(a)).lengthSq()<1e-20)degenerate++;
     for(let q=0;q<3;q++){
       const u=indices[j+q],v=indices[j+(q+1)%3];
       const key=Math.min(u,v)*n+Math.max(u,v);
       edges.set(key,(edges.get(key)??0)+1);
     }
   }
   for(const touches of edges.values())if(touches===1)open++;else if(touches>2)nonmanifold++;
   const rigid=hierarchyMap.get(rig.parts?.[part]),k=list.length;
   if(rig.parts?.[part]&&!rigid)fail('Неверная жёсткая привязка.','Invalid rigid binding.');
   // Automatic starting weights use inverse distance to each rest segment.
   // Keep the nearest four influences; mirrored parts can be repainted separately.
   const w=new Float32Array(n*k);
   const epsilon=Math.max(1e-9,box.getSize(new T.Vector3()).lengthSq()*.0007);
   const delta=new T.Vector3();
   for(let i=0;i<n;i++){
     const off=i*k;
     if(rigid){w[off+rigid.index]=1;continue}
     p.fromArray(rest,3*i);
     let used=0,total=0;
     for(const node of list){
       const {start,axis,den,index}=node;
       delta.copy(p).sub(start);
       const t=Math.max(0,Math.min(1,delta.dot(axis)/den));
       const d=delta.addScaledVector(axis,-t).lengthSq()+epsilon;
       const amount=(node.parent?1:.8)/(d*d);
       if(used===4){
         let low=-1;
         for(let j=0;j<index;j++)if(w[off+j]>0&&(low<0||w[off+j]<w[off+low]))low=j;
         if(amount<=w[off+low])continue;
         total-=w[off+low];w[off+low]=0;
       }else used++;
       w[off+index]=amount;total+=amount;
     }
     if(total>0)for(let j=0;j<k;j++)w[off+j]/=total;
   }
   mesh.userData.weights=w;mesh.userData.rest=rest;
   if(!rigid){
     for(const brush of strokes){
       if(brush.part!==part)continue;
       const node=hierarchyMap.get(brush.bone);
       if(!node||!triple(brush.center)||!Number.isFinite(brush.radius)||brush.radius<=0||!Number.isFinite(brush.strength))
         fail('Проверьте параметры кисти привязки.','Invalid binding stroke.');
       const {index}=node;
       const locked=new Set((brush.locks||[]).map(id=>hierarchyMap.get(id)?.index));
       if(locked.has(index))continue;
       const center=new T.Vector3(...brush.center);
       const sums=brush.mode==='smooth'?new Float32Array(n):null;
       const counts=sums?new Uint16Array(n):null;
       if(sums)for(let t=0;t<indices.length;t+=3)for(let q=0;q<3;q++){
         const u=indices[t+q],v=indices[t+(q+1)%3];
         counts[u]++;counts[v]++;
         sums[u]+=w[v*k+index];sums[v]+=w[u*k+index];
       }
       for(let i=0;i<n;i++){
         const q=p.fromArray(rest,i*3).distanceToSquared(center)/(brush.radius*brush.radius);
         if(q>=1)continue;
         const off=i*k,weight=w[off+index],falloff=(1-q)**2*Math.max(0,Math.min(1,brush.strength));
         let other=0,replace=-1;
         for(let j=0;j<k;j++)if(j!==index&&!locked.has(j)){
           other+=w[off+j];if(replace<0)replace=j;
         }
         if(replace<0)continue;
         const available=weight+other;
         let target=sums?(counts[i]?sums[i]/counts[i]:weight):brush.mode==='remove'?0:available;
         const next=weight+(Math.min(available,target)-weight)*falloff;
         w[off+index]=next;
         if(other>1e-8){
           for(let j=0;j<k;j++)if(j!==index&&!locked.has(j))w[off+j]*=(available-next)/other;
         }else w[off+replace]=available-next;
       }
     }
   }
   const result=new T.Vector3(),sample=new T.Vector3();
   let wrong=0;
   for(let i=0;i<n;i++){
     p.fromArray(rest,i*3);result.set(0,0,0);
     let total=0,strongest=0;
     for(let j=0;j<k;j++){
       const amount=w[i*k+j];
       if(!amount)continue;
       if(amount>w[i*k+strongest])strongest=j;
       result.addScaledVector(sample.copy(p).applyMatrix4(list[j].world),amount);
       total+=amount;
     }
     const driver=list[strongest],partner=hierarchyMap.get(driver.bone.partner);
     if(partner&&w[i*k+strongest]>.5&&p.distanceToSquared(partner.rest)*1.5<p.distanceToSquared(driver.rest))wrong++;
     if(total<=1e-6){unbound++;result.copy(p)}
     else{
       result.divideScalar(total);
       for(let j=0;j<k;j++)w[i*k+j]/=total;
     }
     result.applyMatrix4(inverse);
     position.setXYZ(i,result.x,result.y,result.z);
   }
   foreign+=wrong;info.foreign=wrong;
   if(obj.inspectTopology){
     const posed=new Float32Array(rest.length);
     for(let i=0;i<n;i++)p.fromBufferAttribute(position,i).applyMatrix4(local).toArray(posed,i*3);
     const {rim,...audit}=inspectSurface(posed,indices,budget);
     info.posed=audit;
   }
   position.needsUpdate=true;
   geo.computeVertexNormals();geo.computeBoundingBox();geo.computeBoundingSphere();
 });
 const active=new Set(parts.map(p=>p.id));
 if(strokes.some(s=>!active.has(s.part))||Object.keys(rig?.parts??{}).some(p=>!active.has(Number(p))))
   fail('Часть сетки изменилась. Проверьте её привязку.','Mesh parts changed. Check the binding.');
 const joints=list.map(node=>({id:node.bone.id,parent:node.bone.parent,side:node.bone.side,point:node.point}));
 g.userData.rig={joints,bounds:{min:bound.min.toArray(),max:bound.max.toArray()},parts,
   diagnostics:{unbound,degenerate,open,nonmanifold,foreign}};
}

export function rigPicker(ctx,done){
 let session=null;
 function stop(){
   session?.abort();session=null;
   delete ctx.cfg.rigView;ctx.invalidate();
 }
 function start(id,bone,options,callback){
   stop();
   if(!options)return;
   const g=ctx.groups.get(id);if(!g?.userData.rig)return;
   const {canvas,cfg}=ctx;
   cfg.rigView={id,bone,show:options.show};
   ctx.invalidate();
   if(!callback||!options.mode)return;
   session=new AbortController();
   const ray=new T.Raycaster(),samples=[];
   function sample(e){
     const r=viewport(canvas,e.clientX,e.clientY,cfg.views);
     ray.setFromCamera(cursor(r,e.clientX,e.clientY),ctx.camera(r));
     const hit=ray.intersectObject(g,true)[0];if(!hit)return false;
     const {object,face,point}=hit;
     const center=g.worldToLocal(point.clone());
     const data=object.userData;
     if(data.rest){
       const [a,b,c]=[face.a,face.b,face.c].map(i=>new T.Vector3().fromBufferAttribute(object.geometry.attributes.position,i));
       const bary=T.Triangle.getBarycoord(object.worldToLocal(point.clone()),a,b,c,new T.Vector3());
       if(bary)center.set(0,0,0).addScaledVector(a.fromArray(data.rest,3*face.a),bary.x)
         .addScaledVector(b.fromArray(data.rest,3*face.b),bary.y).addScaledVector(c.fromArray(data.rest,3*face.c),bary.z);
     }
     if(samples.length&&center.distanceTo(new T.Vector3(...samples.at(-1).center))<options.radius*.27)return false;
     samples.push({part:data.part,bone,center:center.toArray(),...options});return true;
   }
   let pointer;
   const listen=(name,fn)=>canvas.addEventListener(name,fn,{capture:true,signal:session.signal});
   listen('pointerdown',e=>{
     if(e.button!==0)return;
     e.preventDefault();e.stopImmediatePropagation();
     if(!sample(e))return;
     pointer=e.pointerId;canvas.setPointerCapture(pointer);
   });
   listen('pointermove',e=>{
     if(pointer!==e.pointerId||samples.length>=48||options.mode==='point'||options.mode==='part')return;
     e.stopImmediatePropagation();sample(e)
   });
   listen('pointerup',e=>{
     if(pointer!==e.pointerId)return;
     e.stopImmediatePropagation();
     stop();callback(samples)
   });
   listen('pointercancel',stop)
 }
 return {start,stop}
}
