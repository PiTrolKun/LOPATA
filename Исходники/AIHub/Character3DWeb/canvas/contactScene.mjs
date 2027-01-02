import * as T from 'three';
import {isBody} from './schema.mjs';
import {clamp,smooth} from './posture.mjs';

// Visible furniture parts are boxes in their own frame. OBBs and transformed
// spheres remain analytic even with independent scene transforms.
export function supports(scene,groups){
 const colliders=[];
 for(const o of scene.objects){
   if(o.solid===false||(!o.visible&&!o.keepContact)||isBody(o)||['glb','cat'].includes(o.kind))continue;
   const group=groups.get(o.id);
   group.updateMatrixWorld(true);
   group.traverse(mesh=>{
     if(!mesh.isMesh) return;
     const geo=mesh.geometry;
     if(!['BoxGeometry','SphereGeometry'].includes(geo.type))return;
     if(!geo.boundingBox)geo.computeBoundingBox();
     const half=geo.boundingBox.getSize(new T.Vector3()).multiplyScalar(.5);
     colliders.push({id:o.id,world:mesh.matrixWorld.clone(),inverse:mesh.matrixWorld.clone().invert(),
       half,box:geo.boundingBox.clone().applyMatrix4(mesh.matrixWorld),sphere:geo.type==='SphereGeometry'});
   });
 }
 return colliders;
}
const depthLimit=o=>o.collision==='off'?Infinity:o.collision==='soft'?.006+.027*clamp(o.compression??.5,0,1):
 o.collision==='exaggerate'?.02+.077*clamp(o.compression??.5,0,1):0;

