import {Matrix4,Vector3,Color} from 'three';
import {defaultScene} from './canvas/schema.mjs';
import {rotateJoint} from './canvas/posture.mjs';
import {poseLayout,pickPose,turnGesture} from './canvas/poseRings.mjs';
import {cameraFor} from './canvas/camera.mjs';

// Probe the same numeric surface that goes to Blender. The lower sample falls
// below the original material seam, so a flat upper-lip-only mask fails.
function checkLips(body,skin){
 if(!body?.colors||body.materials.filter(m=>m.faceTint).length!==2)return false;
 const green=new Color(skin).g;
 let upper=0,lower=0,edge=0;
 for(let k=0;k<body.positions.length;k+=3){
   const x=Math.abs(body.positions[k]),y=body.positions[k+1],z=body.positions[k+2];
   if(x>.024||y>-.137||z<1.475||z>1.505)continue;
   const shade=body.colors[k+1]/green;
   if(shade>.62&&shade<.97)edge++;
   if(x>.007||y>-.145||shade>.59||shade<.3)continue;
   if(z>1.494&&z<1.498)upper++;
   if(z>1.481&&z<1.486)lower++;
 }
 return upper>3&&lower>3&&edge>12;
}
function moved(a,b){
 let max=0;
 for(let k=0;k<a.length;k++){
   const d=Math.abs(a[k]-b[k]);
   if(!Number.isFinite(d))return false;
   max=Math.max(max,d);
 }
 return max>.0005;
}
export async function probePose(view,fixture){
 const base=defaultScene(),obj=base.objects[0];
 await view.setScene(base);
 view.configure({tool:'pose',views:['side'],id:obj.id});
 view.selectJoint('lumbar');
 // Checking DOM presence alone misses a general SVG icon size rule clipping
 // the entire overlay. Both the root and the active view must cover the canvas.
 await new Promise(resolve=>requestAnimationFrame(()=>resolve()));
 const overlay=document.querySelector('[data-pose="controls"]');
 const rectOf=n=>n?.getBoundingClientRect();
 const panel=rectOf(overlay?.parentElement);
 const outer=rectOf(overlay),layer=overlay?.querySelector('[data-view="side"]');
 // A nested SVG reports the bounding box of its painted children through
 // getBoundingClientRect. Its viewport is given by the resolved SVG lengths.
 const rings=layer?.querySelectorAll('ellipse[data-axis]');
 const visible=!!(panel?.width>50&&panel.height>50&&outer.width>=panel.width-1&&outer.height>=panel.height-1
   &&layer?.width.baseVal.value>=panel.width-1&&layer.height.baseVal.value>=panel.height-1
   &&rings.length===3&&[...rings].every(el=>{
     const r=rectOf(el);
     return r.width>12&&r.height>12&&r.left>=outer.left&&r.right<=outer.right
       &&r.top>=outer.top&&r.bottom<=outer.bottom;
   }));
 view.configure({tool:'select'});
 const before=view.jointPositions(),keys=Object.keys(before);
 const body=()=>view.renderData(160,240).meshes.find(m=>m.name==='body');
 const neutral=body(),lipTint=checkLips(neutral,obj.color);
 const joints=Object.fromEntries(keys.map(k=>[k,new Vector3(...before[k])]));
 const actor={visible:true,matrixWorld:new Matrix4(),userData:{result:{joints}}};
 const rect={width:880,height:1000},cam=cameraFor(base.camera,rect.width/rect.height);
 let passed=visible&&keys.length===fixture.joints&&obj.kind===fixture.template,axes=3,bendDegrees=0;
 for(const key of keys){
   const layout=poseLayout(actor,cam,rect,key);
   axes=Math.min(axes,layout.rings.length);
   for(const ring of layout.rings){
     const isBend=key==='lumbar'&&ring.axis===0,angle=isBend?fixture.bendDegrees:12;
     // Choose an exposed arc so a neighbouring joint cannot capture the pointer.
     let start;
     for(let i=0;i<32;i++){
       const t=i*Math.PI/16,p=ring.at(t);
       if(pickPose(layout,p.x,p.y)?.ring===ring){start=t;break}
     }
     if(start===undefined){passed=false;continue}
     const a=ring.at(start),b=ring.at(start+angle*Math.PI/180);
     const turn=turnGesture(ring,a.x,a.y,0)(b.x,b.y);
     if(isBend)bendDegrees=turn;
     const scene=structuredClone(base);
     rotateJoint(scene.objects[0],key,ring.axis,turn);
     await view.setScene(scene);
     if(Math.abs(turn-angle)>.01||!moved(neutral.positions,body().positions))passed=false;
   }
 }
 rotateJoint(obj,'lumbar',0,bendDegrees);
 await view.setScene(base);
 const after=view.jointPositions();
 const feetDriftMm=1000*Math.max(...['footL','footR'].map(k=>joints[k].distanceTo(new Vector3(...after[k]))));
 const headDropMm=1000*(before.head[2]-after.head[2]);
 return {passed,joints:keys.length,axes,bendDegrees,feetDriftMm,headDropMm,lipTint};
}
