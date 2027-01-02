import {defaultScene} from './canvas/schema.mjs';
import {rotateJoint} from './canvas/posture.mjs';
import {sketchFrame,framePrompt,artistInputs,angleSketches,alternateViews,angleBoard,defaultAppearance} from './frame-sketch.mjs';

export async function probeSketch(view,fixture){
 const scene=defaultScene(),obj=scene.objects[0],{width,height,bendDegrees}=fixture;
 rotateJoint(obj,'lumbar',0,bendDegrees);
 await view.setScene(scene);
 const source=new Image();
 source.src=view.capture('camera',width,height,'color',true);
 await source.decode();
 const guide=sketchFrame(source),ctx=guide.getContext('2d');
 const ink=ctx.getImageData(0,0,width,height).data;
 ctx.clearRect(0,0,width,height);
 ctx.drawImage(source,0,0);
 const src=ctx.getImageData(0,0,width,height).data;
 let inkPixels=0,white=0,edges=0,hits=0;
 let passed=obj.kind===fixture.template&&guide.width===width&&guide.height===height;
 for(let k=0;k<ink.length;k+=4){
   if(ink[k]!==ink[k+1]||ink[k]!==ink[k+2]||ink[k+3]!==255)passed=false;
   if(ink[k]===255)white++;
   if(ink[k]<160)inkPixels++;
   const a=k+3;
   if(src[a]>=128&&[a-4,a+4,a-width*4,a+width*4].some(i=>src[i]<128)){
     edges++;
     if(ink[k]<160)hits++;
   }
 }
 const refs=[{asset:'pose',role:'pose'},{asset:'original',role:'body',portrait:{}}];
 const key=defaultAppearance({...scene,refs});
 const full=artistInputs(false,source,guide,key,'views'),masked=artistInputs(true,source,guide,key,'views');
 passed=passed&&edges>100&&full.contour===guide&&full.appearance==='original'&&full.angles==='views'&&!full.source&&
    framePrompt(scene,true).includes('image 2')&&!framePrompt(scene,false).includes('image 2');
 const angles=await angleSketches(view,scene);
 const other=alternateViews(scene.camera);
 const board=new Image();
 board.src=angleBoard(angles);
 await board.decode();
 const pixels=angles.map(c=>c.getContext('2d').getImageData(0,0,c.width,c.height).data);
 // The guide must contain two distinct posed views and leave the active camera alone.
 const populated=pixels.every(a=>a.reduce((n,v,i)=>n+(i%4===0&&v<180?1:0),0)>400);
 passed=passed&&angles.length===2&&new Set(other).size===2&&populated&&
    pixels[0].some((v,i)=>Math.abs(v-pixels[1][i])>100)&&board.naturalWidth===480&&
    framePrompt(scene,true,true).toLowerCase().includes('image 3')&&framePrompt(scene,false,true).toLowerCase().includes('image 2')&&
    view.capture('camera',width,height,'color',true)===source.src;
 const maskedPreserved=masked.source===source&&!masked.contour&&!masked.appearance&&!masked.angles;
 return {passed,width,height,inkPixels,whiteRatio:white/(width*height),overlap:edges?hits/edges:0,maskedPreserved};
}
