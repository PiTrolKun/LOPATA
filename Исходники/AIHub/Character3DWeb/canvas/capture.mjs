import * as T from 'three';
import {validColor} from './schema.mjs';

const be=n=>Uint8Array.of(n>>>24,n>>>16,n>>>8,n);
const crc=Uint32Array.from({length:256},(_,c)=>{
 for(let j=0;j<8;j++)c=c&1?(c>>>1)^0xedb88320:c>>>1;
 return c>>>0;
});
function joined(arrays){
 const out=new Uint8Array(arrays.reduce((n,a)=>n+a.length,0));
 let k=0;
 for(const chunk of arrays){out.set(chunk,k);k+=chunk.length}
 return out;
}
function block(tag,data){
 const payload=joined([new TextEncoder().encode(tag),data]);
 let t=-1;
 for(const x of payload)t=(t>>>8)^crc[(t^x)&255];
 return joined([be(data.length),payload,be(~t)]);
}
// Canvas2D always writes RGB8. Pack linear depth as a real 16-bit grayscale PNG.
// Uncompressed DEFLATE blocks keep capture synchronous, including in an offline host.
export function depthPNG(rows,w,h){
 const raw=new Uint8Array(h*(2*w+1));
 for(let y=0;y<h;y++)for(let x=0;x<w;x++){
   const k=y*(2*w+1)+2*x+1,j=((h-y-1)*w+x)*4;
   raw[k]=rows[j];raw[k+1]=rows[j+1];
 }
 const blocks=[Uint8Array.of(0x78,1)];
 let a=1,b=0;
 for(let p=0;p<raw.length;p+=65535){
   const q=raw.subarray(p,p+65535),n=q.length;
   blocks.push(Uint8Array.of(p+n===raw.length?1:0,n,n>>8,~n,(~n)>>8),q);
   for(const v of q){a=(a+v)%65521;b=(b+a)%65521}
 }
 blocks.push(be((b<<16)|a));
 const data=joined([Uint8Array.of(137,80,78,71,13,10,26,10),
   block('IHDR',joined([be(w),be(h),Uint8Array.of(16,0,0,0,0)])),
   block('IDAT',joined(blocks)),block('IEND',new Uint8Array())]);
 const pieces=[];
 for(let i=0;i<data.length;i+=24576)pieces.push(btoa(String.fromCharCode(...data.subarray(i,i+24576))));
 return 'data:image/png;base64,'+pieces.join('');
}
function numeric(mode,camera,id){
 const value=mode==='id'?new T.Vector3((id>>>16)&255,(id>>>8)&255,id&255).divideScalar(255):new T.Vector3(1,1,1);
 return new T.ShaderMaterial({
   side:T.DoubleSide,
   uniforms:{clip:{value:new T.Vector2(camera.near,camera.far)},plain:{value}},
   vertexShader:`
    varying vec3 n;
    varying float d;
    void main(){
      vec4 v=modelViewMatrix*vec4(position,1.);
      n=normalMatrix*normal;
      d=-v.z;
      gl_Position=projectionMatrix*v;
    }`,
   fragmentShader:`
    varying vec3 n;
    varying float d;
    uniform vec2 clip;
    uniform vec3 plain;
    void main(){
       float z=1.+floor(clamp((d-clip.x)/(clip.y-clip.x),0.,1.)*65534.+.5);
       vec3 depth=vec3(floor(z/256.),mod(z,256.),0.)/255.;
       gl_FragColor=vec4(${mode==='depth'?'depth':mode==='normal'||mode==='normals'?'normalize(n)*.5+.5':'plain'},1.);
    }`
 });
}
function contour(img,w,h){
 const a=img.data;
 const solid=(x,y)=>x>=0&&y>=0&&x<w&&y<h&&a[4*(y*w+x)+3]!==0;
 for(let y=0;y<h;y++)for(let x=0;x<w;x++){
   const i=(y*w+x)*4;
   const edge=solid(x,y)&&(!solid(x+1,y)||!solid(x-1,y)||!solid(x,y+1)||!solid(x,y-1));
   a[i]=a[i+1]=a[i+2]=edge?29:255;
 }
 for(let i=3;i<a.length;i+=4)a[i]=255;
}
export function frame(renderer,world,camera,groups,w,h,mode,transparent,background){
 if(!Number.isInteger(w)||!Number.isInteger(h)||w<1||h<1||w*h>16777216||Math.max(w,h)>renderer.capabilities.maxTextureSize)
   throw Error('Unsupported output dimensions');
 const plain=['depth','normal','normals','id','parts','mask','outline','silhouette'].includes(mode);
 const target=new T.WebGLRenderTarget(w,h,{colorSpace:plain?T.NoColorSpace:T.SRGBColorSpace,samples:plain?0:Math.min(4,renderer.capabilities.maxSamples)});
 const save=renderer.getRenderTarget(),prior=renderer.getClearColor(new T.Color()),alpha=renderer.getClearAlpha(),scissor=renderer.getScissorTest();
 const restore=[],materials=[];
 try{
   renderer.setScissorTest(false);
   renderer.setRenderTarget(target);
   renderer.setClearColor(plain||transparent?0:validColor(background),mode==='outline'||transparent?0:1);
   let k=0,part=0;
   for(const group of groups.values()){
     ++k;
     if(mode==='parts'){
       group.traverse(o=>{
         if(!o.isMesh)return;
         restore.push([o,o.material]);
         const slot=()=>{const m=numeric('id',camera,++part);materials.push(m);return m};
         o.material=Array.isArray(o.material)?o.material.map(slot):slot()
       });
       continue
     }
     if(!plain&&mode!=='clay'&&mode!=='geometry')continue;
     const mat=plain?numeric(mode,camera,k):new T.MeshStandardMaterial({color:'#abb8c7',side:T.DoubleSide,roughness:.75});
     materials.push(mat);
     group.traverse(o=>{if(o.isMesh){restore.push([o,o.material]);o.material=mat}});
   }
   renderer.clear();
   renderer.render(world,camera);
   const pixels=new Uint8Array(4*w*h);
   renderer.readRenderTargetPixels(target,0,0,w,h,pixels);
   if(mode==='depth')return depthPNG(pixels,w,h);
   const canvas=document.createElement('canvas');
   canvas.width=w;canvas.height=h;
   const ctx=canvas.getContext('2d');
   const img=ctx.createImageData(w,h);
   for(let y=0;y<h;y++)img.data.set(pixels.subarray(4*y*w,4*(y+1)*w),4*(h-y-1)*w);
   if(mode==='outline')contour(img,w,h);
   ctx.putImageData(img,0,0);
   return canvas.toDataURL('image/png');
 }finally{
   for(const [obj,mat] of restore)obj.material=mat;
   materials.forEach(m=>m.dispose());
   renderer.setRenderTarget(save);
   renderer.setClearColor(prior,alpha);
   renderer.setScissorTest(scissor);
   target.dispose();
 }
}
