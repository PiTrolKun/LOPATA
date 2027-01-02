import {div,el,btn,img} from './ui.mjs';
import {measurements} from './fit-core.mjs';

// Both captures share one orthographic camera per angle, including when
// the author supplies a real height. Measurements always refer to the mesh.
export function trialPanel({pane,canvas,t,fields}){
 const frame=div('fit-trial');
 pane.append(frame);
 const toggle=btn('',()=>show(frame.hidden),'fit-toggle');
 function show(on){
   canvas.hidden=on;frame.hidden=!on;
   toggle.textContent=on?t('Контур на фото','Photo overlay'):t('До и после','Before and after');
 }
 function clear(){
   show(false);frame.replaceChildren();toggle.hidden=true;
 }
 clear();
 function capture(size){
   const z=size.height/2,orthoHeight=Math.max(size.height,size.shoulders*2.15,size.hips*2.15,size.chestDepth*2.15,size.depth*2.15)*1.12;
   const camera={target:[0,0,z],up:[0,0,1],projection:'orthographic',orthoHeight,near:.01,far:Math.max(30,orthoHeight*6)};
   const dist=Math.max(4,orthoHeight*2);
   return [[0,-dist,z],[-dist,0,z],[-dist*.67,-dist*.74,z+.07*dist]].map(position=>({...camera,position}));
 }
 async function present(before,after,mount,view,{height,goals}){
   const max=Object.fromEntries(Object.keys(before).map(k=>[k,Math.max(before[k],after[k])]));
   const cameras=capture(max);
   const number=value=>(100*value).toFixed(1).replace('.',t(',','.'));
   const value=(k,m)=>number(height?m[k]:m[k]/m.height);
   const labels={...fields,height:t('Рост','Height')};
   const figures=[],angles=[];
   const angleNames=[t('анфас','front'),t('профиль','side'),t('три четверти','three-quarter')];
   for(const [initial,title] of [[true,t('До','Before')],[false,t('После','After')]]){
     await mount(initial);
     const pair=div('fit-angles');
     for(const camera of cameras){
       const picture=img(await view.capture(camera,360,760,'color',true));
       picture.alt=title+' · '+angleNames[pair.childElementCount];
       pair.append(picture);
     }
     angles.push(pair);
     figures.push(div('fit-figure',el('strong','',title),pair));
   }
   const summary=div('fit-deltas');
   const unit=height?t(' см',' cm'):'%';
   for(const [k] of [['height'],...measurements]){
     if(!Number.isFinite(before[k]+after[k]))continue;
     const gap=Math.abs(goals[k]-after[k]/after.height);
     if(value(k,before)===value(k,after)&&!(gap>.01))continue;
     const delta=el('span','',labels[k]+'  ',el('b','',value(k,before)+' → '+value(k,after)+unit));
     if(gap>.01)delta.append(el('span','fit-mismatch',t(' · ориентир ',' · target ')+number(goals[k]*(height?after.height:1))+unit));
     summary.append(delta);
   }
   if(!summary.childElementCount)summary.textContent=t('Изменения меньше точности показа','Changes below display precision');
   const secondary=btn(t('Сверить в ¾','Check ¾'),()=>{
     const check=angles[0].classList.contains('fit-check');
     for(const pair of angles)pair.classList.toggle('fit-check',!check);
     secondary.textContent=check?t('Сверить в ¾','Check ¾'):t('Анфас и профиль','Front and side');
   });
   const scale=height?t('Размеры в сантиметрах','Measurements in cm'):t('Доля роста','Share of height');
   const note=goals.depth||goals.chestDepth?'':t(' · глубина приблизительна',' · depth is estimated');
   summary.prepend(div('fit-compare-row',secondary,el('small','',scale+note)));
   frame.replaceChildren(...figures,summary);toggle.hidden=false;show(true);
 }
 return {toggle,clear,present,photo:()=>show(false)};
}
