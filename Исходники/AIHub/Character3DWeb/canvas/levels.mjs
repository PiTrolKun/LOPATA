import * as T from 'three';

// Only swap display geometry within a draw call. Measurements, picking, exports,
// revision data and the detail under sculpt strokes always use the full surface.
function proxyLayout(b){
 if(b.proxyLayout)return b.proxyLayout;
 const lookup=new Map(),vertices=new Uint32Array(b.n),counts=[];
 for(let i=0;i<b.n;i++){
   const k=i*3,base=b.a.base;
   const cell=b.f.r[i]<158?.011:b.f.limb[i]>.47&&b.f.r[i]>456?.008:.017;
   const id=[cell,Math.round(base[k]/cell),Math.round(base[k+1]/cell),Math.round(base[k+2]/cell)].join('/');
   let index=lookup.get(id);
   if(index===undefined){index=counts.length;lookup.set(id,index);counts.push(0)}
   counts[index]++;vertices[i]=index;
 }
 const triangles=[];
 for(let i=0;i<b.body.length;i+=3){
   const a=vertices[b.body[i]],c=vertices[b.body[i+1]],d=vertices[b.body[i+2]];
   if(a!==c&&c!==d&&a!==d)triangles.push(a,c,d);
 }
 return b.proxyLayout={vertices,counts,triangles};
}
const proxies=new WeakMap();
function proxy(b,g){
 const s=g.userData.skin.geometry;
 if(proxies.has(s))return proxies.get(s);
 const {counts,triangles,vertices}=proxyLayout(b);
 const geom=new T.BufferGeometry(),v=g.userData.result.v;
 const points=new Float32Array(counts.length*3);
 for(let i=0;i<b.n;i++){
   const j=vertices[i],factor=1/counts[j];
   for(let axis=0;axis<3;axis++)points[j*3+axis]+=factor*v[i*3+axis];
 }
 geom.setAttribute('position',new T.BufferAttribute(points,3));
 geom.setIndex(triangles);geom.computeVertexNormals();
 s.addEventListener('dispose',()=>geom.dispose());
 proxies.set(s,geom);return geom;
}
export function displayLevels(b){
 const mannequin=new T.MeshStandardMaterial({color:'#86abc5',metalness:.08,roughness:.72,side:T.DoubleSide});
 const clay=new T.MeshStandardMaterial({color:'#aab9cf',roughness:.87,side:T.DoubleSide});
 return {
   use(groups,level,sculptId=null){
     const prior=[];
     for(const g of groups.values()){
       if(!g.visible)continue;
       if(sculptId&&g.userData.id===sculptId&&g.userData.skin){
         // Only the working view changes. Keep the high resolution mesh for picking.
         for(const node of g.children){
           if(node.userData.site)continue;
           prior.push([node,node.material,node.geometry,node.visible]);
           if(node===g.userData.skin)node.material=clay;
           else node.visible=false;
         }
       }else if(level===0&&g.userData.skin){
         for(const node of g.children){
           if(node===g.userData.skin){
             prior.push([node,node.material,node.geometry,node.visible]);
             const simple=proxy(b,g);
             node.geometry=simple;
             node.material=mannequin;
           }else if(!node.userData.site){
             prior.push([node,node.material,node.geometry,node.visible]);
             node.visible=false;
           }
         }
       }else if(level===2)g.traverseVisible(node=>{
         if(node.isMesh&&!node.userData.site){
           prior.push([node,node.material,node.geometry,node.visible]);node.material=clay
         }
       })
     }
     return ()=>{for(const [node,mat,geo,visible] of prior){node.material=mat;node.geometry=geo;node.visible=visible}};
   },
   dispose(){mannequin.dispose();clay.dispose()}
 }
}