function enter(p,d,h,sphere){
 if(sphere){
   const b=p.dot(d),a=d.lengthSq(),c=p.lengthSq()-h.x*h.x;
   if(c<0||b>=0||a===0||b*b<a*c)return Infinity;
   return (-b-Math.sqrt(b*b-a*c))/a;
 }
 let lo=-Infinity,hi=Infinity;
 for(let k=0;k<3;k++){
   const x=p.getComponent(k),v=d.getComponent(k),extent=h.getComponent(k);
   if(Math.abs(v)<1e-10){
     if(Math.abs(x)>=extent-1e-6)return Infinity;
     continue;
   }
   const a=(-extent-x)/v,b=(extent-x)/v;
   lo=Math.max(lo,Math.min(a,b));hi=Math.min(hi,Math.max(a,b));
 }
 return lo<hi?lo:Infinity;
}
// Capture once at mouse-down. All moves are measured against the immutable
// initial positions. A long pointer jump cannot skip a thin shelf.
export function sweep(scene,groups,changed){
 const items=supports(scene,groups);
 const pairs=[];
 for(const o of scene.objects){
   if(!isBody(o)||!o.visible||o.collision==='off')continue;
   const g=groups.get(o.id);
   const sources=[g.userData.result.v],bounds=new T.Box3().setFromObject(g);
   for(const name of ['jacket','skirt']){
     const mesh=g.getObjectByName(name);
     if(!mesh?.visible)continue;
     const ids=new Set(mesh.geometry.index.array),source=mesh.geometry.attributes.position.array;
     const v=new Float32Array(ids.size*3);
     let k=0;
     for(const i of ids){v[k++]=source[3*i];v[k++]=source[3*i+1];v[k++]=source[3*i+2]}
     sources.push(v);
   }
   for(const support of items){
     if((o.id!==changed&&support.id!==changed)||o.ignoreSupport===support.id)continue;
     if(Object.values(o.pins??{}).some(p=>p.target===support.id))continue;
     const local=support.inverse.clone().multiply(g.matrixWorld);
     const half=support.half.clone();
     const scale=new T.Vector3().setFromMatrixScale(support.inverse);
     half.addScaledVector(scale,-depthLimit(o));
     half.max(support.half.clone().multiplyScalar(.06));
     pairs.push({sources,support,local,half,bounds,sign:changed===o.id?1:-1,
       motion:new T.Matrix3().setFromMatrix4(support.inverse),
       gradient:new T.Matrix3().setFromMatrix4(support.inverse).transpose()});
   }
 }
 return delta=>{
   const d=new T.Vector3(),p=new T.Vector3(),start=new T.Vector3(),offset=new T.Vector3();
   const normal=new T.Vector3(),remaining=delta.clone();
   for(let pass=0;pass<3&&remaining.lengthSq()>1e-16;pass++){
     let scale=1;
     for(const {sources,support,local,half,bounds,sign,motion,gradient} of pairs){
       d.copy(remaining).multiplyScalar(sign);
       offset.copy(start).multiplyScalar(sign);
       const box=bounds.clone().translate(offset);
       if(!box.union(box.clone().translate(d)).intersectsBox(support.box))continue;
       d.applyMatrix3(motion);offset.applyMatrix3(motion);
       for(const v of sources)for(let k=0;k<v.length;k+=3){
         p.fromArray(v,k).applyMatrix4(local).add(offset);
         const q=enter(p,d,half,support.sphere);
         if(q< -1e-7||q>=scale)continue;
         scale=Math.max(0,q-1e-6);
         p.addScaledVector(d,q);
         if(support.sphere)normal.copy(p);
         else{
           const x=half.x-Math.abs(p.x),y=half.y-Math.abs(p.y),z=half.z-Math.abs(p.z);
           const key=x<=y&&x<=z?'x':y<=z?'y':'z';
           normal.set(0,0,0);normal[key]=Math.sign(p[key]);
         }
         normal.applyMatrix3(gradient).multiplyScalar(sign);
       }
     }
     start.addScaledVector(remaining,scale);
     if(scale===1)break;
     // Never introduce movement on a locked or unrequested axis.
     for(const axis of ['x','y','z'])if(!delta[axis])normal[axis]=0;
     if(!normal.lengthSq())break;
     normal.normalize();
     remaining.multiplyScalar(1-scale);
     const into=remaining.dot(normal);
     if(into>=-1e-10)break;
     remaining.addScaledVector(normal,-into);
   }
   return delta.copy(start);
 };
}
export function compress(b,v,group,o,items){
 const limit=depthLimit(o);
 if(!limit||!Number.isFinite(limit))return;
 const point=new T.Vector3(),n=new T.Vector3(),delta=new T.Vector3();
 for(const support of items){
   if(o.ignoreSupport===support.id)continue;
   const relative=support.inverse.clone().multiply(group.matrixWorld);
   const fromSupport=new T.Matrix3().setFromMatrix4(relative.clone().invert());
   const nearby=[];
   const h=support.half;
   let push=0,ring=0;
   for(let i=0;i<b.n;i++){
     point.fromArray(v,i*3).applyMatrix4(relative);
     let d;
     if(support.sphere){
       d=point.length()-h.x;
       n.copy(point).normalize();
     }else{
       const x=Math.abs(point.x)-h.x,y=Math.abs(point.y)-h.y,z=Math.abs(point.z)-h.z;
       d=Math.max(x,y,z);
       n.set(d===x?Math.sign(point.x):0,d===y?Math.sign(point.y):0,d===z?Math.sign(point.z):0).normalize();
     }
     if(d>.094)continue;
     n.applyMatrix3(fromSupport);
     const gap=d*n.length();
     if(gap>limit*2.7+.02||gap<-(limit*1.65+.008))continue;
     n.normalize();
     const main=clamp(.0004-gap,0,limit)*smooth(gap,-limit*1.65-.008,-limit);
     const ret=smooth(gap,0,limit*.68)*smooth(gap,limit*2.7+.02,limit);
     push+=main;ring+=ret;
     nearby.push([i,main,ret,n.x,n.y,n.z]);
   }
   if(!push)continue;
   // An approximate compensating ridge, deliberately bounded at sharp edges.
   const restore=Math.min(push/(ring||1),limit*.27);
   for(const [i,main,ret,x,y,z] of nearby){
     delta.set(x,y,z).multiplyScalar(main-ret*restore);
     v[3*i]+=delta.x; v[3*i+1]+=delta.y; v[3*i+2]+=delta.z;
   }
 }
}

