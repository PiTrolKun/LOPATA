import * as T from 'three';

const joints=['handR','handL','footR','footL'];
const xyz=p=>Array.isArray(p)&&p.length===3&&p.every(Number.isFinite);
function surfaces(group){
 const list=[];
 group.traverse(o=>{if(o.isMesh&&o.visible&&o.name!=='hair')list.push(o)});
 return list;
}
function triangleOf(node,face,tri){
 const {position:p}=node.geometry.attributes;
 if(!face?.every(i=>Number.isSafeInteger(i)&&i>=0&&i<p.count)||face.length!==3)return false;
 tri.a.fromBufferAttribute(p,face[0]).applyMatrix4(node.matrixWorld);
 tri.b.fromBufferAttribute(p,face[1]).applyMatrix4(node.matrixWorld);
 tri.c.fromBufferAttribute(p,face[2]).applyMatrix4(node.matrixWorld);
 return true;
}
function frame(t){
 const normal=t.getNormal(new T.Vector3()),u=t.b.clone().sub(t.a).normalize();
 return [u,normal.clone().cross(u),normal];
}
function nearest(body,groups,id,joint,point,targetId){
 let best=Infinity,record=null;
 const tri=new T.Triangle(),p=new T.Vector3(),bar=new T.Vector3();
 const arm=joint.startsWith('hand'),sign=joint.endsWith('L')?1:-1;
 for(const [key,g] of groups){
   if(!g.visible||targetId&&targetId!==key)continue;
   g.updateMatrixWorld(true);
   const parts=surfaces(g);
   for(const [ordinal,node] of parts.entries()){
     const geo=node.geometry,indices=geo.index?.array;
     if(!indices||key===id&&!node.userData.body&&!node.userData.site)continue;
     const f=[0,0,0];
     for(let i=0;i<indices.length;i+=3){
       f[0]=indices[i];f[1]=indices[i+1];f[2]=indices[i+2];
       if(key===id&&node.userData.body){
         const u=node.userData.body[f[0]];
         if(arm?body.f.limb[u]>.12:body.f.r[u]>490&&body.a.base[3*u]*sign>0)continue;
       }
       if(!triangleOf(node,f,tri))continue;
       tri.closestPointToPoint(point,p);
       const d=p.distanceToSquared(point);
       if(d>=best||!Number.isFinite(d)||!tri.getBarycoord(p,bar))continue;
       best=d;
       const diff=point.clone().sub(p);
       record={kind:'surface',target:key,mesh:ordinal,name:node.name,face:f.slice(),bindingKey:node.userData.bindingKey,
         bary:bar.toArray(),offset:frame(tri).map(axis=>diff.dot(axis)),point:point.toArray()};
     }
   }
 }
 if(!record)throw Error('No matching surface');
 return record;
}
export function attach(body,data,groups,id,joint,kind,targetId){
 const owner=groups.get(id),anchor=owner?.userData.result?.joints[joint];
 if(!joints.includes(joint)||!anchor)throw Error('No joint');
 const p=owner.localToWorld(anchor.clone());
 const scene=structuredClone(data),actor=scene.objects.find(o=>o.id===id);
 actor.pins??={};
 if(kind==='world')actor.pins[joint]={kind,point:p.toArray()};
 else if(kind==='surface')actor.pins[joint]=nearest(body,groups,id,joint,p,targetId);
 else if(kind==='release')delete actor.pins[joint];
 else throw Error('Pin mode');
 return {scene,binding:actor.pins[joint]??null};
}
function anchor(b,groups,warnings,joint){
 if(!xyz(b.point))throw Error('Invalid pin point');
 if(b.kind==='surface'){
   const part=groups.get(b.target);
   const node=part&&part.visible?surfaces(part)[b.mesh]:null;
   const tri=new T.Triangle();
   const unchanged=b.bindingKey?b.bindingKey===node?.userData.bindingKey:!part?.userData.rig?.parts?.some(p=>p.seam);
   if(unchanged&&node?.isMesh&&node.name===b.name&&Array.isArray(b.face)&&xyz(b.bary)&&xyz(b.offset)&&triangleOf(node,b.face,tri)&&tri.getArea()>1e-10){
     const p=new T.Vector3().addScaledVector(tri.a,b.bary[0]).addScaledVector(tri.b,b.bary[1]).addScaledVector(tri.c,b.bary[2]);
     const axes=frame(tri);
     for(let i=0;i<3;i++)p.addScaledVector(axes[i],b.offset[i]);
     return p;
   }
   warnings.push(joint);
 }
 return new T.Vector3(...b.point);
}
// Compute all targets from the same unpinned pass. Never use a previous solved
// pose as input. Mutual references therefore have a deterministic fallback.
export function pinnedTargets(o,groups){
 const root=groups.get(o.id),warnings=[],targets={};
 for(const [joint,b] of Object.entries(o.pins??{})){
   if(!joints.includes(joint)||!b)throw Error('Invalid pinned joint');
   const p=anchor(b,groups,warnings,joint);
   const q=root.worldToLocal(p);
   q.z-=root.userData.result.down;
   targets[joint]=q.toArray();
 }
 return {targets,warnings};
}
