import {Box3,Euler,Quaternion,Vector3} from 'three';
import {clamp,smooth} from './posture.mjs';
import {clipGarment} from './clothContact.mjs';

export const fabricDefaults={
 mode:'live',direction:'down',wind:0,friction:.42,stiffness:.38,stretch:.43,
 thickness:2,gap:3,shortenL:0,shortenR:0,creaseL:0,creaseR:0,hemL:0,hemR:0,save:null
};
const axes={down:[0,0,-1],up:[0,0,1],left:[-1,0,0],right:[1,0,0],front:[0,-1,0],back:[0,1,0],none:[0,0,0]};
const limits={wind:[-1,1],thickness:[1,8],gap:[1,22],hemL:[-1,1],hemR:[-1,1],creaseL:[-1,1],creaseR:[-1,1]};
export function fabricSettings(raw={}){
 const state={...fabricDefaults,...raw};
 if(!['live','fixed','off'].includes(state.mode)||!Object.hasOwn(axes,state.direction))throw Error('Cloth mode');
 for(const k in fabricDefaults)if(typeof fabricDefaults[k]==='number'){
   if(!Number.isFinite(state[k]))throw Error('Cloth settings');
   state[k]=clamp(state[k],...(limits[k]??[0,1]));
 }
 return state;
}

// Compile the topology once per cut. Only work on the garment's own vertices,
// including split edges where a cuff or a trim strip crosses a triangle.
function graph(b,pattern){
 const map=new Map(),vertices=[],edges=[],seen=new Set(),size=pattern.source.length;
 function local(i){
   if(!map.has(i)){map.set(i,vertices.length);vertices.push(i)}
   return map.get(i);
 }
 for(const ids of pattern.buckets){
   for(let j=0;j<ids.length;j++){
     const a=local(ids[j]),c=local(ids[j%3===2?j-2:j+1]);
     const pair=Math.min(a,c)*size+Math.max(a,c);
     if(a!==c&&!seen.has(pair)){seen.add(pair);edges.push(a,c)}
   }
 }
 const coords=new Float32Array(b.N*3);
 for(let i=0;i<b.n;i++)coords.set([b.f.r[i],b.f.limb[i],b.a.base[i*3]],3*i);
 return {vertices,edges:new Uint32Array(edges),coords:pattern.fit(coords)};
}

