import {Vector3} from 'three';
import {clamp} from './posture.mjs';

const colors=['#ff767b','#6fe294','#63b8ff'];
const tau=2*Math.PI;
const tag=(name,attrs,text)=>{
 const node=document.createElementNS('http://www.w3.org/2000/svg',name);
 for(const [k,v] of Object.entries(attrs))node.setAttribute(k,v);
 if(text!=null)node.textContent=text;
 return node;
};
const distance=(p,x,y)=>Math.hypot(p.x-x,p.y-y);

// Each ellipse is the projection of a local rotation circle. Keep an edge-on
// circle slightly open so its front and back arcs remain independently usable.
export function ringsAt(point,group,cam,rect){
 const normal=new Vector3(),forward=cam.getWorldDirection(new Vector3());
 const eye=cam.isPerspectiveCamera?point.world.clone().sub(cam.position).normalize():forward;
 const radius=clamp(Math.min(rect.width,rect.height)*.145,34,65);
 return colors.map((color,axis)=>{
   normal.set(0,0,0).setComponent(axis,1).transformDirection(group.matrixWorld);
   const dot=normal.dot(eye);
   normal.transformDirection(cam.matrixWorldInverse);
   const angle=Math.hypot(normal.x,normal.y)<.001?0:Math.atan2(normal.x,normal.y);
   const a=radius,b=a*(dot<0?-1:1)*Math.max(.26,Math.abs(dot));
   const u=Math.cos(angle),v=Math.sin(angle);
   const at=t=>({x:point.x+a*u*Math.cos(t)-b*v*Math.sin(t),y:point.y+a*v*Math.cos(t)+b*u*Math.sin(t)});
   const phase=(x,y)=>Math.atan2(((y-point.y)*u-(x-point.x)*v)/b,((x-point.x)*u+(y-point.y)*v)/a);
   const label=at(Math.abs(dot)>.86?-.8:-.42);
   return {axis,color,angle,a,b,at,phase,label};
 });
}
export function poseLayout(group,cam,rect,key){
 const points=[];
 if(group?.visible&&group.userData.result){
   for(const [id,p] of Object.entries(group.userData.result.joints)){
     const world=p.clone().applyMatrix4(group.matrixWorld);
     const projected=world.clone().project(cam);
     const x=rect.width*(1+projected.x)*.5,y=rect.height*(1-projected.y)*.5;
     if(Math.abs(projected.z)<=1&&x>=0&&y>=0&&x<=rect.width&&y<=rect.height)
       points.push({id,x,y,world,depth:projected.z});
   }
 }
 points.sort((a,b)=>b.depth-a.depth);
 const selected=points.find(p=>p.id===key);
 return {points,selected,rings:selected?ringsAt(selected,group,cam,rect):[]};
}

export function pickPose(layout,x,y){
 let point=null,best=10;
 for(const p of layout.points){
   const d=distance(p,x,y);
   if(d<=best){best=d;point=p}
 }
 if(point&&best<=7)return {point};
 let ring=null;
 best=7;
 for(const r of layout.rings){
   if(distance(r.label,x,y)<9)return {ring:r};
   // Compare in screen pixels, independent of eccentricity and DPI.
   for(let j=0;j<96;j++){
     const d=distance(r.at(tau*j/96),x,y);
     if(d<best){best=d;ring=r}
   }
 }
 return ring?{ring}:point?{point}:null;
}

export function turnGesture(ring,firstX,firstY,initial){
 let last=ring.phase(firstX,firstY),total=0;
 return (x,y,snap=false)=>{
   const next=ring.phase(x,y);
   total+=Math.atan2(Math.sin(next-last),Math.cos(next-last));
   last=next;
   const degrees=initial+total*360/tau;
   return snap?Math.round(degrees/5)*5:Math.round(degrees*10)/10;
 };
}

function drawRings(layer,layout,active,caption){
 const {selected:p,rings}=layout;
 const labelStyle={fill:'#fff','font-family':'Segoe UI, sans-serif','font-weight':600,
   'font-size':12,'text-anchor':'middle'};
 for(const r of rings){
   const hot=r.axis===active?.axis;
   const attrs={cx:p.x,cy:p.y,rx:r.a,ry:Math.abs(r.b),fill:'none',
     transform:'rotate('+r.angle*360/tau+' '+p.x+' '+p.y+')'};
   layer.append(tag('ellipse',{...attrs,stroke:'#101b2c','stroke-width':hot?5:3.8,opacity:.68}),
     tag('ellipse',{...attrs,stroke:r.color,'stroke-width':hot?3.5:2,opacity:active&&!hot?.52:1,'data-axis':'XYZ'[r.axis]}));
 }
 for(const {label:{x,y},color,axis} of rings){
   layer.append(tag('circle',{cx:x,cy:y,r:8.5,stroke:color,fill:'#142237','stroke-width':1.6}),
     tag('text',{...labelStyle,x,y:y+4,fill:color},'XYZ'[axis]));
 }
 const text=caption+(active?'   '+'XYZ'[active.axis]+'  '+Math.round(active.degrees*10)/10+'°':'');
 const width=Math.max(62,text.length*7+18),height=22;
 const x=clamp(p.x,width/2+2,Number(layer.getAttribute('width'))-width/2-2);
 const y=p.y+(p.y>rings[0].a+45?-1:1)*(rings[0].a+25);
 layer.append(tag('rect',{x:x-width/2,y:y-height/2,width,height,rx:6,fill:'#0e1b31',opacity:.93}),
   tag('text',{...labelStyle,x,y:y+4},text));
}

// Separate per-view overlays use CSS pixels just like the pointer coordinates.
// They never enter Three.js captures, Blender jobs or exported geometry.
export function poseOverlay(ctx,callbacks){
 const root=tag('svg',{'aria-hidden':'true','data-pose':'controls',width:'100%',height:'100%'});
 Object.assign(root.style,{position:'absolute',inset:'0',pointerEvents:'none',overflow:'hidden'});
 ctx.canvas.parentElement.append(root);
 let selected=null,owner=null;
 const value=()=>owner===ctx.cfg.id?selected:null;
 function select(key){
   const group=ctx.groups.get(ctx.cfg.id);
   selected=key&&Object.hasOwn(group?.userData.result?.joints??{},key)?key:null;
   owner=ctx.cfg.id;
   ctx.invalidate(false);
   callbacks.onJoint?.(selected);
 }
 function draw(rect,cam){
   if(!rect.index)root.replaceChildren();
   if(ctx.cfg.tool!=='pose')return;
   const layout=poseLayout(ctx.groups.get(ctx.cfg.id),cam,rect,value());
   if(!layout.points.length)return;
   const layer=tag('svg',{x:rect.x,y:0,width:rect.width,height:rect.height,overflow:'hidden','data-view':rect.name});
   root.append(layer);
   if(layout.selected)drawRings(layer,layout,ctx.turn,callbacks.jointLabel?.(value())??value());
   for(const p of layout.points){
     const chosen=p===layout.selected,lumbar=p.id==='lumbar';
     if(chosen||lumbar)layer.append(tag('circle',{cx:p.x,cy:p.y,r:8.5,fill:'#0d192b',stroke:chosen?'white':'#ffce67','stroke-width':1.25}));
     layer.append(tag('circle',{cx:p.x,cy:p.y,r:chosen?5.5:4.5,fill:chosen?'#ffcf68':'#efffff',
       stroke:lumbar?'#ffb747':'#13c6eb','stroke-width':2,'data-joint':p.id}));
   }
 }
 return {draw,select,value,dispose:()=>root.remove()};
}
