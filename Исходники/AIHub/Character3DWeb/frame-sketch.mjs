// Build the guide from the saved frame. A later camera move must never change its projection.
export function sketchFrame(source){
 const w=source.naturalWidth||source.width,h=source.naturalHeight||source.height;
 const sheet=document.createElement('canvas');sheet.width=w;sheet.height=h;
 const ctx=sheet.getContext('2d',{willReadFrequently:true});
 const radius=Math.max(1,Math.round(Math.max(w,h)/1100));
 ctx.filter='blur('+(radius*.78)+'px)';
 ctx.drawImage(source,0,0);ctx.filter='none';
 const image=ctx.getImageData(0,0,w,h),a=image.data;
 const out=ctx.createImageData(w,h),b=out.data;
 // Transparent and opaque backgrounds both occur. Treat alpha as an independent
 // edge and premultiply colour to avoid arbitrary RGB just outside the figure.
 for(let i=0;i<a.length;i+=4){
   const f=a[i+3]/255;
   a[i]*=f;a[i+1]*=f;a[i+2]*=f;
 }
 for(let y=0;y<h;y++)for(let x=0;x<w;x++){
   const k=4*(y*w+x);
   let strength=0;
   if(x>radius*3&&x<w-1-radius*3&&y>radius*3&&y<h-1-radius*3){
     for(let c=k;c<k+4;c++){
       const dx=a[c+4*radius]-a[c-4*radius],dy=a[c+4*w*radius]-a[c-4*w*radius];
       strength=Math.max(strength,dx*dx+dy*dy);
     }
   }
   const ink=Math.min(1,Math.max(0,(Math.sqrt(strength)-11)/32));
   b[k]=b[k+1]=b[k+2]=255-211*ink;b[k+3]=255;
 }
 ctx.putImageData(out,0,0);
 return sheet;
}
export function artistInputs(masked,source,guide,appearance,angles){
 if(masked)return {source};
 const refs={contour:guide};
 if(appearance)refs.appearance=appearance;
 if(angles)refs.angles=angles;
 return refs;
}
export function defaultAppearance(scene){
 const single=scene.objects.filter(o=>o.visible!==false&&['male','female'].includes(o.kind)).length===1;
 if(!single)return '';
 const candidates=(scene.refs??[]).filter(r=>!r.role||r.role==='body'||r.role==='clothes');
 return candidates.find(r=>r.portrait)?.asset??candidates[0]?.asset??'';
}
const decode=async src=>{const i=new Image();i.src=src;await i.decode();return i};
export function alternateViews(camera){
 const [x,y]=camera.position.map((v,i)=>v-camera.target[i]);
 const directions=['front','left','back','right'];
 const facing=(Math.round(Math.atan2(x,-y)*2/Math.PI)+4)%4;
 return [directions[(facing+1)%4],directions[(facing+2)%4]];
}
export async function angleSketches(view,scene){
 const shots=alternateViews(scene.camera).map(name=>view.capture(name,528,704,'color',true));
 return Promise.all(shots.map(async url=>sketchFrame(await decode(url))));
}
// The target and the original stay separate. Only the two secondary cameras share a sheet.
export function angleBoard(angles){
 const sheet=document.createElement('canvas');
 sheet.width=480;sheet.height=320;
 const g=sheet.getContext('2d');
 for(const [i,shot] of angles.entries())g.drawImage(shot,i*240,0,240,320);
 return sheet.toDataURL();
}
export function framePrompt(scene,appearance,angles=false){
 const actors=scene.objects.filter(o=>o.visible!==false&&['female','male'].includes(o.kind));
 const person=actors.length===1?actors[0]:null;
 const target=appearance?2:1,lines=[];
 const subject=person?(person.kind==='male'?'a single adult man':'a single adult woman'):'the scene';
 lines.push('Turn only the sketch in image '+target+' into one realistic studio photograph of '+subject+'.');
 const pronoun=person?.kind==='female'?'her':person?'his':'the scene’s';
 if(person){
   const bend=person.joints?.rotate_lumbar?.[0]??0;
   if(person.pose==='stand'&&Math.abs(bend)>20)
     lines.push((person.kind==='male'?'He':'She')+' is standing bent '+(bend>0?'forward':'backward')+' at the waist'+(bend>105?', torso folded down with the head below the hips':bend>68?', torso nearly horizontal':'')+'.');
 }
 lines.push('Match the silhouette, proportions, position and camera from image '+target+'. Keep the empty space empty.');
 if(appearance)lines.push('Reproduce the complete character design from image 1, including the entire outfit and every small detail. Keep all one-sided details on the original side of the body only. Do not mirror, duplicate or move them.');
 else if(person?.clothes)lines.push('Opaque fitted athletic shirt and long sports leggings.');
 if(angles)lines.push('Image '+(target+1)+' only clarifies '+pronoun+' shape.');
 lines.push('Continuous gray background.');
 if(person)lines.push('Only one person in one pose.');
 return lines.join(' ');
}