export function localForce(o,f){
 const orientation=new Quaternion().setFromEuler(new Euler(...o.rotation.map(t=>t*Math.PI/180))).invert();
 const g=new Vector3(...axes[f.direction]).multiplyScalar((f.gravity??o.gravity)?1:0);
 g.x+=f.wind;
 g.applyQuaternion(orientation);
 return g.toArray().map((x,i)=>x/clamp(o.scale[i],.25,4));
}
// Smooth the support normals around small details like a navel before
// offsetting the fabric. Keep the underlying body surface untouched.
function supportNormals(n,vertices,edges){
 const result=new Float32Array(3*vertices.length),sums=result.slice();
 vertices.forEach((v,i)=>{for(let q=0;q<3;q++)result[i*3+q]=n[v*3+q]});
 for(let pass=0;pass<4;pass++){
   sums.set(result);
   for(let j=0;j<edges.length;j+=2){
     const a=3*edges[j],b=3*edges[j+1];
     for(let q=0;q<3;q++){
       sums[a+q]+=result[b+q];
       sums[b+q]+=result[a+q];
     }
   }
   for(let k=0;k<sums.length;k+=3){
     const length=Math.hypot(sums[k],sums[k+1],sums[k+2]);
     if(length>1e-7)for(let q=0;q<3;q++)result[k+q]=sums[k+q]/length;
   }
 }
 return result;
}
function relaxCut(rest,base,normal,edges,clearance,vertices,sourceCount){
 const acc=rest.slice(),degree=new Uint16Array(rest.length/3);
 for(const i of edges)degree[i]++;
 for(let pass=0;pass<4;pass++){
   acc.fill(0);
   for(let j=0;j<edges.length;j+=2){
     const a=3*edges[j],b=3*edges[j+1];
     for(let q=0;q<3;q++){
       acc[a+q]+=rest[b+q];
       acc[b+q]+=rest[a+q];
     }
   }
   for(let k=0;k<rest.length;k+=3){
     const d=degree[k/3];
     if(!d)continue;
     // Relax only the depth of newly cut seam vertices so that a trim strip
     // cannot slide toward the centre of the adjacent triangles.
     const seam=vertices[k/3]>=sourceCount;
     let gap=0,depth=0;
     for(let j=k;j<k+3;j++){
       if(seam)depth+=(acc[j]/d-rest[j])*normal[j];
       else rest[j]+=.45*(acc[j]/d-rest[j]);
       gap+=(rest[j]-base[j])*normal[j];
     }
     for(let j=k;j<k+3;j++)rest[j]+=Math.max(clearance-gap,.47*depth)*normal[j];
   }
 }
}
const distance=(v,i,j)=>Math.hypot(v[i]-v[j],v[i+1]-v[j+1],v[i+2]-v[j+2]);
function input(b,v,norm,pattern,o,g,f){
 const {vertices,edges,coords}=pattern.net??=graph(b,pattern);
 const anchor=pattern.fit(v),n=supportNormals(pattern.fit(norm.subarray(0,v.length)),vertices,edges);
 const size=vertices.length,vector=()=>new Float32Array(3*size);
 const normal=vector(),rest=vector(),base=vector(),motion=new Float32Array(size),manual=new Float32Array(size);
 const clearance=(f.thickness+f.gap)*.001;
 const room=.018*(1-clamp(g.fit,0,1)),strength=clamp(g.drape,0,1);
 const width=measureWidths(vertices,coords,anchor);
 const cut=Array.isArray(g.keepWidth)&&g.keepWidth.length===3&&g.keepWidth.every(Number.isFinite)?g.keepWidth:null;
 const ease=width.map((w,i)=>cut?clamp((cut[i]-w)*.5,-room,.065):0);
 for(let i=0;i<size;i++){
   const k=3*i,j=3*vertices[i];
   const r=coords[j],arm=smooth(coords[j+1],.35,.61),x=coords[j+2];
   const atSeam=smooth(r,196,243);
   const pin=g.pinned?smooth(r,458,405):1;
   const zip=f.fastened===true&&x>-.008&&x<.008&&b.a.base[pattern.source[vertices[i]]*3+1]<-.03;
   motion[i]=zip?0:atSeam*((1-arm)*pin+arm);
   const crease=smooth(r,243,305)*smooth(r,451,350);
   const phase=r*.289+Math.sin(r*.102+x*48)*.62+anchor[j]*26+anchor[j+1]*17;
   const waves=.5+.5*Math.sin(phase);
   const low=smooth(r,278,355),high=smooth(r,355,433);
   const reserve=(ease[0]*(1-low)+ease[1]*(low-high)+ease[2]*high)*(1-arm)*atSeam;
   const offset=clearance+room+reserve+.010*clamp(g.folds,0,1)*waves*crease;
   manual[i]=(x>0?f.creaseL:f.creaseR)*arm*crease*.008*waves;
   const length=Math.hypot(n[k],n[k+1],n[k+2]);
   if(!Number.isFinite(length)||length<1e-7)throw Error('Cloth normal');
   for(let q=0;q<3;q++){
     base[k+q]=anchor[j+q];
     normal[k+q]=n[k+q]/length;
     rest[k+q]=base[k+q]+normal[k+q]*offset;
   }
 }
 relaxCut(rest,base,normal,edges,clearance,vertices,b.N);
 return {anchor,vertices,edges,normal,rest,base,motion,manual,clearance,room,strength,width,
   tight:!!cut&&width.some((w,i)=>w-cut[i]>2*room+.0005),
   force:localForce(o,f),f,tag:[pattern.signature,o.pose,o.rotation,o.scale,!!o.gravity,!!g.pinned,g.fit,g.folds,g.drape,
      f.friction,f.stiffness,f.stretch,f.thickness,f.gap,f.wind,f.direction,
      ...(f.fastened===true||typeof f.gravity==='boolean'?[!!f.fastened,f.gravity??null]:[])]};
}

function measureWidths(vertices,coords,anchor){
 const lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity];
 for(const i of vertices){
   const k=i*3,r=coords[k];
   if(coords[k+1]>.32)continue;
   const j=Math.abs(r-278)<15?0:Math.abs(r-355)<15?1:Math.abs(r-414)<20?2:-1;
   if(j<0)continue;
   lo[j]=Math.min(lo[j],anchor[k]);
   hi[j]=Math.max(hi[j],anchor[k]);
 }
 return hi.map((x,j)=>Number.isFinite(x)?x-lo[j]:0);
}

