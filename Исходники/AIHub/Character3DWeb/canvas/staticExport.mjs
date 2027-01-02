import * as T from 'three';
import {cameraFor} from './camera.mjs';

// glTF has a right-handed Y-up frame. Bake the evaluated world geometry, including
// the pose, local strokes and clothes, without a dependency on external resources.
const yUp=new T.Matrix4().makeRotationX(-Math.PI/2);
const clamp=x=>Math.max(0,Math.min(1,x));
function encode(binary){
 let s='';
 for(let i=0;i<binary.length;i+=0x6000)s+=btoa(String.fromCharCode(...binary.subarray(i,i+0x6000)));
 return s;
}
export function bakeGLB(groups,provenance){
 const asset={version:'2.0',generator:'LOPATA',extras:{provenance,static:true}};
 const doc={asset,scene:0,scenes:[{nodes:[]}],nodes:[],meshes:[],materials:[],buffers:[],bufferViews:[],accessors:[]};
 const pieces=[],mats=new Map(),normal=new T.Vector3(),p=new T.Vector3();
 let size=0;
 function add(array,isIndex=false,min,max){
   const bufferView=doc.bufferViews.length;
   doc.bufferViews.push({buffer:0,byteOffset:size,byteLength:array.byteLength,target:isIndex?34963:34962});
   size+=array.byteLength;
   if(size>96*1024*1024)throw Error('GLB exceeds 96 MiB');
   pieces.push(new Uint8Array(array.buffer,array.byteOffset,array.byteLength));
   return doc.accessors.push({bufferView,componentType:isIndex?5125:5126,type:isIndex?'SCALAR':'VEC3',
     count:array.length/(isIndex?1:3),min,max})-1;
 }
 function appearance(mat,tint){
   if(mats.has(mat))return mats.get(mat);
   const id=doc.materials.length;
   doc.materials.push({pbrMetallicRoughness:{baseColorFactor:[...(tint?new T.Color(tint):mat.color).toArray().map(clamp),1],
     metallicFactor:clamp(mat.metalness??0),roughnessFactor:clamp(mat.roughness??.6)},doubleSided:true});
   if(mat.userData?.faceTint===true)doc.materials[id].extras={lopataFaceTint:true};
   mats.set(mat,id);return id;
 }
 for(const [id,g] of groups){
   if(!g.visible)continue;
   g.updateMatrixWorld(true);
   const primitives=[];
   g.traverseVisible(node=>{
     if(!node.isMesh||node.userData.helper)return;
     const geo=node.geometry,world=new T.Matrix4().multiplyMatrices(yUp,node.matrixWorld);
     const norm=new T.Matrix3().getNormalMatrix(world);
     const reverse=world.determinant()<0;
     const {position,normal:ns}=geo.attributes;
     const ranges=Array.isArray(node.material)?geo.groups:[{start:0,count:geo.index?.count??position.count,materialIndex:0}];
     for(const {start,count,materialIndex} of ranges){
       if(!count)continue;
       const mat=Array.isArray(node.material)?node.material[materialIndex]:node.material;
       // Only the two face materials opt in. Hair has its own albedo fallback.
       const colors=mat.userData?.faceTint===true?[]:null;
       const color=geo.attributes.color;
       if(colors&&(mat.vertexColors!==true||mat.color.r!==1||mat.color.g!==1||mat.color.b!==1||
          color?.itemSize!==3||color.count!==position.count))throw Error('GLB: invalid face tint material or buffer');
       const verts=[],normals=[],map=new Map(),indices=new Uint32Array(count);
       const lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity];
       for(let i=0;i<count;i++){
         const a=geo.index?geo.index.getX(start+i):start+i;
         if(!map.has(a)){
           map.set(a,map.size);
           p.fromBufferAttribute(position,a).applyMatrix4(world);
           normal.fromBufferAttribute(ns,a).applyNormalMatrix(norm);
           if(normal.lengthSq()<1e-10)normal.set(0,1,0);
           for(let k=0;k<3;k++){
             const v=Math.fround(p.getComponent(k));
             if(!Number.isFinite(v))throw Error('GLB: invalid vertex');
             verts.push(v);normals.push(normal.getComponent(k));
             if(colors){
               const value=color.getComponent(a,k);
               if(!Number.isFinite(value)||value<0||value>1)throw Error('GLB: invalid face tint');
               colors.push(value);
             }
             lo[k]=Math.min(lo[k],v);hi[k]=Math.max(hi[k],v);
           }
         }
         indices[reverse?i+2-2*(i%3):i]=map.get(a);
       }
       const attributes={POSITION:add(new Float32Array(verts),false,lo,hi),NORMAL:add(new Float32Array(normals))};
       if(colors)attributes.COLOR_0=add(new Float32Array(colors));
       primitives.push({attributes,indices:add(indices,true),material:appearance(mat,colors?null:node.userData.albedo)});
     }
   });
   if(primitives.length){
     doc.scenes[0].nodes.push(doc.nodes.length);
     doc.nodes.push({name:String(id),mesh:doc.meshes.length});
     doc.meshes.push({name:String(id),primitives});
   }
 }
 if(!doc.nodes.length)throw Error('GLB: no visible meshes');
 doc.buffers.push({byteLength:size});
 const json=new TextEncoder().encode(JSON.stringify(doc)),length=(json.length+3)&~3;
 const output=new Uint8Array(28+length+size);
 const view=new DataView(output.buffer),put=(off,val)=>view.setUint32(off,val,true);
 put(0,0x46546c67);put(4,2);put(8,output.length);put(12,length);put(16,0x4e4f534a);
 output.set(json,20);output.fill(32,20+json.length,20+length);
 put(20+length,size);put(24+length,0x004e4942);
 let pos=28+length;
 for(const part of pieces){output.set(part,pos);pos+=part.length}
 return encode(output);
}

