import {cat} from './quadruped.mjs';
import * as T from 'three';
import {mesh,material} from './actors.mjs';
function props(g,o){
 const m=material(o.color);
 const slab=(x,y,z,sx,sy,sz)=>mesh(g,o.kind,new T.BoxGeometry(sx,sy,sz),m,[x,y,z]);
 switch(o.kind){
   case 'sphere': mesh(g,'sphere',new T.SphereGeometry(.2,48,32),m); break;
   case 'chair':
   case 'table':{
     const tall=o.kind==='table',level=tall?.75:.395,w=tall?1.12:.45,d=tall?.68:.39;
     slab(0,0,level-.022,w,d,.044);
     for(const x of [-1,1])for(const y of [-1,1])slab(x*(w/2-.038),y*(d/2-.038),level/2,.037,.037,level-.033);
     if(!tall){
       for(const x of [-1,1])slab(x*.19,.16,.617,.032,.038,.49);
       slab(0,.172,.777,.43,.038,.166);
     }
     break;
   }
   case 'floor': slab(0,0,-.013,6,6,.026);break;
   case 'wall': slab(0,0,1.8,6,.09,3.6);break;
   case 'shelf': slab(0,0,-.018,.5,.27,.036); break;
   case 'box': slab(0,0,0,.4,.4,.4);break;
   default: throw Error('Unknown prop');
 }
}
export function prop(g,o){return o.kind==='cat'?cat(g,o):props(g,o)}