// Fixed-time position constraints on the triangulated fabric. A local tangent
// plane retains a gap to the inner garment, even with gravity off. This is a
// contact approximation, not a global cloth self-collision detector.
function solver(m){
 const {edges,normal,rest,base,motion,clearance,room,strength,force,f}=m;
 const x=rest.slice(),prior=rest.slice(),length=new Float32Array(edges.length/2);
 for(let i=0;i<edges.length;i+=2)length[i/2]=distance(rest,3*edges[i],3*edges[i+1]);
 const dt=1/60,a=9.81*dt*dt*strength,stiff=.9-.56*f.stretch;
 const hold=.028+.16*f.stiffness+.07*f.friction;
 function step(){
   for(let j=0;j<x.length;j++){
     const old=x[j];
     const velocity=(old-prior[j])*(.84-.38*f.friction);
     x[j]+=motion[Math.floor(j/3)]*(velocity+force[j%3]*a)-hold*(old-rest[j]);
     prior[j]=old;
   }
   for(let pass=0;pass<3;pass++){
     for(let i=0;i<edges.length;i+=2){
       const left=edges[i],right=edges[i+1],l=3*left,r=3*right;
       const mass=motion[left]+motion[right];
       if(mass===0)continue;
       const d=distance(x,l,r);
       if(d<1e-8)continue;
       const w=stiff*(d-length[i/2])/(d*mass);
       for(let q=0;q<3;q++){
         const adjust=(x[l+q]-x[r+q])*w;
         x[l+q]-=adjust*motion[left];
         x[r+q]+=adjust*motion[right];
       }
     }
     for(let i=0;i<motion.length;i++){
       const k=3*i;
       let h=0,drift=0;
       for(let j=k;j<k+3;j++){h+=(x[j]-base[j])*normal[j];drift+=(x[j]-rest[j])**2}
       if(!Number.isFinite(drift)||drift>.25)throw Error('Unstable cloth');
       const radius=(.005+1.6*room)*motion[i]*(1-.55*f.friction);
       const limit=drift>radius*radius?radius/Math.sqrt(drift):1;
       for(let j=k;j<k+3;j++)x[j]=rest[j]+limit*(x[j]-rest[j]+Math.max(0,clearance-h)*normal[j]);
     }
   }
 }
 return {x,step};
}
function stamp(m){
 let h=2166136261;
 const push=n=>{h=Math.imul(h^n,16777619)};
 for(const c of JSON.stringify(m.tag))push(c.charCodeAt(0));
 for(const k of m.vertices)push(k);
 for(const x of m.rest)push(Math.round(x*1e5));
 return (h>>>0).toString(16);
}
// Exact float32 coordinates in bounded chunks (also accepted by the project
// manifest's maximum string size). A fixed frame never needs a solver replay.
const block=4096;
function store(m,x){
 const chunks=[],bytes=new Uint8Array(x.buffer);
 for(let i=0;i<bytes.length;i+=block)chunks.push(btoa(String.fromCharCode(...bytes.subarray(i,i+block))));
 return {v:1,stamp:stamp(m),chunks};
}
function load(m,save){
 if(save?.v!==1||save.stamp!==stamp(m))return null;
 const x=new Float32Array(m.rest.length),bytes=new Uint8Array(x.buffer);
 const chunks=save.chunks;
 if(!Array.isArray(chunks)||chunks.length!==Math.ceil(bytes.length/block))return null;
 try{
   for(let i=0;i<chunks.length;i++){
     if(typeof chunks[i]!=='string'||chunks[i].length>5464)return null;
     const s=atob(chunks[i]),offset=i*block;
     if(s.length!==Math.min(block,bytes.length-offset))return null;
     for(let j=0;j<s.length;j++)bytes[offset+j]=s.charCodeAt(j);
   }
 }catch{return null}
 for(let i=0;i<x.length;i++)if(!Number.isFinite(x[i])||Math.abs(x[i]-m.rest[i])>.05)return null;
 return x;
}
function apply(m,x){
 const {anchor,vertices,normal,manual,base,clearance}=m;
 const out=anchor.slice();
 for(let i=0;i<vertices.length;i++){
   let height=0;
   for(let j=i*3;j<i*3+3;j++)height+=(x[j]-base[j])*normal[j];
   const shift=Math.max(clearance-height,manual[i]);
   for(let q=0;q<3;q++)out[vertices[i]*3+q]=x[i*3+q]+shift*normal[i*3+q];
 }
 return out;
}
async function bake(m,signal,progress){
 signal?.throwIfAborted();
 if(!m.strength||!m.force.some(Boolean))return store(m,m.rest);
 const {step,x}=solver(m);
 for(let i=0;i<36;i++){
   signal?.throwIfAborted();step();
   if(i%3===2){progress?.((i+1)/36);await new Promise(r=>setTimeout(r,0))}
 }
 signal?.throwIfAborted();
 return store(m,x);
}
export function drape(b,v,norm,pattern,o,g,f,supports=[]){
 return simulate(input(b,v,norm,pattern,o,g,f),supports);
}
export function simulate(m,supports=[]){
 const {f}=m;
 // Include local transforms only for obstacles close enough to affect the
 // garment. Camera, material colours and hidden pressure markers do not age it.
 if(supports.length){
   const box=new Box3().setFromArray(m.rest).expandByScalar(.055);
   for(const s of supports)if(s.box.intersectsBox(box))
     m.tag.push([s.id,s.sphere,s.half.toArray(),s.local.elements.map(x=>Math.round(x*1e6))]);
 }
 const fixed=f.save&&load(m,f.save);
 let x=m.rest;
 if(f.mode==='live'&&m.strength>0&&m.force.some(Boolean)){
   const quick=solver(m);
   for(let n=0;n<3;n++)quick.step();
   x=quick.x;
 }else if(f.mode==='fixed'&&fixed)x=fixed;
 const positions=apply(m,x);
 const contact=clipGarment(m,positions,supports);
 let sum=0;
 m.vertices.forEach((v,i)=>{sum+=positions[v*3+2]-m.rest[i*3+2]});
 return {positions,fabric:{
   width:m.width,tight:m.tight,contact,
   deltaZ:sum/m.vertices.length,
   stale:!!f.save&&!fixed,valid:!!fixed,count:m.vertices.length,
   bake:(signal,progress)=>bake(m,signal,progress)
 }};
}
