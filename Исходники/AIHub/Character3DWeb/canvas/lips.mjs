import {BufferAttribute} from 'three';
import {smooth} from './posture.mjs';

// Keep this field on the undistorted adult mesh. The old lip material boundary
// crosses the lower lip, so both sides must sample the same continuous field.
const masks=new WeakMap();
// Isolate the inner mouth by connectivity. A box alone would also catch the
// outer jaw. Without this shade a sliver of lit skin shows between the lips.
function innerMouth({a:{base,tri},n}){
 const links=new Map();
 let origin,nearest=Infinity;
 for(let i=0;i<n;i++){
   const k=i*3,x=base[k],y=base[k+1],z=base[k+2]-1.489;
   if(Math.abs(x)>.045||y<-.134||y>-.028||Math.abs(z)>.035)continue;
   links.set(i,[]);
   const d=x*x+(y+.043)**2+z*z;
   if(d<nearest){nearest=d;origin=i}
 }
 for(let i=0;i<tri.length;i+=3){
   const a=tri[i],b=tri[i+1],c=tri[i+2];
   if(!links.has(a)||!links.has(b)||!links.has(c))continue;
   links.get(a).push(b,c);links.get(b).push(a,c);links.get(c).push(a,b);
 }
 const inner=new Set();
 if(nearest<.005**2)inner.add(origin);
 for(const id of inner)for(const child of links.get(id))inner.add(child);
 return inner;
}

function lipMask(b){
 if(masks.has(b))return masks.get(b);
 const mask=[],base=b.a.base;
 for(const i of innerMouth(b))mask.push({k:3*i,inside:true});
 for(let i=0;i<b.n;i++){
   const k=i*3,x=Math.abs(base[k])*1000,y=base[k+1]*1000,z=base[k+2]*1000;
   if(x>24||y>-134||z<1475||z>1505)continue;
   // Millimetres in the fitted template. The mouth cleft rises towards
   // the corners and the upper border has a shallow central notch.
   const r=x/22.5;
   const seam=1489+1.6*smooth(r,.02,.47)-1.2*smooth(r,.6,1);
   const bow=Math.exp(-.5*((r-.29)/.153)**2);
   const top=seam+(10.1+1.9*bow)*(1-r**1.8);
   const bottom=seam-10.5*(1-r**2.65);
   const amount=smooth(z-bottom,-2.1,2.4)*smooth(top-z,-1.7,1.9)
      *smooth(x,23.5,19.8)*smooth(y,-131,-136);
   if(amount>0)mask.push({k,amount,lower:smooth(z-seam,1.2,-2.5)});
 }
 masks.set(b,mask);
 return mask;
}

export function tintLips(b,geo,slots,mats){
 const skin=mats[slots.indexOf('base')],lip=mats[slots.indexOf('lip')];
 const {r,g,b:blue}=skin.color;
 const rgb=new Float32Array(geo.attributes.position.count*3);
 for(let k=0;k<rgb.length;k+=3){
   rgb[k]=r;rgb[k+1]=g;rgb[k+2]=blue;
 }
 // Linear RGB, derived from the chosen complexion. Retain more light on
 // the lower lip and ease the pigment out over several vertex rings.
 for(const {k,amount,lower,inside} of lipMask(b)){
   if(inside){
     rgb[k]=r*.12;rgb[k+1]=g*.058;rgb[k+2]=blue*.085;
     continue;
   }
   rgb[k]=r*(1-amount*(.235-.13*lower));
   rgb[k+1]=g*(1-amount*(.56-.12*lower));
   rgb[k+2]=blue*(1-amount*(.50-.135*lower))+r*amount*.04;
 }
 geo.setAttribute('color',new BufferAttribute(rgb,3));
 for(const m of [skin,lip]){
   m.color.setRGB(1,1,1);
   m.roughness=skin.roughness;
   m.vertexColors=true;
   m.userData.faceTint=true;
 }
}