// Construct a shallow static index of the other side of a moving limb. Points
// and triangles are in the same actor-local metric. Each drag starts from one
// fixed mesh, so a mouse jump and a slow sweep use the same path test.
export function guardLimb(b,scene,groups,o,key){
 const arm=key.startsWith('hand'),side=key.endsWith('L')?1:-1;
 const g=groups.get(o.id),v=g.userData.result.v,tri=b.body;
 const moving=[],cells=new Set(),fixed=new Uint8Array(b.n);
 const skin=depthLimit(o);
 const isArm=b.f.limb,station=b.f.r;
 const bins=new Map(),cell=.048;
 const coord=x=>Math.floor(x/cell);
 const address=(x,y,z)=>x+4096*y+16777216*z;
 const p=new T.Vector3(),a=new T.Vector3(),c=new T.Vector3(),d=new T.Vector3(),target=new T.Vector3();
 const ray=new T.Ray(),hit=new T.Vector3(),point=new T.Vector3();
 const items=supports(scene,groups).filter(item=>item.id!==o.ignoreSupport).map(item=>{
   const matrix=item.inverse.clone().multiply(g.matrixWorld);
   const half=item.half.clone().addScaledVector(new T.Vector3().setFromMatrixScale(matrix),-skin);
   half.max(item.half.clone().multiplyScalar(.06));
   return {...item,matrix,half}
 });
 for(let i=0;i<b.n;i++){
   const k=i*3;
   const same=b.a.base[k]*side>0;
   const branch=arm?isArm[i]>.12:isArm[i]<.5&&station[i]>435;
   if(!same||!branch){fixed[i]=1;continue}
   if(station[i]<(arm?276:615))continue;
   const spacing=arm&&station[i]>470?.007:.014;
   const location=address(Math.round(v[k]/spacing),Math.round(v[k+1]/spacing),Math.round(v[k+2]/spacing));
   if(!cells.has(location)){cells.add(location);moving.push(k)}
 }
 for(let f=0;f<tri.length;f+=3){
   if(!fixed[tri[f]]||!fixed[tri[f+1]]||!fixed[tri[f+2]])continue;
   a.fromArray(v,tri[f]*3);c.fromArray(v,tri[f+1]*3);d.fromArray(v,tri[f+2]*3);
   const x0=coord(Math.min(a.x,c.x,d.x)),x1=coord(Math.max(a.x,c.x,d.x));
   const y0=coord(Math.min(a.y,c.y,d.y)),y1=coord(Math.max(a.y,c.y,d.y));
   const z0=coord(Math.min(a.z,c.z,d.z)),z1=coord(Math.max(a.z,c.z,d.z));
   if((x1-x0+1)*(y1-y0+1)*(z1-z0+1)>64)continue;
   for(let x=x0;x<=x1;x++)for(let y=y0;y<=y1;y++)for(let z=z0;z<=z1;z++){
     const id=address(x,y,z);
     if(!bins.has(id))bins.set(id,[]);
     bins.get(id).push(f);
   }
 }
 return result=>{
   let amount=1;
   for(const k of moving){
     p.fromArray(v,k);target.fromArray(result,k);
     ray.origin.copy(p);ray.direction.subVectors(target,p);
     const length=ray.direction.length();
     if(length<.0002)continue;
     ray.direction.divideScalar(length);
     for(const item of items){
       point.copy(p).applyMatrix4(item.matrix);
       const move=d.copy(target).applyMatrix4(item.matrix).sub(point);
       const q=enter(point,move,item.half,item.sphere);
       if(q>=-1e-6&&q<amount)amount=Math.max(0,q-.00035/length);
     }
     if(!amount)break;
     const dist=length*amount;
     const size=Math.max(1,Math.min(96,Math.ceil(dist/(cell*.30))));
     let prior=NaN;
     for(let q=0;q<=size&&q*dist/size<=length*amount;q++){
       ray.at(q*dist/size,point);
       const id=address(coord(point.x),coord(point.y),coord(point.z));
       if(id===prior)continue;
       prior=id;
       const section=bins.get(id);
       if(!section)continue;
       for(const f of section){
         a.fromArray(v,tri[f]*3);c.fromArray(v,tri[f+1]*3);d.fromArray(v,tri[f+2]*3);
         if(!ray.intersectTriangle(a,c,d,true,hit))continue;
         const t=hit.distanceTo(p);
         if(t<.00005)continue;
         const factor=(t+skin-.00035)/length;
         if(factor<amount)amount=Math.max(0,factor);
       }
     }
   }
   return amount;
 }
}
