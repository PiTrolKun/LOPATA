import {Vector3} from 'three';
import {clamp,smooth} from './posture.mjs';
import {fabricSettings,localForce,simulate} from './fabric.mjs';

// Horizontal cuts around the pelvis and cuts normal to the thighs meet at
// a rotating section through the hip bend. One loop encloses both legs.
const N=64,rows=24;
const dirs=Array.from({length:N},(_,i)=>[Math.cos(2*Math.PI*i/N),Math.sin(2*Math.PI*i/N)]);
const vertices=Uint32Array.from({length:(rows+1)*N},(_,i)=>i);
const meshEdges=[];
for(const i of vertices){
 const next=i%N===N-1?i-N+1:i+1;
 meshEdges.push(i,next);
 if(i<rows*N)meshEdges.push(i,i+N,i,next+N,next,i+N);
}
const links=new Uint32Array(meshEdges);
const metric=(x,fallback)=>Number.isFinite(x)?clamp(x,0,1):fallback;
function axes(joints,sitting){
 const hip=joints.hipL.clone().lerp(joints.hipR,.5);
 const across=joints.hipL.clone().sub(joints.hipR).normalize();
 const down=sitting?new Vector3(0,0,-1):joints.kneeL.clone().lerp(joints.kneeR,.5).sub(hip).normalize();
 const front=down.clone().cross(across).normalize();
 down.crossVectors(across,front).normalize();
 return {hip,across,down,front};
}
function edges(b){
 const result=[],tri=b.a.tri;
 for(let j=0;j<tri.length;j++){
   const i=tri[j],k=tri[j%3===2?j-2:j+1];
   if(i>=k||k>=b.n||b.f.limb[i]>.4||b.f.limb[k]>.4||
      b.f.r[i]<325||b.f.r[i]>742)continue;
   result.push(i,k);
 }
 return new Uint32Array(result);
}
// A convex support envelope bridges the gap between thighs. The distance
// measured for each plane is a lower bound for all drape and fold controls.
function section(b,v,center,dir,x,y){
 const e=b.skirtEdges??=edges(b);
 const dist=b.skirtDistances??=new Float32Array(b.n);
 const offsets=[],p=new Vector3(),q=new Vector3();
 for(let i=0;i<b.n;i++)dist[i]=p.fromArray(v,3*i).sub(center).dot(dir);
 for(let j=0;j<e.length;j+=2){
   const a=e[j],c=e[j+1];
   if((dist[a]<0)===(dist[c]<0))continue;
   p.fromArray(v,3*a).lerp(q.fromArray(v,3*c),dist[a]/(dist[a]-dist[c])).sub(center);
   offsets.push(p.dot(x),p.dot(y));
 }
 return dirs.map(([u,w])=>{
   let h=.015;
   for(let j=0;j<offsets.length;j+=2)h=Math.max(h,u*offsets[j]+w*offsets[j+1]);
   return h;
 });
}
export function skirt(b,result,o,settings,supports=[]){
 const sit=o.pose==='sit',s=settings.skirt;
 const {hip,across,down,front}=axes(result.joints,sit);
 const f=fabricSettings(s.fabric),force=localForce(o,f);
 const clearance=(f.thickness+f.gap)*.001;
 const strength=metric(s.drape,.62);
 const under=settings.jacket&&s.layer!=='over';
 const room=.007+.012*(1-metric(s.fit,.5));
 const length=metric(s.length,.64),flare=metric(s.flare,.38),pleats=metric(s.pleats,.35);
 const scale=clamp(hip.distanceTo(result.joints.kneeL)/.38,.50,1.7);
 const positions=new Float32Array((rows+1)*N*3),buckets=[[],[]];
 const normalField=positions.slice(),base=positions.slice(),motion=new Float32Array(vertices.length),manual=motion.slice();
 for(let row=0;row<=rows;row++){
   const t=row/rows;
   const a=sit?clamp((row-2)/12,0,1)*Math.PI/2:0;
   const dir=down.clone().multiplyScalar(Math.cos(a)).addScaledVector(front,Math.sin(a));
   const radial=front.clone().multiplyScalar(Math.cos(a)).addScaledVector(down,-Math.sin(a));
   const center=hip.clone();
   if(sit){
     center.addScaledVector(front,.124*scale).addScaledVector(down,-.124*scale).addScaledVector(radial,-.124*scale)
       .addScaledVector(down,Math.min(0,row-2)*.012*scale)
       .addScaledVector(front,Math.max(0,row-14)*(.005+.014*length)*scale);
   }else center.addScaledVector(down,(-.148+t*(.304+.174*length))*scale);
   const h=section(b,result.v,center,dir,across,radial);
   for(let k=0;k<N;k++){
     const [u,w]=dirs[k];
     let r=Infinity;
     for(let j=0;j<N;j++){
       const dot=dirs[j][0]*u+dirs[j][1]*w;
       if(dot>.01)r=Math.min(r,(h[j]+clearance)/dot);
     }
     const normal=across.clone().multiplyScalar(u).addScaledVector(radial,w);
     const wave=(1+Math.cos(Math.PI*k/4+t*.6))*.5;
     const slack=(.072*flare+.018*pleats*wave)*smooth(t,.18,1);
     const side=sit?Math.abs(u)**2:.98;
     const overlap=settings.jacket&&!under?smooth(t,.54,.23)*(.037+metric(settings.fabric?.gap/22,.15)*.01):0;
     const extra=side*slack+overlap+room*smooth(t,.03,.45);
     const point=center.clone().addScaledVector(normal,r+extra);
     const hem=(u>0?f.hemL:f.hemR)*Math.abs(u);
     point.addScaledVector(dir,t*t*(.005*wave*pleats-.048*hem));
     if(sit&&row>=2){
       // A plane rotating across the lap may also meet the upper torso.
       // Keep that part of the free cloth below the waistband.
       const drop=point.dot(down)-hip.dot(down);
       point.addScaledVector(down,Math.max(0,-.116*scale-drop));
     }
     const id=row*N+k;
     point.toArray(positions,id*3);
     normal.toArray(normalField,id*3);
     point.addScaledVector(normal,-extra-clearance).toArray(base,id*3);
     motion[id]=smooth(t,.07,.87);
     manual[id]=.012*motion[id]*wave*Math.abs(u)*(u>0?f.creaseL:f.creaseR);
     if(!row)continue;
     const i=(row-1)*N+k,j=(row-1)*N+(k+1)%N;
     buckets[row===1||row===rows?1:0].push(i,j,i+N,j,j+N,i+N);
   }
 }
 const m={anchor:positions,vertices,edges:links,normal:normalField,rest:positions,base,motion,manual,clearance,room,strength,
   force,f,tag:['skirt-1',o.pose,o.rotation,o.scale,force,strength,f.friction,f.stiffness,f.stretch,f.thickness,f.gap]};
 return {...simulate(m,supports),buckets};
}
