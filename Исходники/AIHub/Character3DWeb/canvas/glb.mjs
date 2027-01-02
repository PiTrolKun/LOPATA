import * as T from 'three';
import {mesh,material,disposeObject} from './actors.mjs';
const maxSize=32*1024*1024;
function need(ok){if(!ok)throw Error('GLB: unsupported or invalid embedded geometry')}
const pick=(list,id)=>{need(Array.isArray(list)&&Number.isSafeInteger(id)&&id>=0&&id<list.length);return list[id]};
const bounded=(n,max)=>Number.isSafeInteger(n)&&n>=0&&n<=max;
const vec=(v,n)=>Array.isArray(v)&&v.length===n&&v.every(f=>Number.isFinite(f)&&Math.abs(f)<=10000);

// Read static glTF 2.0 positions, triangle topology, factors and marked face RGB. No decoder,
// texture, URI, embedded code or extension is handed to a browser resource loader.
export function readGeometry(input){
 need(input.byteLength<=maxSize&&input.byteLength>=32);
 const view=new DataView(input),u32=offset=>view.getUint32(offset,true);
 need(u32(0)===0x46546c67&&u32(4)===2&&u32(8)===input.byteLength&&u32(16)===0x4e4f534a);
 const len=u32(12);
 need(len<=4194304&&len%4===0&&len+28<=input.byteLength);
 const json=JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(new Uint8Array(input,20,len)));
 const data=28+len,binSize=u32(20+len);
 need(data+binSize===input.byteLength&&u32(24+len)===0x004e4942&&json.asset?.version==='2.0');
 need(json.buffers?.length===1&&!Object.hasOwn(json.buffers[0],'uri')&&
      bounded(json.buffers[0].byteLength,binSize)&&binSize-json.buffers[0].byteLength<=3);
 need(!json.extensionsRequired?.length&&!(json.images||[]).some(x=>Object.hasOwn(x,'uri')));
 const sources=json.bufferViews;
 need(Array.isArray(sources)&&sources.length<=4096);
 let vertices=0,indices=0,primitives=0;
 function unpack(id,index=false,colorCount=null){
   const acc=pick(json.accessors,id),item=pick(sources,acc.bufferView);
   const count=acc.count,type=acc.componentType,dims=index?1:3;
   need(!acc.sparse&&!acc.normalized&&item.buffer===0&&bounded(count,1200000)&&count>0);
   need(index?acc.type==='SCALAR'&&[5121,5123,5125].includes(type):acc.type==='VEC3'&&type===5126);
   const width=type===5121?1:type===5123?2:4;
   const stride=item.byteStride??dims*width,start=item.byteOffset??0,off=acc.byteOffset??0;
   need(bounded(start,binSize)&&bounded(off,binSize)&&bounded(item.byteLength,binSize)&&bounded(stride,252)&&stride>=width*dims);
   need(start+item.byteLength<=json.buffers[0].byteLength&&off+stride*(count-1)+dims*width<=item.byteLength);
   if(colorCount!==null){
     need(count===colorCount&&start%4===0&&off%4===0&&stride%4===0);
   }else if(index)indices+=count;else vertices+=count;
   need(vertices<=400000&&indices<=1200000);
   const out=index?new Uint32Array(count):new Float32Array(count*dims);
   for(let i=0;i<count;i++){
     const k=data+start+off+i*stride;
     if(index)out[i]=width===1?view.getUint8(k):width===2?view.getUint16(k,true):u32(k);
     else for(let j=0;j<3;j++){
       const x=out[3*i+j]=view.getFloat32(k+4*j,true);
       need(Number.isFinite(x)&&(colorCount===null?Math.abs(x)<=10000:x>=0&&x<=1));
     }
   }
   return out;
 }
 const visited=new Set(),root=new T.Group();
 function addNode(id,parent,depth){
   need(depth<48&&visited.size<2048&&!visited.has(id));visited.add(id);
   const src=pick(json.nodes,id),node=new T.Group();
   if(src.matrix){
     need(vec(src.matrix,16)&&src.matrix[3]===0&&src.matrix[7]===0&&src.matrix[11]===0&&src.matrix[15]===1);
     node.matrix.fromArray(src.matrix);node.matrixAutoUpdate=false
   }
   else{
     if(src.translation){need(vec(src.translation,3));node.position.fromArray(src.translation)}
     if(src.rotation){need(vec(src.rotation,4));node.quaternion.fromArray(src.rotation).normalize()}
     if(src.scale){need(vec(src.scale,3));node.scale.fromArray(src.scale)}
   }
   parent.add(node);
   if(src.mesh!=null){
     const parts=pick(json.meshes,src.mesh).primitives;
     need(Array.isArray(parts));
     for(const part of parts){
       need(++primitives<=192&&(part.mode??4)===4&&!part.targets?.length);
       const pos=unpack(part.attributes.POSITION);
       const idx=part.indices==null?Uint32Array.from({length:pos.length/3},(_,i)=>i):unpack(part.indices,true);
       need(idx.length%3===0&&idx.every(i=>i<pos.length/3));
       const source=part.material==null?{}:pick(json.materials,part.material);
       // COLOR_0 on third-party files can be normalized, RGBA or unrelated to
       // skin. Preserve their existing import path unless the material opts in.
       const faceTint=source.extras?.lopataFaceTint===true;
       const pbr=source.pbrMetallicRoughness??{};
       const tint=pbr.baseColorFactor??(faceTint?[1,1,1,1]:[.68,.73,.77,1]);
       need(vec(tint,4)&&tint.every(x=>x>=0&&x<=1));
       if(faceTint)need(tint.every(x=>x===1));
       const colors=faceTint?unpack(part.attributes.COLOR_0,false,pos.length/3):null;
       const geo=new T.BufferGeometry();
       geo.setAttribute('position',new T.BufferAttribute(pos,3));
       geo.setIndex(new T.BufferAttribute(idx,1));
       geo.computeVertexNormals();
       const m=material('#ffffff');
       m.color.fromArray(tint);
       if(colors){
         geo.setAttribute('color',new T.BufferAttribute(colors,3));
         m.vertexColors=true;
         m.userData.faceTint=true;
       }
       mesh(node,'glb',geo,m).userData.partName=String(src.name||json.meshes[src.mesh].name||'GLB').slice(0,80);
     }
   }
   for(const child of src.children??[])addNode(child,node,depth+1);
 }
 try{
   for(const n of pick(json.scenes,json.scene??0).nodes)addNode(n,root,0);
   need(primitives>0);
   root.rotation.x=Math.PI/2;
   root.updateMatrixWorld(true);
   root.traverse(node=>{
     if(!node.isMesh)return;
     const d=node.matrixWorld.determinant();
     need(Number.isFinite(d)&&d!==0);
   });
   const box=new T.Box3().setFromObject(root);
   need(box.getSize(new T.Vector3()).length()>.00001&&box.min.length()<10000&&box.max.length()<10000);
   return root;
 }catch(error){disposeObject(root);throw error}
}
export async function fetchGeometry(asset,signal){
 need(typeof asset==='string'&&/^[0-9a-f]{64}\.glb$/.test(asset));
 const response=await fetch('/asset/'+asset,{signal,redirect:'error',credentials:'omit'});
 need(response.ok&&Number(response.headers.get('Content-Length')??0)<=maxSize);
 const reader=response.body.getReader();
 let sum=0;
 const parts=[];
 try{
   while(true){
     const {value,done}=await reader.read();
     if(done)break;
     sum+=value.length;
     need(sum<=maxSize);
     parts.push(value);
   }
 }finally{await reader.cancel()}
 const raw=await new Blob(parts).arrayBuffer();
 const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',raw));
 need(asset.slice(0,64)===Array.from(digest,x=>x.toString(16).padStart(2,'0')).join(''));
 return readGeometry(raw);
}
