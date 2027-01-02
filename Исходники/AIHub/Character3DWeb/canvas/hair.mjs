import * as T from 'three';
import {validColor} from './schema.mjs';

// A small geometric hairstyle, attached to the right/forward/up frame of the
// moving scalp. Batching the locks avoids a draw call per strand in each view.
export function hair(b,v,o,group){
 const start=b.N-1370;
 const at=(i,j)=>new T.Vector3().fromArray(v,3*(start+1+72*i+j));
 const crown=new T.Vector3().fromArray(v,start*3);
 const right=at(11,18).sub(at(11,54)).normalize();
 // The front and rear rings stop at different latitudes, so their chord
 // cannot be used as a sagittal axis. Use the actual cap centre instead.
 const axis=crown.clone().sub(new T.Vector3().fromArray(v,3*(b.N-1)));
 const aft=axis.clone().cross(right).normalize();
 const up=right.clone().cross(aft).normalize();
 const size=at(11,18).distanceTo(at(11,54))/.165;
 const coords=[],faces=[],colors=[];
 const tint=new T.Color(validColor(o.clothes?.hair,'#793621'));
 const dark=tint.clone().multiplyScalar(.55),gold=tint.clone().multiplyScalar(1.34);
 const world=([x,y,z])=>crown.clone().addScaledVector(right,x*size).addScaledVector(aft,y*size).addScaledVector(up,z*size);
 const downAxes={left:[-1,0,0],right:[1,0,0],up:[0,0,1],front:[0,-1,0],back:[0,1,0]};
 const gravity=new T.Vector3(...(downAxes[o.gravityDirection]||[0,0,-1])).applyQuaternion(new T.Quaternion().setFromEuler(new T.Euler(...o.rotation.map(T.MathUtils.degToRad))).invert());
 function strand(points,width,tone,tail=false){
   const curve=points.map(world);
   if(tail&&o.gravity){
     const down=gravity.clone();
     // Hang from the tie, with a small stand-off behind the head.
     if(down.dot(aft)>-.5)down.addScaledVector(aft,Math.max(0,.1-down.dot(aft))).normalize();
     if(down.dot(aft)<=-.5){
       const outward=aft.clone().addScaledVector(down,-down.dot(aft)).normalize();
       const center=crown.clone().addScaledVector(up,-.096*size);
       const gap=curve[2].clone().sub(center).dot(outward);
       const move=outward.multiplyScalar(Math.max(0,.122*size-gap));
       curve[1].addScaledVector(move,.36);
       for(let i=2;i<curve.length;i++)curve[i].add(move);
     }
     for(let i=3;i<curve.length;i++){
       const length=curve[i].distanceTo(curve[i-1]);
       const rest=curve[i].clone().sub(curve[i-1]).normalize();
       const d=rest.lerp(down,i===3?.67:.88).normalize();
       const move=curve[i-1].clone().addScaledVector(d,length).sub(curve[i]);
       for(let j=i;j<curve.length;j++)curve[j].add(move);
     }
   }
   const line=new T.CatmullRomCurve3(curve);
   const n=20,m=7;
   const frames=line.computeFrenetFrames(n,false);
   const base=coords.length/3;
   const c=dark.clone().lerp(gold,tone);
   for(let i=0;i<=n;i++){
     const t=i/n,p=line.getPointAt(t),r=width*size*(.40+.74*Math.sin(t*Math.PI))*(t>.75?Math.max(.015,(1-t)*4):1);
     for(let j=0;j<m;j++){
       const angle=2*Math.PI*j/m;
       const pos=p.clone().addScaledVector(frames.normals[i],r*Math.cos(angle))
            .addScaledVector(frames.binormals[i],r*Math.sin(angle));
       coords.push(...pos.toArray());
       colors.push(...c.toArray());
       if(i<n){
         const a=base+i*m+j,b=base+i*m+(j+1)%m;
         faces.push(a,b,a+m,a+m,b,b+m);
       }
     }
   }
 }
 const short=o.kind==='male';
 for(const side of [-1,1]){
   for(let k=0;k<8;k++){
     const t=k/7;
     const x=side*(.077+.004*Math.sin(5*t));
     const points=[
       [side*.001,-.078+.091*t,-.048+.040*t],
       [side*(.032+.004*t),-.073+.098*t,-.044+.031*t],
       [x*.85,-.051+.108*t,-.064+.019*t],
       [x,-.024+.09*t,-.091],
       [side*.048,.054+.019*t,-.133],
       [side*.02,.093,-.151]
     ];
     if(short){
       points.splice(3);
       points.push([side*.071,-.034+.082*t,-.098]);
     }
     strand(points,.009+.003*t,.22+.7*((k*5)%8)/7);
   }
   if(!short){
     strand([[side*.035,-.082,-.071],[side*.078,-.055,-.087],[side*.088,-.050,-.134],
       [side*.074,-.068,-.163],[side*.081,-.047,-.194],[side*.059,-.046,-.216]],.006,.62);
   }
 }
 if(!short){
   for(let k=0;k<18;k++){
     const a=2*Math.PI*k/18;
     const x=.034*Math.sin(a),y=.028*Math.cos(a);
     strand([[x*.5,.065,-.075],[x*.62,.108,-.053+y*.35],[x,.147+y,-.102],
       [x+.009,.152+y,-.155],[x*.83-.008,.151+y,-.215],[x-.014,.156+y*.92,-.251],
       [x*.77+.011,.153+y,-.307],[x*.66+.018,.136+y,-.324-.04*Math.sin(a*4)]],.013+.006*(k%3===0),.15+.78*((k*11)%18)/17,true);
   }
 }
 const geo=new T.BufferGeometry();
 geo.setAttribute('position',new T.Float32BufferAttribute(coords,3));
 geo.setAttribute('color',new T.Float32BufferAttribute(colors,3));
 geo.setIndex(faces);geo.computeVertexNormals();
 const mat=new T.MeshStandardMaterial({color:'#ffffff',vertexColors:true,side:T.DoubleSide,roughness:.48});
 const item=new T.Mesh(geo,mat);
 item.userData.albedo='#'+tint.getHexString();
 item.name='hair';
 group.add(item);
}