function bodyJoints(b,result){
 const j=result.joints;
 const mid=(a,c)=>a.clone().lerp(c,.5);
 const pelvis=mid(j.hipL,j.hipR),spine=mid(j.shoulderL,j.shoulderR);
 const head=new T.Vector3(),p=new T.Vector3();
 let n=0;
 for(let i=0;i<b.n;i++)if(b.f.head[i]>.95&&b.f.r[i]<118){
   head.add(p.fromArray(result.v,i*3));n++;
 }
 if(n)head.divideScalar(n);else head.copy(spine).add(new T.Vector3(0,0,.2));
 const joints=[['pelvis',null,pelvis],['lumbar','pelvis',j.lumbar],['spine','lumbar',spine],['head','spine',head]];
 for(const k of ['L','R']){
   for(const [name,parent] of [['hip','pelvis'],['knee','hip'+k],['foot','knee'+k],['shoulder','spine'],['elbow','shoulder'+k],['hand','elbow'+k]])
     joints.push([name+k,parent,j[name+k]]);
 }
 return joints;
}
export function poseData(b,groups,cameraInfo,width=1024,height=1024){
 const camera=cameraFor(cameraInfo,width/height);
 const joints=[],idTable=[],parts=[],ray=new T.Raycaster(),solids=[],up=new T.Vector3(0,1,0);
 for(const [objectId,g] of groups){
   idTable.push({id:idTable.length+1,objectId});
   g.traverse(n=>{
     if(!n.isMesh)return;
     const labels=n.name==='body'?[...b.raw.slots,'pants','zip','panelSoft','shoe']:n.name==='jacket'?['jacket','trim','badge','zip']:[];
     [].concat(n.material).forEach((mat,i)=>parts.push({id:parts.length+1,objectId,mesh:n.name,material:i,role:labels[i]||mat?.name||n.name||'surface'}))
   });
   g.updateMatrixWorld(true);
   g.traverseVisible(o=>{if(o.isMesh&&!o.userData.helper)solids.push(o)});
 }
 for(const [objectId,g] of groups){
   if(!g.visible)continue;
   const source=g.userData.result?bodyJoints(b,g.userData.result):(g.userData.rig?.joints??[]).map(j=>[j.id,j.parent,j.point]);
   if(!source.length)g.traverseVisible(node=>{
     if(node!==g&&node.isGroup&&node.name)source.push([node.name,node.parent===g?null:node.parent.name,g.worldToLocal(node.getWorldPosition(new T.Vector3()))]);
   });
   const points=new Map(),orientations=new Map();
   for(const [id,parent,point] of source){
     const pos=point.clone().applyMatrix4(g.matrixWorld);
     const projected=pos.clone().project(camera),x=(projected.x+1)*width*.5,y=(1-projected.y)*height*.5;
     const outside=x<0||y<0||x>=width||y>=height||Math.abs(projected.z)>1;
     let occluded=false;
     if(!outside){
       ray.setFromCamera(projected,camera);
       const distance=pos.clone().sub(ray.ray.origin).dot(ray.ray.direction);
       const hits=ray.intersectObjects(solids,false);
       const front=hits.find(hit=>hit.distance>=camera.near);
       if(front){
         let node=front.object;while(node&&node!==g)node=node.parent;
         const radius=/^hand|^foot|^knee|^elbow/.test(id)?.071:/^head/.test(id)?.15:.18;
         occluded=front.distance<distance-(node?radius*Math.max(...g.scale.toArray()):.001);
       }
     }
     const world=pos.applyMatrix4(yUp);
     const parentPos=points.get(parent),rotation=new T.Quaternion();
     if(parentPos){
       const axis=world.clone().sub(parentPos);
       if(axis.lengthSq()>1e-10)rotation.setFromUnitVectors(up,axis.normalize());
     }
     const parentRotation=orientations.get(parent);
     const localRotation=(parentRotation?parentRotation.clone().invert().multiply(rotation):rotation).toArray();
     orientations.set(id,rotation);
     points.set(id,world);
     joints.push({objectId,id,parent,side:g.userData.rig?.joints.find(j=>j.id===id)?.side??(id.endsWith('L')?'left':id.endsWith('R')?'right':'center'),
       rotation:rotation.toArray(),localRotation,world:world.toArray(),pixel:[x,y],visible:!outside&&!occluded,occluded,outside});
   }
 }
 return {version:1,width,height,axes:'X right Y up Z front',unit:'m',rotationConvention:'xyzw, world direction from +Y along incoming segment; twist unspecified',
   camera:{near:camera.near,far:camera.far,projection:camera.projectionMatrix.toArray(),worldToView:camera.matrixWorldInverse.clone().multiply(yUp.clone().invert()).toArray(),matrixOrder:'column-major',depth:'0 background, 1 + round(65534 * (-Zview - near) / (far - near))'},
   parts,idEncoding:'R * 65536 + G * 256 + B, 0 background. id.png uses idTable; parts.png uses parts.',pixelCenter:[.5,.5],pixelOrigin:'top-left',occlusion:'depth test with joint radius tolerance',joints,idTable};
}
