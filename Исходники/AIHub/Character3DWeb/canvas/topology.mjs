import * as T from 'three';
import {mesh} from './actors.mjs';
function reject(ru,en){throw Error(globalThis.document?.documentElement?.lang==='ru'?ru:en)}
const vertex=(v,i)=>new T.Vector3().fromArray(v,i*3);
const coord=(v,i)=>v[i*3]+','+v[i*3+1]+','+v[i*3+2];
// Triangles are compared by projections onto both normals and all edge products.
// Coplanar pairs also need in-plane axes. Trim incident faces slightly so the
// expected single contact at a shared boundary does not count as a crossing.
function crossing(a,b){
 const shared=a.ids.some(id=>b.ids.includes(id));
 const [ta,tb]=[a,b].map(t=>{
   const center=t.p[0].clone().add(t.p[1]).add(t.p[2]).divideScalar(3);
   const p=shared?t.p.map(v=>v.clone().lerp(center,1e-6)):t.p;
   const e=p.map((v,i)=>p[(i+1)%3].clone().sub(v));
   return {p,e,n:e[0].clone().cross(e[1]).normalize()}
 });
 const axis=new T.Vector3();
 const separate=v=>{
   if(v.lengthSq()<1e-28)return false;
   v.normalize();
   const a=ta.p.map(p=>p.dot(v)),b=tb.p.map(p=>p.dot(v));
   return Math.min(...a)>Math.max(...b)+1e-10||Math.min(...b)>Math.max(...a)+1e-10
 };
 if(separate(ta.n)||separate(tb.n))return false;
 for(const u of ta.e){
   if(separate(axis.crossVectors(ta.n,u)))return false;
   for(const v of tb.e)if(separate(axis.crossVectors(u,v)))return false;
 }
 for(const v of tb.e)if(separate(axis.crossVectors(tb.n,v)))return false;
 return true
}
function intersections(triangles,budget){
 triangles.sort((a,b)=>a.box.min.x-b.box.min.x);
 let hits=0;
 for(let i=0;i<triangles.length;i++){
   const a=triangles[i];
   for(let j=i+1;j<triangles.length;j++){
     const b=triangles[j];
     if(b.box.min.x>a.box.max.x)break;
     if(--budget.sweep<0)return null;
     if(!a.box.intersectsBox(b.box))continue;
     if(--budget.pairs<0)return null;
     if(crossing(a,b))hits++;
   }
 }
 return hits
}
export const auditBudget=()=>({sweep:3000000,pairs:95000,faces:32000});
export function inspectSurface(v,tris,budget=auditBudget()){
 const n=v.length/3,edges=new Map(),vertices=new Set(),triangles=[],rim=new Set();
 const canScan=(budget.faces-=tris.length/3)>=0;
 const a=new T.Vector3(),b=new T.Vector3(),c=new T.Vector3(),normal=new T.Vector3();
 let degenerate=0,orientation=0,nonmanifold=0,open=0,volume=0;
 for(let i=0;i<n;i++)vertices.add(coord(v,i));
 for(let j=0;j<tris.length;j+=3){
   a.fromArray(v,3*tris[j]);b.fromArray(v,3*tris[j+1]);c.fromArray(v,3*tris[j+2]);
   volume+=normal.crossVectors(b,c).dot(a)/6;
   if(normal.crossVectors(b.sub(a),c.sub(a)).lengthSq()<1e-20)degenerate++;
   else if(canScan){
     const ids=[tris[j],tris[j+1],tris[j+2]],p=ids.map(i=>vertex(v,i));
     triangles.push({ids,p,box:new T.Box3().setFromPoints(p)});
   }
   for(let q=0;q<3;q++){
     const u=tris[j+q],w=tris[j+(q+1)%3],key=Math.min(u,w)*n+Math.max(u,w);
     const edge=edges.get(key);
     if(!edge)edges.set(key,{u,w,count:1});
     else {edge.count++;if(edge.u===u)orientation++}
   }
 }
 for(const edge of edges.values()){
   if(edge.count===1){open++;rim.add(edge.u);rim.add(edge.w)}
   else if(edge.count>2)nonmanifold++;
 }
 const duplicates=n-vertices.size;
 const closed=!open&&!nonmanifold&&!degenerate&&!orientation;
 const crossings=canScan?intersections(triangles,budget):null;
 return {rim,open,degenerate,orientation,duplicates,nonmanifold,closed,crossings,inverted:closed&&volume<=0}
}
function tested(stats){
 return !stats.nonmanifold&&!stats.degenerate&&!stats.duplicates&&!stats.orientation&&stats.crossings===0
}
// Join just the matching boundary of two primitives, leaving every other vertex
// and its region untouched. Rebuilding always starts from the original GLB.
export function joinRims(va,ia,vb,ib){
 const budget=auditBudget();
 const [a,b]=[inspectSurface(va,ia,budget),inspectSurface(vb,ib,budget)];
 if(!tested(a)||!tested(b)||!a.open||a.open!==b.open||a.rim.size!==a.open||b.rim.size!==b.open)
   reject('Нужны два проверенных открытых края без дефектов.','Two tested, defect-free open boundaries are required.');
 const mapping=new Uint32Array(vb.length/3),v=Array.from(va),indices=Array.from(ia);
 const lookup=new Map([...a.rim].map(i=>[coord(va,i),i]));
 for(let i=0;i<mapping.length;i++){
   if(b.rim.has(i)){
     const match=lookup.get(coord(vb,i));
     if(match==null)reject('Вершины на стыке не совпали.','The boundary vertices do not match.');
     mapping[i]=match;
   }else{
     mapping[i]=v.length/3;v.push(vb[3*i],vb[3*i+1],vb[3*i+2]);
   }
 }
 for(const i of ib)indices.push(mapping[i]);
 const result=inspectSurface(v,indices);
 if(!tested(result)||!result.closed||result.inverted)
   reject('Объём не замкнут, есть пересечения или нарушено направление граней.','The volume is open, intersects itself or has incorrect face winding.');
 return {v:new Float32Array(v),indices:new Uint32Array(indices),seam:a.open}
}
function localPoints(part){
 const p=part.geometry.attributes.position,pts=new Float32Array(p.count*3),x=new T.Vector3();
 for(let i=0;i<p.count;i++)x.fromBufferAttribute(p,i).applyMatrix4(part.matrixWorld).toArray(pts,3*i);
 return pts
}
export function assemble(g,obj){
 const parts=[];
 g.traverse(o=>{if(o.isMesh){o.userData.part=parts.length;parts.push(o)}});
 if(!obj.rig?.joins)return;
 const used=new Set();
 if(!Array.isArray(obj.rig.joins)||obj.rig.joins.length>parts.length/2)reject('Неверные стыки.','Invalid seams.');
 for(const [a,b] of obj.rig.joins){
   const [u,v]=[parts[a],parts[b]];
   if(a===b||!Number.isInteger(a)||!Number.isInteger(b)||!u||!v||used.has(a)||used.has(b)||
      u.geometry.attributes.color||v.geometry.attributes.color)
     reject('Стыковать можно две свободные части без вершинной окраски.','Select two unjoined parts without vertex colours.');
   used.add(a);used.add(b);
   const joined=joinRims(localPoints(u),u.geometry.index.array,localPoints(v),v.geometry.index.array);
   const geo=new T.BufferGeometry();
   geo.setAttribute('position',new T.BufferAttribute(joined.v,3));geo.setIndex(new T.BufferAttribute(joined.indices,1));
   geo.addGroup(0,u.geometry.index.count,0);geo.addGroup(u.geometry.index.count,v.geometry.index.count,1);
   geo.computeVertexNormals();
   const joinedMesh=mesh(g,'glb',geo,[u.material,v.material]);
   const regions=[u,v].map(p=>p.userData.partName||p.name);
   Object.assign(joinedMesh.userData,{part:a,partName:regions.join(' + '),regions,seam:joined.seam});
   u.removeFromParent();v.removeFromParent();u.geometry.dispose();v.geometry.dispose();
 }
}
