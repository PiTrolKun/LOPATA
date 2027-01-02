import {tape} from './tape.mjs';
import {displayLevels} from './levels.mjs';
import {creature,rigPicker,cloneSource} from './creatures.mjs';
import {bakeGLB,poseData} from './staticExport.mjs';
import {supports} from './contactScene.mjs';
import {attach,pinnedTargets} from './bindings.mjs';
import * as T from 'three';
import {loadBody,actor,bounds,measureObject,applyTransform,regionBounds,disposeObject} from './actors.mjs';
import {shape as shapeForMeasure,dimensions} from './posture.mjs';
import {applySculpt} from './sculpt.mjs';
import {defaultScene,isBody,isLocked,regionFor,validColor} from './schema.mjs';
import {setBodyContact} from './obstacles.mjs';
import {prop} from './props.mjs';
import {fetchGeometry} from './glb.mjs';
import {renderData} from './render.mjs';
import {frame} from './capture.mjs';
import {gestures} from './gestures.mjs';
import {poseOverlay} from './poseRings.mjs';
import {cameraFor,home,zoomed} from './camera.mjs';
import {helpers} from './overlays.mjs';
export {defaultScene,makeObject,controls,poses,mimics,presets,sites,regionFor} from './schema.mjs';

function fixtures(lights){
 const group=new T.Group();
 group.add(new T.HemisphereLight('#fff8f1','#c4d2ec',1.14));
 for(const {color,power,position,target,size} of lights){
   const source=new T.DirectionalLight(validColor(color),power*.0108);
   source.position.fromArray(position);
   source.target.position.fromArray(target);
   group.add(source.target,source);
 }
 return group;
}
function hasTransform(o){
 return [o.position,o.rotation,o.scale].every(v=>Array.isArray(v)&&v.length===3&&
     v.every(x=>Number.isFinite(x)&&Math.abs(x)<10000))&&o.scale.every(x=>x>0);
}
function keyFor({position,rotation,scale,visible,locks,name,id,...shape}){if(shape.kind==='cat'&&shape.pawAnchors)return JSON.stringify({position,rotation,scale,...shape});return JSON.stringify(shape.clothes?.jacket||shape.clothes?.skirt?.visible?{rotation,scale,...shape}:shape.gravity?{rotation,...shape}:shape)}
function same(a,b){return JSON.stringify(a)===JSON.stringify(b)}

