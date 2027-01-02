import {Box3,Matrix3,Matrix4,Vector3} from 'three';

// Restrict the projection pass to nearby primitives. Work in the actor frame
// so translating both the actor and support leaves the same local response.
export function garmentSupports(group,o,result,items){
 if(o.collision==='off')return [];
 const frame=group.matrixWorld;
 const supports=[];
 for(const item of items){
   if(o.ignoreSupport===item.id)continue;
   const local=item.inverse.clone().multiply(frame);
   const from=local.clone().invert();
   supports.push({id:item.id,local,from:new Matrix3().setFromMatrix4(from),half:item.half,sphere:item.sphere,
      box:new Box3(item.half.clone().negate(),item.half.clone()).applyMatrix4(from)});
 }
 if(result.contact&&!o.pressureOff){
   const {center,radius}=result.contact,half=new Vector3(radius,radius,radius);
   const p=new Vector3(...center);
   supports.push({id:'pressure',local:new Matrix4().makeTranslation(p.clone().negate()),from:new Matrix3(),
     half,sphere:true,box:new Box3().setFromCenterAndSize(p,half.clone().multiplyScalar(2))});
 }
 return supports;
}

export function clipGarment(m,positions,supports){
 const report={corrected:0,blocked:0,maximum:0,items:[]};
 if(!supports?.length)return report;
 const q=new Vector3(),p=new Vector3(),delta=new Vector3(),normal=new Vector3(),origin=new Vector3();
 const bounds=new Box3().setFromArray(m.rest).expandByScalar(.055);
 for(const {box,local,from,sphere,half:h,id} of supports){
   if(!box.intersectsBox(bounds))continue;
   let touches=0;
   for(let i=0;i<m.vertices.length;i++){
     const v=m.vertices[i]*3,j=3*i;
     p.fromArray(positions,v);
     if(!box.containsPoint(p))continue;
     q.copy(p).applyMatrix4(local);
     if(sphere){
       const length=q.length();
       if(length>=h.x)continue;
       if(length<1e-8)delta.set(0,0,h.x);
       else delta.copy(q).multiplyScalar((h.x-length)/length);
     }else{
       const x=h.x-Math.abs(q.x),y=h.y-Math.abs(q.y),z=h.z-Math.abs(q.z);
       const depth=Math.min(x,y,z);
       if(depth<=0)continue;
       delta.set(0,0,0);
       const axis=depth===x?'x':depth===y?'y':'z';
       delta[axis]=(q[axis]<0?-1:1)*depth;
     }
     delta.applyMatrix3(from);
     normal.fromArray(m.normal,j);
     origin.fromArray(m.base,j);
     // Keep a minimum layer over the body. A blocked support is reported,
     // never sent through the skin or allowed to stretch the opposite side.
     const penetration=delta.length();
     report.maximum=Math.max(report.maximum,penetration);
     const desired=p.clone().add(delta);
     const depth=desired.clone().sub(origin).dot(normal);
     const missing=Math.max(0,.0007-depth);
     delta.addScaledVector(normal,missing);
     if(missing>.0004||delta.lengthSq()>.06**2)report.blocked++;
     delta.clampLength(0,.06);
     p.add(delta).toArray(positions,v);
     touches++;
   }
   if(touches){report.corrected+=touches;report.items.push(id)}
 }
 return report;
}
