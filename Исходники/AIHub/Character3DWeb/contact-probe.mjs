import {drawingResults} from './drawing-results.mjs';
import {defaultScene} from './canvas/schema.mjs';
import {rotateJoint} from './canvas/posture.mjs';

const distance=(a,b)=>Math.hypot(...a.map((v,i)=>v-b[i]));
export async function probeContacts(view,fixture){
 const scene=defaultScene(),obj=scene.objects[0];
 const test=structuredClone(obj);
 rotateJoint(test,'kneeL',0,-110);
 const guarded=test.joints.rotate_kneeL?.[0]??0;
 test.naturalPose=false;
 rotateJoint(test,'kneeL',0,-110);
 const released=Math.abs((test.joints.rotate_kneeL?.[0]??0)+110)<.01;
 rotateJoint(obj,'lumbar',0,fixture.bendDegrees);
 await view.setScene(scene);
 const before=view.jointPositions(obj.id);
 const place=async(joint,zone)=>{
   const contact=view.bodyContact(obj.id,joint,zone);
   if(!contact?.ok)return 10000;
   Object.assign(obj,contact.object);
   await view.setScene(scene);
   return 1000*Math.abs(contact.gap);
 };
 const kneeGapMm=await place('handR','kneeR');
 const first=view.jointPositions(obj.id);
 const backThighGapMm=await place('handL','thighBackL');
 const after=view.jointPositions(obj.id);
 const feetDriftMm=1000*Math.max(...['footL','footR'].map(k=>distance(before[k],after[k])));
 const passed=obj.kind===fixture.template&&obj.naturalPose!==false&&
   distance(first.handR,after.handR)<.005&&distance(before.handR,after.handR)>.01&&
   distance(before.handL,after.handL)>.01;
 const selection=fixture.selection?await probeSelection(view):false;
 return {passed,selection,bendDegrees:obj.joints.rotate_lumbar[0],kneeGapMm,backThighGapMm,feetDriftMm,
   protected:guarded>=-10&&guarded<=0,released};
}

// Isolated WebView. Use three local views as fixtures. Never submit to an
// artist or bring up the owner's file chooser during an unattended check.
async function probeSelection(view){
 const modal=document.getElementById('modal');
 const source=view.capture('front',180,220),a=view.capture('side',180,220),b=view.capture('back',180,220);
 if(source===a||a===b||source===b)return false;
 const urls={source,a,b};
 const one={branch:'one',revision:'test',role:'stylized',asset:'a',inputs:{source:'source'},prompt:'Keep original'};
 const project={...one,sequence:1,results:[one,{...one,branch:'two',asset:'b'}]};
 let retry,selected,cancel=true;
 const ctx={project,request:async(op,args)=>{
   if(op==='artist')return true;
   if(op==='export'){selected=args;return false}
   if(op!=='stylized')throw Error('Unexpected operation');
   if(cancel)throw Error('Cancelled');
   retry=args;
   return {sequence:2,results:[...project.results,{...one,asset:'b',prompt:args.prompt}]};
 }};
 try{
   drawingResults(ctx,one,()=>{},'Test',()=>{},key=>urls[key]);
   await Promise.resolve();
   const tiles=()=>modal.querySelectorAll('.result-strip button');
   const again=modal.querySelector('[data-action=regenerate]'),save=modal.querySelector('[data-action=save]');
   if(tiles().length!==1||again.disabled)return false;
   await again.onclick();
   if(tiles().length!==1||save.disabled||!modal.open)return false;
   cancel=false;
   await again.onclick();
   if(tiles().length!==2||retry?.retry!=='a'||retry.prompt!==one.prompt)return false;
   await save.onclick();
   if(selected?.asset!=='b'||!modal.open)return false;
   const compare=modal.querySelector('.result-images select');
   compare.value='source';compare.onchange();
   tiles()[0].click();
   await save.onclick();
   const images=modal.querySelectorAll('.result-images img');
   await Promise.all([...images].map(i=>i.decode()));
   return selected.asset==='a'&&selected.revision===one.revision&&modal.open&&
     images[0].src===source&&images[1].src===a&&tiles().length===2;
 }catch{return false}
 finally{modal.close()}
}
