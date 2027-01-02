import {Vector3} from 'three';
import {validColor} from './schema.mjs';
function surface(mat){
 const desc={color:'#'+mat.color.getHexString(),roughness:mat.roughness??.6,metalness:mat.metalness??0};
 if(mat.userData?.faceTint===true){
   if(mat.vertexColors!==true||desc.color!=='#ffffff')throw Error('Invalid face tint material');
   desc.faceTint=true;
 }
 return desc;
}
function faceColors(attribute,count){
 if(attribute?.itemSize!==3||attribute.count!==count)throw Error('Invalid face tint buffer');
 const rgb=new Array(3*count);
 for(let i=0;i<count;i++){
   for(let q=0;q<3;q++){
     const v=attribute.getComponent(i,q);
     if(!Number.isFinite(v)||v<0||v>1)throw Error('Invalid face tint');
     rgb[i*3+q]=Math.round(v*1e7)/1e7;
   }
 }
 return rgb;
}
export function renderData(scene,groups,width,height,transparent=false){
 const meshes=[];
 const sample=new Vector3();
 for(const group of groups.values()){
   if(!group.visible)continue;
   group.updateMatrixWorld(true);
   group.traverseVisible(node=>{
     if(!node.isMesh||node.userData.helper)return;
     const geo=node.geometry, p=geo.attributes.position;
     const indices=geo.index?Array.from(geo.index.array):Array.from({length:p.count},(_,i)=>i);
     if(indices.length===0)return;
     const positions=[];
     for(let i=0;i<p.count;i++){
       sample.fromBufferAttribute(p,i).applyMatrix4(node.matrixWorld);
       for(const xyz of [sample.x,sample.y,sample.z]){
         if(!Number.isFinite(xyz))throw Error('Invalid vertex');
         positions.push(Math.round(xyz*1e7)/1e7);
       }
     }
     const mesh={name:node.name,positions,indices,smooth:geo.type!=='BoxGeometry'};
     if(Array.isArray(node.material)){
       mesh.materials=node.material.map(surface);
       mesh.materialIndices=new Array(indices.length/3).fill(0);
       for(const range of geo.groups)mesh.materialIndices.fill(range.materialIndex,range.start/3,(range.start+range.count)/3);
     }else Object.assign(mesh,surface(node.material));
     // Hair also uses vertex colours, but retains its independent albedo fallback.
     if(mesh.faceTint||mesh.materials?.some(m=>m.faceTint))mesh.colors=faceColors(geo.attributes.color,p.count);
     else if(node.userData.albedo)mesh.color=node.userData.albedo;
     meshes.push(mesh);
   });
 }
 if(!meshes.length)throw Error('No visible meshes');
 const {position,target,up,projection,orthoHeight,fovY,near,far}=scene.camera;
 return {version:1,width,height,transparent,background:validColor(scene.background),
   camera:{position:[...position],target:[...target],up:up?[...up]:[0,0,1],projection,orthoHeight,fovY,near,far},
   meshes,lights:scene.lights.map(({position,target,color,power,size})=>({position:[...position],target:[...target],color,power,size}))};
}
