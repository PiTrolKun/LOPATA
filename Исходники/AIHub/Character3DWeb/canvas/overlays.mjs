import {tape} from './tape.mjs';
import * as T from 'three';
import {regionAt} from './schema.mjs';
import {bounds,disposeObject} from './actors.mjs';
const ink='#40dfff';
function strokes(points,color,alpha=1){
 const geo=new T.BufferGeometry().setFromPoints(points);
 return new T.LineSegments(geo,new T.LineBasicMaterial({color,transparent:true,opacity:alpha,depthWrite:false}));
}
function pins(points,size=8){
 const geo=new T.BufferGeometry().setFromPoints(points);
 const mat=new T.ShaderMaterial({transparent:true,depthTest:false,depthWrite:false,
   uniforms:{size:{value:size*(window.devicePixelRatio||1)}},
   vertexShader:`uniform float size;
    void main(){gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);gl_PointSize=size;}`,
   fragmentShader:`void main(){
    float d=distance(gl_PointCoord,vec2(.5));
    if(d>.5)discard;
    gl_FragColor=d<.33?vec4(.9,1.,1.,1.):vec4(.04,.77,.94,1.);
   }`});
 return new T.Points(geo,mat);
}
function marker(b,g,region){
 const v=g.userData.result.v;
 const subset=[];
 const lo=new T.Vector3(Infinity,Infinity,Infinity),hi=new T.Vector3(-Infinity,-Infinity,-Infinity);
 const p=new T.Vector3();
 for(let i=0;i<b.n;i++)if(regionAt(b,i)===region||region==='tummy'&&regionAt(b,i)==='waist'){
   p.fromArray(v,i*3);
   lo.min(p); hi.max(p); subset.push(i);
 }
 if(!subset.length)return;
 const root=new T.Group();
 const layer=([x,y,z])=>new T.Vector3(x,y,z);
 const perimeter=[];
 const count=16;
 for(let row=0;row<5;row++){
   const h=lo.z+(hi.z-lo.z)*(row*.236+.027);
   let ax=0,ay=0;
   const band=subset.filter(i=>Math.abs(v[i*3+2]-h)<Math.max(.006,(hi.z-lo.z)*.036));
   if(!band.length)continue;
   for(const i of band){ax+=v[i*3];ay+=v[3*i+1]}
   ax/=band.length;ay/=band.length;
   const edges=[];
   for(let j=0;j<count;j++){
     const x=Math.cos(2*Math.PI*j/count),y=Math.sin(2*Math.PI*j/count);
     let best=-Infinity,at=-1;
     for(const i of band){
       const dx=v[3*i]-ax,dy=v[3*i+1]-ay;
       const d=dx*x+dy*y-1.6*Math.abs(dx*y-dy*x);
       if(d>best){best=d;at=i}
     }
     edges.push(layer([v[3*at]+x*.003,v[3*at+1]+y*.003,h]));
   }
   perimeter.push(edges);
 }
 if(perimeter.length<2)return;
 const ring=[],net=[],dots=[];
 for(let k=0;k<perimeter.length;k++)for(let j=0;j<count;j++){
   const row=perimeter[k],p=row[j],edge=!k||k===perimeter.length-1;
   (edge?ring:net).push(p,row[(j+1)%count]);
   if(k)net.push(perimeter[k-1][j],p);
   if(edge&&j%4===0)dots.push(p);
 }
 root.add(strokes(ring,ink,.98),strokes(net,ink,.51),pins(dots,7.5));
 return root;
}
export function helpers(b,g,config){
 const scene=new T.Scene(),front=new T.Scene();
 if(config.grid){
   const grid=new T.GridHelper(6,30,config.light?'#8496ae':'#6489ac',config.light?'#657d97':'#607e9c');
   grid.rotation.x=Math.PI/2;
   grid.material.transparent=true;grid.material.opacity=.19;
   scene.add(grid);
 }
 if(g&&g.visible){
   const local=new T.Group();
   local.applyMatrix4(g.matrixWorld);
   scene.add(local);
   if(config.tape&&g.userData.skin){
     const path=tape(b,g,config.tape);
     if(path){
       const ruler=new T.Group();ruler.applyMatrix4(g.matrixWorld);
       ruler.add(strokes(path.points,'#ffc460',.97));
       if(path.ends)ruler.add(pins(path.points,12));
       front.add(ruler)
     }
   }else if(g.userData.skin&&['select','measure','ruler'].includes(config.tool)){
     const region=config.region;
     if(['chest','waist','hip','tummy','head'].includes(region)){
       const guide=marker(b,g,region);
       if(guide)local.add(guide);
     }
   }
   if(g.userData.result&&config.tool==='pose'){
     const a=g.userData.result.joints;
     const pts=['R','L'].flatMap(s=>['shoulder','elbow','elbow','hand','hip','knee','knee','foot'].map(n=>a[n+s]));
     local.add(strokes(pts,ink,.8));
   }
   const rv=config.rigView,rig=g.userData.rig;
   if(rv&&rv.id===g.userData.id&&rig?.joints.length){
     const root=new T.Group();
     root.applyMatrix4(g.matrixWorld);
     const selected=rig.joints.findIndex(j=>j.id===rv.bone);
     const map=new Map(rig.joints.map(n=>[n.id,n.point]));
     for(const joint of rig.joints){
       if(joint.parent)root.add(strokes([map.get(joint.parent),joint.point],rv.bone===joint.id?'#ffd14d':ink));
       root.add(pins([joint.point],rv.bone===joint.id?14:7));
     }
     front.add(root);
     if(rv.show&&selected>=0)g.traverse(mesh=>{
       const weights=mesh.userData.weights;
       if(!mesh.isMesh||!weights)return;
       const geo=mesh.geometry.clone();
       const colors=new Float32Array(geo.attributes.position.count*3);
       for(let i=0;i<geo.attributes.position.count;i++){
         const strength=weights[i*rig.joints.length+selected];
         colors.set([strength,.2+.65*(1-Math.abs(2*strength-1)),1-strength],3*i);
       }
       geo.setAttribute('color',new T.BufferAttribute(colors,3));
       const mat=new T.MeshBasicMaterial({vertexColors:true,transparent:true,opacity:.78,side:T.DoubleSide,
         depthWrite:false,polygonOffset:true,polygonOffsetFactor:-1,polygonOffsetUnits:-1});
       const view=new T.Mesh(geo,mat);
       view.applyMatrix4(mesh.matrixWorld);scene.add(view);
     });
   }
   if(config.wire||g.userData.mask&&config.tool==='sculpt'){
     g.traverse(o=>{
       if(!o.isMesh)return;
       const drawMask=o===g.userData.skin&&g.userData.mask&&config.tool==='sculpt';
       const geo=o.geometry.clone();
       if(drawMask){
         const colors=new Float32Array(geo.attributes.position.count*4);
         g.userData.mask.forEach((v,i)=>{colors.set([1,.15,.07,.63*v],4*i)});
         geo.setAttribute('color',new T.BufferAttribute(colors,4));
       }
       const mat=new T.MeshBasicMaterial({color:drawMask?'#ffffff':ink,vertexColors:!!drawMask,transparent:true,
         opacity:drawMask?1:.18,wireframe:!drawMask,depthWrite:false,polygonOffset:true,polygonOffsetFactor:-1,polygonOffsetUnits:-1});
       const lines=new T.Mesh(geo,mat);lines.applyMatrix4(o.matrixWorld);scene.add(lines);
     });
   }
   if(['move','rotate','scale','boxSelect'].includes(config.tool)||!g.userData.skin&&config.tool==='select'){
     const box=bounds(g),center=box.getCenter(new T.Vector3());
     scene.add(new T.Box3Helper(box,ink));
     for(const [key,axis,color] of [['x',[1,0,0],'#ec626f'],['y',[0,1,0],'#44d49c'],['z',[0,0,1],'#56adff']]){
       const arrow=new T.ArrowHelper(new T.Vector3(...axis),center,.245,config.axis===key?'#ffde5c':color,.036,.021);
       front.add(arrow);
     }
   }
 }
 return {scene,front,dispose(){disposeObject(scene);disposeObject(front)}};
}
