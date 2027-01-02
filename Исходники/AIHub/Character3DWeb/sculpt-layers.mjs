import {t,tr,el,div,row,btn,tool,select,check,hint} from './ui.mjs';

export function sculptLayers(ctx,o,add,redraw){
 const cfg=ctx.config;
 add(select(tr({body:['Для персонажа','Whole character'],pose:['Только в этой позе','Only in this pose']}),cfg.brushScope||'body',
   key=>{cfg.brushScope=key;ctx.configure()},t('Область действия кисти','Brush scope')));
 if(!o.sculpt.length)return;
 const items=div('stack'),box=el('details','',el('summary','',t('Мазки','Strokes')+' · '+o.sculpt.length),items);
 box.open=!!ctx.ui.layers;
 box.ontoggle=()=>ctx.ui.layers=box.open;
 const label=t('Правка мазка','Adjust stroke');
 const names=tr({pull:['Тянуть','Pull'],press:['Вдавить','Press'],inflate:['Объём','Volume'],smooth:['Сгладить','Smooth'],mask:['Маска','Mask'],erase:['Ластик','Erase']});
 const show=()=>{
   items.replaceChildren();
   for(let i=o.sculpt.length-1;i>=0;i--){
     const stroke=o.sculpt[i],gain=el('input');gain.type='range';gain.min=0;gain.max=1;gain.step=.01;gain.value=stroke.gain??1;
     gain.setAttribute('aria-label',label+' '+(i+1));
     gain.oninput=()=>{stroke.gain=+gain.value;ctx.preview()};
     gain.onchange=()=>ctx.edit(label);
     const title=(i+1)+' · '+(names[stroke.mode]||'')+(stroke.poseKey?t(' · поза',' · pose'):'');
     items.append(row(check(title,!stroke.muted,active=>{stroke.muted=!active;ctx.edit(label)}),gain,
       tool('close',t('Убрать мазок','Remove stroke'),()=>{o.sculpt.splice(i,1);ctx.edit(label)})))
   }
 };
 if(box.open)show();box.addEventListener('toggle',()=>{if(box.open&&!items.childElementCount)show()});add(box)
}
