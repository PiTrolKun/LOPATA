import * as T from 'three';
import {clamp} from './posture.mjs';

const facing={front:[0,-1,0],side:[-1,0,0],right:[-1,0,0],left:[1,0,0],back:[0,1,0],
  top:[0,0,1],bottom:[0,0,-1],threeQuarter:[-.67,-.74,.07],three:[-.67,-.74,.07]};
export function home(view,box,aspect=.62){
 const c=box?.getCenter(new T.Vector3())??new T.Vector3(0,0,.85);
 const size=box?.getSize(new T.Vector3())??new T.Vector3(.58,.42,1.7);
 const direction=new T.Vector3(...(facing[view]??facing.front)).normalize();
 const overhead=Math.abs(direction.z)>.999;
 const horizontal=Math.abs(direction.x)*size.y+Math.abs(direction.y)*size.x;
 const fit=overhead?Math.max(size.y,size.x/aspect):Math.max(size.z,horizontal/aspect);
 const orthoHeight=Math.max(.045,fit*1.16);
 const distance=Math.max(4,size.length()*1.35);
 return {position:c.clone().addScaledVector(direction,distance).toArray(),target:c.toArray(),
   up:overhead?[0,Math.sign(direction.z),0]:[0,0,1],projection:'orthographic',orthoHeight,
   fovY:40,near:.01,far:Math.max(distance*4,30)};
}
export function cameraFor(info,aspect){
 const {projection,position,target,up=[0,0,1],fovY=40,orthoHeight=2,near=.01,far=30}=info;
 if(![...position,...target,...up,fovY,orthoHeight,near,far].every(Number.isFinite)||orthoHeight<=0||near<=0||far<=near||fovY<=0||fovY>=180)
   throw Error('Invalid camera');
 const h=orthoHeight*.5,w=h*aspect;
 const cam=projection==='perspective'?new T.PerspectiveCamera(fovY,aspect,near,far):new T.OrthographicCamera(-w,w,h,-h,near,far);
 cam.up.fromArray(up);
 cam.position.fromArray(position);
 if(cam.position.distanceTo(new T.Vector3(...target))<1e-6)throw Error('Empty camera direction');
 cam.lookAt(...target);
 cam.updateMatrixWorld(true);
 return cam;
}
export function viewport(host,x,y,views){
 const {left,top,width,height}=host.getBoundingClientRect();
 const w=width/views.length;
 const index=clamp(Math.floor((x-left)/w),0,views.length-1);
 return {index,name:views[index],height,width:w,x:left+index*w,y:top};
}
export function cursor(r,clientX,clientY){return new T.Vector2((clientX-r.x)*2/r.width-1,1-(clientY-r.y)*2/r.height)}
export function shifted(desc,delta){
 const move=xyz=>new T.Vector3(...xyz).add(delta).toArray();
 return {...desc,position:move(desc.position),target:move(desc.target)};
}
export function orbit(desc,dx,dy){
 const center=new T.Vector3(...desc.target),eye=new T.Vector3(...desc.position).sub(center);
 const theta=Math.atan2(eye.x,-eye.y)-dx*.008;
 const phi=clamp(Math.asin(eye.z/eye.length())+dy*.008,-1.568,1.568);
 const v=new T.Vector3(Math.sin(theta)*Math.cos(phi),-Math.cos(theta)*Math.cos(phi),Math.sin(phi));
 return {...desc,position:center.addScaledVector(v,eye.length()).toArray(),up:[0,0,1]};
}
export function zoomed(desc,factor){
 if(desc.projection!=='perspective')return {...desc,orthoHeight:clamp(desc.orthoHeight/factor,.015,500)};
 const center=new T.Vector3(...desc.target),delta=new T.Vector3(...desc.position).sub(center);
 delta.setLength(clamp(delta.length()/factor,.015,500));
 return {...desc,position:center.add(delta).toArray()};
}
export function deltaAt(cam,r,point,dx,dy){
 const p=point.clone().project(cam);
 p.x+=dx*2/r.width;p.y-=dy*2/r.height;
 return p.unproject(cam).sub(point);
}