export async function createCanvas(container,callbacks={}){
 const b=await loadBody(),levels=displayLevels(b);
 const world=new T.Scene(),groups=new Map(),templates=new Map();
 let sceneData=defaultScene(),off=false,lost=false,refresh=0,
     lights=null,overlay=null,revision=0,glbController=null;
 const cfg={level:1,id:'actor',views:['front','side'],region:'tummy',tool:'select',axis:null,grid:true,
            radius:.08,strength:.3,mirror:true,brush:'pull',falloff:.6,wire:false,light:false};
 const canvas=document.createElement('canvas');
 canvas.tabIndex=0;
 Object.assign(canvas.style,{position:'absolute',inset:'0',width:'100%',height:'100%',display:'block',touchAction:'none',outline:'none'});
 const renderer=new T.WebGLRenderer({canvas,alpha:true,antialias:true,preserveDrawingBuffer:false,powerPreference:'default'});
 renderer.autoClear=false;
 renderer.setClearColor(0,0);
 container.prepend(canvas);
 const views=new Map();
 const cameraBox=()=>{
   const box=new T.Box3();
   for(const [id,g] of groups)if(g.visible&&!['floor','wall'].includes(sceneData.objects.find(o=>o.id===id)?.kind))box.union(bounds(g));
   if(box.isEmpty())for(const g of groups.values())if(g.visible)box.union(bounds(g));
   return box.isEmpty()?null:box;
 };
 const active=()=>groups.get(cfg.id);
 const integralView=name=>name==='camera';
 const homeView=(name,aspect)=>integralView(name)?sceneData.camera:home(name,cameraBox(),aspect);
 function desc(r){return views.get(r.name)??homeView(r.name,r.width/r.height)}
 function camera(r){return cameraFor(desc(r),r.width/r.height)}
 function activeRect(index=ctx.active){
   const width=Math.max(1,canvas.clientWidth)/cfg.views.length,height=Math.max(1,canvas.clientHeight);
   return {index,name:cfg.views[index]??cfg.views[0],height,width};
 }
 function draw(){
   refresh=0;
   if(off||lost)return;
   const width=canvas.clientWidth,height=canvas.clientHeight;
   if(!width||!height)return;
   const ratio=Math.min(2,window.devicePixelRatio||1);
   if(renderer.getPixelRatio()!==ratio)renderer.setPixelRatio(ratio);
   if(canvas.width!==Math.floor(width*ratio)||canvas.height!==Math.floor(height*ratio))renderer.setSize(width,height,false);
   if(!overlay)overlay=helpers(b,active(),cfg);
   renderer.setScissorTest(false);
   renderer.setViewport(0,0,width,height);
   renderer.clear();
   renderer.setScissorTest(true);
   cfg.views.forEach((name,index)=>{
     const x=Math.floor(index*width/cfg.views.length);
     const w=Math.floor((index+1)*width/cfg.views.length)-x;
     if(!w)return;
     const cam=camera({name,index,width:w,height});
     ctx.pose.draw({name,index,x,width:w,height},cam);
     renderer.setViewport(x,0,w,height);
     renderer.setScissor(x,0,w,height);
     const restore=levels.use(groups,integralView(name)?3:cfg.level,cfg.sculptBare?cfg.id:null);
     try{renderer.render(world,cam)}finally{restore()}
     if(!integralView(name)&&cfg.level!==3){
       renderer.render(overlay.scene,cam);
       renderer.clearDepth();
       renderer.render(overlay.front,cam);
     }
   });
   renderer.setScissorTest(false);
 }
 function invalidate(labels=true){
   if(labels&&overlay){overlay.dispose();overlay=null}
   if(!refresh&&!off&&!lost)refresh=requestAnimationFrame(draw);
 }
 function look(r,desc){views.set(r.name,desc);invalidate(false)}
 function mount(data,assets=new Map()){
   if(!Array.isArray(data.objects)||data.objects.length>96||!Array.isArray(data.lights)||data.lights.length>32)
      throw Error('Unsupported scene size');
   cameraFor(data.camera,1);
   const future=new Map(),created=[];
     const obstacles=data.objects.some(p=>!isBody(p)&&p.solid!==false&&(p.visible!==false||p.keepContact===true));
     const pinned=data.objects.filter(o=>isBody(o)&&(o.pins&&Object.keys(o.pins).length||['soft','exaggerate'].includes(o.collision)||obstacles&&o.collision!=='off'&&(o.clothes?.jacket||o.clothes?.skirt?.visible)));
   // Surface pins need the original geometry before solving. With no pins the
   // furniture is independent of the body, so build clothing only once, after
   // the obstacle transforms are ready. Keep the two-pass solve for any pins.
   const deferred=pinned.some(o=>Object.keys(o.pins||{}).length)?new Set():new Set(pinned);
   try{
     for(const o of data.objects){
       if(!hasTransform(o)||typeof o.id!=='string'||!o.id||future.has(o.id))throw Error('Invalid scene object');
       let group=groups.get(o.id);
       const key=keyFor(o);
       if(group?.userData.key!==key||group.userData.resolved){
         group=new T.Group();
         created.push(group);
         if(isBody(o)){if(!deferred.has(o))actor(b,o,group)}
         else if(o.kind==='glb'){
           const loaded=assets.get(o.id);
           if(!loaded)throw Error('GLB unavailable');
           group.add(cloneSource(loaded));creature(group,o);
         }else prop(group,o);
         group.userData.key=key;
       }
       future.set(o.id,group);
     }
     // Resolve pins against unposed targets using this edit's transforms, not
     // stale matrices or the previous frame. Cyclic followers share one pass.
     if(pinned.length){
       for(const o of data.objects)applyTransform(future.get(o.id),o);
       const items=supports(data,future);
       const solutions=pinned.map(o=>pinnedTargets(o,future));
       for(let i=0;i<pinned.length;i++){
         const o=pinned[i],group=new T.Group();
         created.push(group);
         applyTransform(group,o);
         actor(b,o,group,solutions[i].targets,items);
         group.userData.result.warnings.push(...solutions[i].warnings);
         group.userData.resolved=true;
         const initial=future.get(o.id);
         if(initial!==groups.get(o.id))disposeObject(initial);
         future.set(o.id,group);
       }
     }
   }catch(error){
     created.forEach(disposeObject);
     for(const o of sceneData.objects)if(groups.has(o.id))applyTransform(groups.get(o.id),o);
     throw error
   }
   const relight=!lights||!same(sceneData.lights,data.lights);
   if(relight){
     const newLights=fixtures(data.lights);
     if(lights)disposeObject(lights);
     lights=newLights;world.add(lights);
   }
   for(const [id,g] of groups)if(future.get(id)!==g)disposeObject(g);
   groups.clear();
   for(const o of data.objects){
     const group=future.get(o.id);
     applyTransform(group,o);groups.set(o.id,group);
     if(group.parent!==world)world.add(group);
   }
   sceneData=data;
   views.delete('camera');
   invalidate();
 }
 async function setScene(scene){
   const serial=++revision;
   const data=structuredClone(scene);
   glbController?.abort();
   const controller=glbController=new AbortController();
   const assets=new Map();
   try{
     if(data.objects.length>96)throw Error('Too many scene objects');
     for(const o of data.objects)if(o.kind==='glb'&&groups.get(o.id)?.userData.key!==keyFor(o)){
       const model=templates.get(o.asset)??await fetchGeometry(o.asset,controller.signal);
       if(!off&&serial===revision)templates.set(o.asset,model);assets.set(o.id,model);
       if(off||serial!==revision)return;
     }
     if(!off)mount(data,assets);
   }catch(error){
     if(!off&&serial===revision)throw error;
   }finally{
     for(const g of assets.values())if(![...templates.values()].includes(g))disposeObject(g);
     if(!off&&serial===revision)for(const [key,g] of templates)if(!sceneData.objects.some(o=>o.asset===key)){disposeObject(g);templates.delete(key)}
   }
 }
 const ctx={canvas,b,cfg,groups,active:0,get data(){return sceneData},desc,camera,look,preview:mount,invalidate};
 ctx.pose=poseOverlay(ctx,callbacks);
 const input=gestures(ctx,callbacks),rigPick=rigPicker(ctx);
 function configure(options){
   if(cfg.rigView&&(('id' in options&&options.id!==cfg.id)||('tool' in options&&options.tool!==cfg.tool)||('tab' in options&&options.tab!=='scene')))rigPick.stop();
   if(options.views&&(!Array.isArray(options.views)||!options.views.length||options.views.length>8))throw Error('Invalid views');
   const markers=['id','region','tool','grid','axis','wire','light','sculptBare','tape'].some(k=>k in options&&cfg[k]!==options[k]);
   Object.assign(cfg,options);
   if(options.views)cfg.views=options.views.slice();
   if(ctx.active>=cfg.views.length)ctx.active=0;
   canvas.style.cursor=cfg.tool==='pan'||cfg.tool==='orbit'?'grab':cfg.tool==='sculpt'||cfg.tool==='boxSelect'?'crosshair':
     cfg.tool==='move'?'move':'default';
   invalidate(markers);
 }
 function focus(region){
   const g=active(),box=g?(region?regionBounds(b,g,regionFor(region)):bounds(g)):cameraBox();
   for(let i=0;i<cfg.views.length;i++){
     const r=activeRect(i);
     if(!integralView(r.name))look(r,home(r.name,box,r.width/r.height));
   }
 }
 function snap(info,w,h,mode,transparent){
   if(lost||off)throw Error('Graphics context unavailable');
   return frame(renderer,world,cameraFor(info,w/h),groups,w,h,mode,transparent,sceneData.background);
 }
 function capture(view='camera',w=512,h=768,mode='color',transparent=false){
   const data=typeof view==='string'?homeView(view,w/h):view;
   return snap(data,w,h,mode,transparent);
 }
 function thumbnail(region='tummy',width=160,height=132){
   const g=active(),r=regionFor(region);
   const box=g?regionBounds(b,g,r):cameraBox();
   const view=['tummy','chest','hip'].includes(r)?'side':'front';
   const data=home(view,box,width/height);
   data.orthoHeight*=1.24;
   return snap(data,width,height,'color',true);
 }
 function contextLost(e){
   e.preventDefault();lost=true;input.cancel();
   callbacks.onError?.(document.documentElement.lang==='ru'?'Связь с видеокартой прервана. Сцена сохранена в памяти.':'Graphics interrupted. Scene retained in memory.');
 }
 function restored(){lost=false;invalidate();callbacks.onRestored?.()}
 canvas.addEventListener('webglcontextlost',contextLost);
 canvas.addEventListener('webglcontextrestored',restored);
 const resize=new ResizeObserver(()=>invalidate(false));
 resize.observe(container);
 function dispose(){
   if(off)return;
   off=true;revision++;
   glbController?.abort();
   cancelAnimationFrame(refresh);
   rigPick.stop();for(const g of templates.values())disposeObject(g);templates.clear();
   input.dispose();ctx.pose.dispose();resize.disconnect();
   overlay?.dispose();disposeObject(world);groups.clear();
   canvas.removeEventListener('webglcontextlost',contextLost);
   canvas.removeEventListener('webglcontextrestored',restored);
   levels.dispose();renderer.dispose();renderer.forceContextLoss();canvas.remove();
 }
 try{mount(sceneData)}catch(error){dispose();throw error}
 return {setScene,configure,focus,
   selectJoint:ctx.pose.select,selectedJoint:ctx.pose.value,
   bodyContact(id,joint,zone){
     const actor=sceneData.objects.find(o=>o.id===id);
     if(!actor||!isBody(actor)||isLocked(actor,'pose')||actor.pins?.[joint])return {ok:false};
     const object=structuredClone(actor);
     const result=setBodyContact(b,sceneData,groups,object,joint,zone);
     return result.ok||Number.isFinite(result.gap)?{...result,object}:result;
   },
   jointPositions(id=cfg.id){
     const result=groups.get(id)?.userData.result;
     return Object.fromEntries(Object.entries(result?.joints??{}).map(([k,p])=>[k,p.toArray()]));
   },
   imprint(id=cfg.id){return groups.get(id)?.userData.imprint?.()},
   cloth(id=cfg.id){return groups.get(id)?.userData.fabric},
   rigInfo(id=cfg.id){return structuredClone(groups.get(id)?.userData.rig)},rigTool:rigPick.start,
   glb(provenance){return bakeGLB(groups,provenance)},
   pose(w,h){return poseData(b,groups,sceneData.camera,w,h)},
   pin(joint,kind='surface',id=cfg.id,targetId){return attach(b,sceneData,groups,id,joint,kind,targetId)},
   warnings(id=cfg.id){return groups.get(id)?.userData.result?.warnings.slice()??[]},
   reset(){views.clear();invalidate()},
   zoom(factor,index){const r=activeRect(index);look(r,zoomed(desc(r),factor))},
   begin:input.begin,confirm:input.confirm,cancel(){rigPick.stop();input.cancel()},dispose,thumbnail,capture,
   tape(key,id=cfg.id){return tape(b,groups.get(id),key)?.value},
   framed(aspect){return home('front',cameraBox(),aspect)},
   cropped(aspect){
     const camera=cameraFor(sceneData.camera,aspect),outside=[],point=new T.Vector3();
     for(const [id,g] of groups){
       if(!g.visible||['floor','wall'].includes(sceneData.objects.find(o=>o.id===id)?.kind))continue;
       g.traverseVisible(o=>{
         if(!o.isMesh||outside.includes(id))return;
         const arr=o.geometry.attributes.position;
         for(let j=0;j<arr.count;j++){
           point.fromBufferAttribute(arr,j).applyMatrix4(o.matrixWorld).project(camera);
           if(Math.max(Math.abs(point.x),Math.abs(point.y),Math.abs(point.z))>1){outside.push(id);break}
         }
       })
     }
     return outside
   },
   measure(id=cfg.id){return measureObject(b,groups.get(id))},
   testMeasure(o,key,stance){
     const clone={...o,...stance,params:o.params,scale:o.scale,sculpt:o.sculpt,pins:{}};
     const result=shapeForMeasure(b,clone);
     applySculpt(b,result.v,o.sculpt,clone);
     return dimensions(b,result.v,o.scale)[key]??tape(b,{userData:{result},scale:new T.Vector3(...o.scale)},key)?.value
   },
   getViews(){return structuredClone(Object.fromEntries([...views].filter(([key])=>key!=='camera')))},
   restoreViews(map){
     const valid=new Map(),vec=v=>Array.isArray(v)&&v.length===3&&v.every(x=>Number.isFinite(x)&&Math.abs(x)<10000);
     for(const [name,value] of Object.entries(map??{})){
       if(!['front','side','left','right','back','top','bottom','three','threeQuarter'].includes(name))continue;
       if(!vec(value?.position)||!vec(value?.target)||!vec(value?.up)||!['orthographic','perspective'].includes(value?.projection))continue;
       try{
         cameraFor(value,1);
         valid.set(name,structuredClone(value));
       }catch{}
     }
     views.clear();
     for(const [name,value] of valid)views.set(name,value);
     invalidate(false)
   },
   getCamera(index=ctx.active){return structuredClone(desc(activeRect(index)))},
   renderData(width=1024,height=1024,transparent=false){return renderData(sceneData,groups,width,height,transparent)}
 };
}
