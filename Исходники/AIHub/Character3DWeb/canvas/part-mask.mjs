import * as T from 'three';
import {regionAt} from './schema.mjs';
// Landmark bands are on the immutable adult template, never the bent pose.
export function covers(b,i,region,side){
 if(i<0||i>=b.n)return false;
 const x=b.a.base[i*3],y=b.a.base[i*3+1],r=b.f.r[i],ax=Math.abs(x);
 if(side==='left'&&x<0||side==='right'&&x>0)return false;
 const zone=regionAt(b,i),front=y<-.09;
 switch(region){
   case 'build':return zone!=='head';
   case 'height':return zone!=='head';
   case 'head':return zone==='head'&&!(front&&r>58&&r<149)&&!(ax>.061&&r>69&&r<119);
   case 'hand':return zone==='arm'&&r>=464;
   case 'arm':return zone==='arm'&&r<464;
   case 'nose':return front&&ax<.023&&r>76&&r<109;
   case 'mouth':return front&&ax<.034&&r>=109&&r<=125;
   case 'chin':return front&&ax<.038&&r>125&&r<149;
   case 'eyes':return front&&ax>.012&&ax<.055&&r>70&&r<=88;
   case 'brows':return front&&ax>.012&&ax<.061&&r>58&&r<=70;
   case 'cheeks':return front&&ax>=.023&&r>88&&r<119;
   case 'ears':return ax>.061&&r>69&&r<119&&y>=-.09;
   default:return zone===region
 }
}
const cache=new WeakMap();
const valid=new Set(['build','height','hand','arm','nose','mouth','chin','eyes','brows','cheeks','ears','head',
  'shoulder','chest','tummy','waist','hip','thigh','shin']);
export function selectionMask(b,region,side){
 if(!valid.has(region)||!['both','left','right'].includes(side))throw Error('Unsupported part mask');
 const key=region+'_'+side;
 if(!cache.has(b))cache.set(b,new Map());
 const stored=cache.get(b);
 if(stored.has(key))return stored.get(key);
 const tri=b.a.tri,mask=Float32Array.from({length:b.n},(_,i)=>+covers(b,i,region,side));
 const inner=mask.slice();
 const sum=new Float32Array(b.n),count=new Uint32Array(b.n);
 for(let pass=0;pass<4;pass++){
   count.fill(0);sum.fill(0);
   for(let j=0;j<tri.length;j++){
     const a=tri[j],c=tri[j%3===2?j-2:j+1];
     if(a>=b.n||c>=b.n)continue;
     count[a]++;count[c]++;sum[a]+=mask[c];sum[c]+=mask[a];
   }
   for(let j=0;j<mask.length;j++)if(count[j])mask[j]=.5*(mask[j]+sum[j]/count[j]);
 }
 for(let i=0;i<mask.length;i++)mask[i]*=inner[i];
 stored.set(key,mask);
 return mask
}
export function previewMask(b,skin,selection){
 const {region,side}=selection,p=skin.userData.body,mask=selectionMask(b,region,side);
 const colors=new Float32Array(p.length*3),base=new T.Color('#9c988e'),highlight=new T.Color('#23efff'),tint=new T.Color();
 for(let i=0;i<p.length;i++)tint.copy(base).lerp(highlight,mask[p[i]]??0).toArray(colors,i*3);
 skin.geometry.setAttribute('color',new T.BufferAttribute(colors,3));
 for(const m of [].concat(skin.material)){
   m.color.set('#ffffff');m.vertexColors=true;m.needsUpdate=true;
 }
}
