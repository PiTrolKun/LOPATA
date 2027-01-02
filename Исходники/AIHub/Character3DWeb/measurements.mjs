import {t,tr,select,btn,row,hint,ask,note,tool} from './ui.mjs';

const parameters={height:'height',waist:'waist',depth:'tummy',hips:'hip',chest:'rib',shoulders:'shoulder',chestDepth:'chest',
 waistDepth:'waistDepth',hipDepth:'pelvisDepth',waistLoop:'waist',chestLoop:'rib',hipsLoop:'hip',bellyLoop:'tummy',projection:'tummy'};
const captions=()=>tr({height:['Высота в позе','Posed height'],waist:['Ширина талии','Waist width'],depth:['Глубина живота','Belly depth'],
   waistDepth:['Глубина талии','Waist depth'],hips:['Ширина таза','Hip width'],hipDepth:['Глубина таза','Hip depth'],
   chest:['Ширина груди','Chest width'],chestDepth:['Глубина груди','Chest depth'],
   shoulders:['Ширина плеч','Shoulder width'],waistLoop:['Обхват талии','Waist curve'],chestLoop:['Обхват груди','Chest curve'],
   hipsLoop:['Обхват таза','Hip curve'],bellyLoop:['Обхват живота','Belly curve'],projection:['Выступ от оси','From centre plane']});
// Lock the measured distance, including changes driven by other sliders.
// Poses are independent. Compare the same two shapes in the recorded stance.
export function conflicts(view,actor,prev){
 const holds=actor?.measurementLocks;
 if(!holds||!prev||!Object.keys(holds).length)return [];
 const relevant=o=>[o.params,o.scale,o.sculpt,o.kind];
 if(JSON.stringify(relevant(prev))===JSON.stringify(relevant(actor)))return [];
 return Object.entries(holds).filter(([key,lock])=>{
   if(!Object.hasOwn(parameters,key)||!Number.isFinite(lock?.length))return false;
   const actual=view.testMeasure(actor,key,lock.stance);
   return !Number.isFinite(actual)||Math.abs(actual-lock.length)>.001
 }).map(([key])=>key)
}
export function confirmRelease(actor,keys){
 const labels=captions(),names=keys.map(k=>labels[k]).join(', ');
 if(!window.confirm(t('Изменится закреплённая мерка «','This changes the locked measurement “')+names+
    t('». Снять закрепление и применить? Отмените, чтобы уменьшить изменение.','”. Unlock and apply? Cancel to try a smaller change.')))return false;
 for(const key of keys)delete actor.measurementLocks[key];
 return true
}
export function measurements(ctx,obj,add,redraw){
 const labels=captions(),m=ctx.view.measure(),u=ctx.ui;
 const key=u.tape||({height:'height',hip:'hips',chest:'chestDepth',waist:'waist',shoulder:'shoulders'})[u.region]||'depth';
 if(!u.tape){u.tape=key;ctx.configure()}
 const length=m[key]??ctx.view.tape(key);
 const id=parameters[key],isLocked=!!obj.measurementLocks?.[key],paramLocked=obj.locks?.includes(id);
 const pick=select(labels,key,value=>{u.tape=value;redraw()},t('Мерка','Measurement'));
 const label=labels[key];
 const scale=obj.calibration||obj.fitHeight?1:0;
 const unit=scale?t('см','cm'):'%',base=scale?1:m.height;
 const display=Number.isFinite(length)?(length*100/base).toFixed(1)+' '+unit:'—';
 const edit=btn(display,()=>ask(label+' · '+(scale?unit:t('% текущей высоты','% of current height')),(length*100/base).toFixed(1),value=>{
   const target=Number(value.replace(',','.'))*base/100;
   if(!Number.isFinite(target)||target<=0)return note(t('Укажите положительный размер.','Enter a positive size.'),true);
   ctx.fitSize(id,key,target,base,unit)
 }));
 edit.disabled=!Number.isFinite(length)||isLocked||paramLocked;
 add(row(pick,edit,tool(isLocked?'lock':'unlock',t('Закрепить мерку в этой позе','Lock measurement in this pose'),()=>{
   if(isLocked)delete obj.measurementLocks[key];
   else{
     const stance=Object.fromEntries(['pose','joints','rotation','hands','digits','contact','dent','gravity','gravityDirection','load','pressureOff','naturalPose'].map(k=>[k,obj[k]]));
     const measured=ctx.view.testMeasure(obj,key,stance);
     if(!Number.isFinite(measured)||Math.abs(measured-length)>.001)return note(t('Сначала отпустите внешние опоры.','Release external supports first.'),true);
     (obj.measurementLocks??={})[key]={length:measured,stance:structuredClone(stance)}
   }
   ctx.edit(label)
 },isLocked)));
 if(paramLocked)add(hint(t('Для ввода размера отпустите связанный ползунок.','Unlock the corresponding slider to enter a size.')));
 const held=Object.keys(obj.measurementLocks||{}).map(k=>labels[k]).filter(Boolean);
 if(held.length)add(hint(t('Закреплены в исходной позе · ','Locked in the original pose · ')+held.join(', ')));
 const ratio=length>0&&m.height>0?(100*length/m.height).toFixed(1)+'%':'—';
 add(hint((scale?t('Масштаб проекта','Project scale'):t('Условный масштаб','Template scale'))+' · '+ratio+t(' высоты в позе',' of posed height')));
 if(obj.pose==='stand')add(btn(t('Задать рост для масштаба','Calibrate standing height'),()=>ask(t('Рост, см','Height, cm'),(100*m.height).toFixed(1),txt=>{
   const value=Number(txt.replace(',','.')),ratio=value/(100*m.height);
   if(!(ratio>0&&Number.isFinite(ratio))||obj.scale.some(x=>x*ratio>=10000)||obj.locks.some(k=>['scale','height','all'].includes(k)))
     return note(t('Проверьте размер и закрепления.','Check size and locks.'),true);
   obj.scale=obj.scale.map(x=>x*ratio);obj.calibration=value;ctx.edit(t('Масштаб по росту','Height calibration'))
 })))
}
