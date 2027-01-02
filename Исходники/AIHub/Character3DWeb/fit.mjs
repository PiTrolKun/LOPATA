import {assetURL,el,div,row,heading,btn,tool,select,check,hint,space} from './ui.mjs';
import {trialPanel} from './fit-preview.mjs';
import {clamp,round,profile,frontal,rect,validRect,measurements,sides,detect,paintMask,landmarks,ratios,combine,estimate} from './fit-core.mjs';
import {depthPoint,fitMeasures,proposeSides} from './fit-views.mjs';

const image=async url=>{
 if(!url)throw Error('Image source');
 const img=new Image(); img.src=url; await img.decode();
 const zoom=Math.min(1,1050/Math.max(img.naturalWidth,img.naturalHeight));
 const bitmap=el('canvas');
 bitmap.width=Math.max(1,Math.round(img.naturalWidth*zoom));
 bitmap.height=Math.max(1,Math.round(img.naturalHeight*zoom));
 const ctx=bitmap.getContext('2d',{willReadFrequently:true});
 ctx.drawImage(img,0,0,bitmap.width,bitmap.height);
 return {bitmap,...detect(ctx.getImageData(0,0,bitmap.width,bitmap.height))};
};
const signal=(b,k)=>k==='head'||k==='feet'||/^(elbow|wrist|ankle|knee)/.test(k)||
 profile(b)===depthPoint(k);
const cleanPoint=p=>p&&Number.isFinite(p.x)&&Number.isFinite(p.y)&&p.x>=0&&p.x<=1&&p.y>=0&&p.y<=1;
function updateMarks(data,v,keep=true){
 const next=landmarks(data,v);
 for(const [key,p] of Object.entries(v.points||{})){
   if(Object.hasOwn(next,key)&&cleanPoint(p)&&(p.locked||keep&&(p.origin==='manual'||p.visibilitySet)))next[key]=p;
 }
 v.points=next;
}
function setFrames(item,boxes,side){
 const {ref}=item;
 ref.views=boxes.map((b,i)=>{
   const v={...b,side:side?.[i]||'unknown',subject:1,mirror:false};
   updateMarks(item,v,false);
   return v;
 });
}
function suggestViews(entries){
 const proposals=proposeSides(entries);
 entries.forEach(({data,view},i)=>{
   view.side=proposals[i];
   updateMarks(data,view,false);
 });
}
function prepare(item){
 const r=item.ref;
 r.role??='body';
 r.brush=Array.isArray(r.brush)?r.brush.filter(p=>cleanPoint(p)&&[0,1,2,3].includes(p.value)&&p.size>=.002&&p.size<=.05).slice(0,2500):[];
 item.initial=item.mask.slice();
 for(const p of r.brush)paintMask(item,item.mask,p);
 if(!Array.isArray(r.views)||!r.views.length||r.views.length>12||!r.views.every(validRect)){
   const card=r.source?.startsWith?.('card:');
   const boxes=card&&item.boxes.length!==3?[0,1,2].map(n=>rect(n/3,0,1/3,1)):item.boxes;
   item.fresh=true;
   setFrames(item,boxes);
   suggestViews(r.views.map(view=>({data:item,view})));
 }else for(const v of r.views){
   if(!sides.includes(v.side))v.side='unknown';
   if(!Number.isInteger(v.subject)||v.subject<1||v.subject>32)v.subject=1;
   updateMarks(item,v);
 }
 if(!validRect(r.portrait))delete r.portrait;
}
function suggestPortrait(item,v){
 const p=v.points, size=Math.max(.08,(p.feet.y-p.head.y)*.207);
 const w=Math.min(v.w,size*item.h/item.w);
 return rect(clamp(p.head.x-w/2,v.x,v.x+v.w-w),clamp(p.head.y-.015),w,size);
}

// Keep per-image annotation outside the mesh and out of the selected shot camera.
export async function fit({refs,scene,id,view,english,modal,selected=0}){
 const t=(ru,en)=>english?en:ru;
 const labels=values=>Object.fromEntries(Object.entries(values).map(([k,v])=>[k,t(...v)]));
 const names=labels({front:['Анфас','Front'],right:['Правый бок героя','Character’s right'],left:['Левый бок героя','Character’s left'],
   back:['Спина','Back'],angle:['Под углом','Angled'],unknown:['Не знаю','Unknown']});
 const roles=labels({body:['Фигура','Body'],face:['Лицо','Face'],clothes:['Одежда','Clothing'],hair:['Причёска','Hair'],
   pose:['Поза','Pose'],color:['Цвет','Colour'],other:['Пример стиля','Style']});
 const fields=labels({shoulders:['Плечи','Shoulders'],chest:['Грудная клетка','Chest width'],waist:['Талия','Waist'],
   hips:['Таз','Hips'],chestDepth:['Грудь в профиль','Chest depth'],depth:['Живот в профиль','Belly depth'],
   shoulderDepth:['Плечи в профиль','Shoulder depth'],waistDepth:['Талия в профиль','Waist depth'],hipDepth:['Таз в профиль','Hip depth'],
   upperArmSpan:['До локтя','Upper arm'],forearmSpan:['Предплечье','Forearm'],thighSpan:['До колена','Thigh'],calfSpan:['Голень','Lower leg'],
   head:['Макушка','Crown'],feet:['Стопы','Feet'],wrist:['Запястье','Wrist'],elbow:['Локоть','Elbow'],knee:['Колено','Knee'],ankle:['Лодыжка','Ankle']});
 const modes=labels({points:['Точки','Points'],box:['Рамка вида','View frame'],portrait:['Портрет','Portrait'],mask:['Кисть','Brush']});
 const list=scene.refs??=[];
 for(const r of refs)if(!list.includes(r)&&!list.some(a=>a.asset===r.asset&&a.source===r.source))list.push(r);
 const items=[];
 for(const r of list){
   if(!assetURL(r.asset))continue;
   const obj={...await image(assetURL(r.asset)),ref:r};
   prepare(obj);
   items.push(obj);
 }
 if(!items.length)return null;
 const single=items.filter(a=>a.ref.role==='body'&&a.fresh&&a.ref.views.length===1);
 if(single.length===2||single.length===3)
   suggestViews(single.map(data=>({data,view:data.ref.views[0]})));
 const actor=scene.objects.find(o=>o.id===id&&['female','male'].includes(o.kind));
 let item=items.find(i=>i.ref===list[selected])||items[0],v=item.ref.views[0];
 if(!items.some(i=>i.ref.portrait||i.ref.omitPortrait)){
   const portrait=items.find(i=>['body','face'].includes(i.ref.role)&&i.ref.views.some(k=>k.side==='front'));
   if(portrait)portrait.ref.portrait=suggestPortrait(portrait,portrait.ref.views.find(k=>k.side==='front'));
 }
 let mode='points', focus='waistA',subject=1,toolValue=1,size=.013,section='all',height=actor?.fitHeight||'';
 let busy=false, result=null,drag=null,compare=false,showMarks=true,showMask=false,zoom=false,dirty=false;
 const original=structuredClone(actor?.params),originalHeight=actor?.fitHeight,comparison=new Map();
 const work=div('fit-work'),bar=div('fit-bar'),side=div('fit-side'),status=div('fit-status'),hintArea=div('fit-note');
 const canvas=el('canvas'),pane=div('fit-pane',canvas),ctx=canvas.getContext('2d');
 status.setAttribute('role','status');
 canvas.setAttribute('aria-label',t('Снимок и контрольные точки','Reference image with landmarks'));
 canvas.tabIndex=0;
 const caption=t('Подгонка по видам','Fit from views');
 const close=()=>{if(!busy)modal.close()};
 const trial=trialPanel({pane,canvas,t,fields});
 let signature='',appliedSources=[];
 const resetTrial=()=>{
   if(!dirty)return;
   actor.params=structuredClone(original);
   if(originalHeight===undefined)delete actor.fitHeight;else actor.fitHeight=originalHeight;
   dirty=false;trial.clear();compare=false;comparison.clear();status.textContent='';
 };
 const cancel=btn(t('Отмена','Cancel'),close);
 const annotate=btn(t('Только разметка','Save annotations only'),()=>{
   if(busy)return;
   resetTrial();result=scene;modal.close();
 },'fit-annotate');
 annotate.title=t('Сохранить референсы и точки без изменения фигуры','Save references and points without changing the body');
 const preview=btn(t('Сравнить','Compare'),()=>run(false));
 const reviewed=new WeakSet();
 const used=(a,b)=>a.ref.role==='body'&&!b.exclude&&b.subject===subject&&(frontal(b)||profile(b));
 const pending=()=>items.find(a=>!reviewed.has(a)&&a.ref.views.some(b=>used(a,b)));
 const inputs=()=>JSON.stringify([section,height,subject,items.map(a=>a.ref.views.filter(b=>used(a,b)).map(b=>
   [a.ref.asset,b.side,b.primary,ratios(b,a.w/a.h)]))]);
 const build=btn('',async()=>{
   if(busy)return;
   const next=pending();
   if(next){item=next;changeFrame(next.ref.views.find(b=>used(next,b)));return}
   if(dirty&&signature===inputs()){
     actor.referenceFit={sources:appliedSources};
     result=scene;modal.close();return;
   }
   resetTrial();await run(true);
 },'primary');
 const bottom=row(status,cancel,annotate,preview,trial.toggle,build);
 work.append(heading(caption,tool('close',t('Закрыть','Close'),close)),bar,div('fit-main',div('fit-image',pane,hintArea),side),bottom);
 modal.replaceChildren(work);
 modal.oncancel=e=>{if(busy)e.preventDefault()};
 const done=new Promise(resolve=>{
   modal.onclose=()=>{modal.onclose=null;modal.oncancel=null;observer.disconnect();resolve(result)};
 });
 if(!modal.open)modal.showModal();
 function putPortrait(b){
   for(const a of items){delete a.ref.portrait;delete a.ref.omitPortrait}
   item.ref.portrait=b;
 }
 const selectField=(label,choices,value,fn)=>el('label','fit-labeled',label,select(choices,value,fn,label));
 const input=(key,value,min,max,step,onChange)=>{
   const x=el('input');x.type='number';x.min=min;x.max=max;x.step=step;x.value=value;x.setAttribute('aria-label',key);
   x.onchange=()=>{const n=clamp(Number(x.value),min,max);x.value=n;onChange(n)};
   return el('label','fit-labeled',key,x);
 };
 function changeFrame(next){
   v=next;drag=null;focus=profile(v)?'depthA':'waistA';
   if(!dirty)status.textContent='';
   trial.photo();render();
 }
 function changeSubject(value){subject=Math.trunc(value);for(const a of items)reviewed.delete(a);render()}
 function threeViews(){
   const r=item.ref;
   const oldFront=r.views.find(b=>b.side==='front');
   const autoPortrait=oldFront&&r.portrait&&Object.entries(suggestPortrait(item,oldFront))
     .every(([k,n])=>n===r.portrait[k]);
   reviewed.delete(item);
   setFrames(item,item.boxes.length===3?item.boxes:[0,1,2].map(n=>rect(n/3,0,1/3,1)));
   suggestViews(r.views.map(view=>({data:item,view})));
   if(autoPortrait){
     const front=r.views.find(k=>k.side==='front');
     if(front)r.portrait=suggestPortrait(item,front);else delete r.portrait;
   }
   zoom=false;mode='points';changeFrame(r.views[0]);
 }
 function frameTools(){
   const add=btn(t('Разделить','Split'),()=>{
     if(v.w<.04||item.ref.views.length>=12)return;
     reviewed.delete(item);
     const a={...rect(v.x,v.y,v.w/2,v.h),side:'unknown',subject:v.subject};
     const b={...rect(v.x+v.w/2,v.y,v.w/2,v.h),side:'unknown',subject:v.subject};
     [a,b].forEach(k=>updateMarks(item,k));item.ref.views.splice(item.ref.views.indexOf(v),1,a,b);changeFrame(a);
   });
   const merge=btn(t('Объединить','Merge'),()=>{
     const views=item.ref.views,idx=views.indexOf(v);
     if(views.length<2)return;
     reviewed.delete(item);
     const i=Math.min(idx,views.length-2),a=views[i],b=views[i+1],x=Math.min(a.x,b.x),y=Math.min(a.y,b.y);
     const joined={...rect(x,y,Math.max(a.x+a.w,b.x+b.w)-x,Math.max(a.y+a.h,b.y+b.h)-y),side:'unknown',subject:v.subject};
     updateMarks(item,joined);views.splice(i,2,joined);changeFrame(joined);
   });
   add.disabled=v.w<.04||item.ref.views.length>=12;merge.disabled=item.ref.views.length===1;
   side.append(hint(t('Протяните рамку на снимке. При разделении проверьте стороны.','Drag a box on the image. Verify sides after splitting.')),
     row(add,merge),
     row(btn(t('Один вид','Single view'),()=>{reviewed.delete(item);setFrames(item,[rect(0,0,1,1)],['front']);changeFrame(item.ref.views[0])}),
       btn(t('Три вида','Three views'),threeViews)),
     input(t('Герой в рамке','Person in frame'),v.subject,1,32,1,n=>{reviewed.delete(item);v.subject=Math.trunc(n);render()}));
 }
 function markerTools(){
   const pts=Object.entries(v.points).filter(([k])=>signal(v,k));
   const text=k=>(fields[k]||fields[k.slice(0,-1)])+(k.endsWith('A')?' ◀':k.endsWith('B')?' ▶':'');
   if(!pts.some(([k])=>k===focus))focus='head';
   const p=v.points[focus];
   side.append(selectField(t('Ориентир','Landmark'),Object.fromEntries(pts.map(([k])=>[k,text(k)])),focus,key=>{focus=key;render()}),
     check(t('Не видно','Occluded'),!!p.hidden,x=>{p.hidden=x;p.visibilitySet=true;render()}),
     check(t('Закрепить точку','Lock point'),!!p.locked,x=>{p.locked=x;render()}),
     hint(t('Перетащите точку или сдвигайте стрелками. Скрытые точки не влияют на подгонку.','Drag a point or nudge it with arrow keys. Occluded points are excluded.')));
 }
 function brushTools(){
   const undo=btn(t('Отменить мазок','Undo stroke'),()=>{
     const all=item.ref.brush, k=all.at(-1)?.stroke;
     while(all.length&&all.at(-1).stroke===k)all.pop();
     item.mask=item.initial.slice();
     for(const p of all)paintMask(item,item.mask,p);
     item.ref.views.forEach(q=>updateMarks(item,q));render();
   });
   undo.disabled=!item.ref.brush.length;
   side.append(selectField(t('Маска','Mask'),labels({1:['Добавить тело','Add body'],0:['Убрать','Erase'],2:['Волосы','Hair'],3:['Одежда','Clothes']}),toolValue,x=>{toolValue=Number(x)}),
     input(t('Радиус, %','Radius, %'),round(size*100),.2,5,.1,x=>{size=x/100}),undo,
     hint(t('Одежда и волосы отмечены отдельно. Они исключаются из замеров ширины.','Clothes and hair are marked separately and excluded from width measurements.')));
 }
 function render(){
   if(dirty&&(pending()||signature!==inputs()))resetTrial();
   bar.replaceChildren(select(Object.fromEntries(items.map((k,i)=>[i,(i+1)+' · '+k.ref.name])),items.indexOf(item),idx=>{item=items[idx];changeFrame(item.ref.views[0])},t('Снимок','Image')),
     select(roles,item.ref.role,key=>{item.ref.role=key;reviewed.delete(item);render()},t('Что взять','Reference role')),
     btn(zoom?t('Весь лист','Full sheet'):t('Выбранный вид','Selected view'),()=>{trial.photo();zoom=!zoom;render()}),
     check(t('Точки','Points'),showMarks,x=>{showMarks=x;trial.photo();render()}),check(t('Маска','Mask'),showMask,x=>{showMask=x;trial.photo();render()}));
   const buttons=div('fit-buttons');
   for(const [i,b] of item.ref.views.entries())
     buttons.append(btn((i+1)+' · '+names[b.side]+(reviewed.has(item)||b.side==='unknown'?'':' ?'),()=>changeFrame(b),v===b?'active':''));
   side.replaceChildren(buttons,
     selectField(t('Сторона','View'),names,v.side,key=>{reviewed.delete(item);v.side=key;updateMarks(item,v);changeFrame(v)}),
     check(t('Отразить вид','Mirror view'),!!v.mirror,x=>{v.mirror=x;reviewed.delete(item);render()}),
     check(t('Только для сверки','Comparison only'),!!v.exclude,x=>{v.exclude=x;reviewed.delete(item);render()}),
     check(t('Главный при конфликте','Prefer when in conflict'),!!v.primary,x=>{
       if(x)for(const a of items)for(const b of a.ref.views)if(profile(b)===profile(v)&&b.subject===v.subject)b.primary=false;
       v.primary=x;render();
     }),div('fit-buttons',...Object.entries(modes).map(([key,title])=>btn(title,()=>{
       mode=key;trial.photo();
       if(mode==='points')showMarks=true;
       if(mode==='box'||mode==='portrait')zoom=false;
       if(mode==='box')reviewed.delete(item);
       render();
     },key===mode?'active':''))));
   if(item.ref.views.length===1&&item.ref.role==='body')
     side.append(btn(item.boxes.length===3?t('Найдено три вида · разделить','Three views detected · split'):t('Разделить на три вида','Split into three views'),threeViews,'fit-reframe'));
   if(mode==='points')markerTools();
   if(mode==='box')frameTools();
   if(mode==='mask')brushTools();
   if(mode==='portrait')side.append(hint(t('Обведите голову с волосами и ушами. Портрет один на весь набор.','Frame the head, hair and ears. One portrait is used for this set.')),
     row(btn(t('Предложить','Suggest'),()=>{putPortrait(suggestPortrait(item,v));render()}),btn(t('Убрать','Remove'),()=>{
       if(item.ref.portrait){delete item.ref.portrait;item.ref.omitPortrait=true}
       render();
     })));
   side.append(el('hr'),
     selectField(t('Изменить','Adjust'),{all:t('Всю фигуру','Whole body'),...Object.fromEntries(measurements.map(([k])=>[k,fields[k]]))},section,x=>{section=x;render()}),
     input(t('По герою №','Use person no.'),subject,1,32,1,changeSubject),
     input(t('Рост в см, если известен','Known height in cm'),height,0,999,1,x=>{height=x||'';render()}),
     hint(t('Без роста сравниваются отношения к высоте фигуры. Форма скрытых частей остаётся приблизительной.','Without height, only ratios are compared. Hidden regions stay approximate.')));
   if(compare){
     side.append(check(t('Контур 3D','3D outline'),!v.hide,x=>{v.hide=!x;draw()}),
       input(t('Масштаб контура, %','Outline scale, %'),v.zoom||100,25,400,1,x=>{v.zoom=x;draw()}),
       input(t('Сдвиг вбок, %','Horizontal offset, %'),v.dx||0,-100,100,1,x=>{v.dx=x;draw()}),
       input(t('Сдвиг по высоте, %','Vertical offset, %'),v.dy||0,-100,100,1,x=>{v.dy=x;draw()}));
   }
   if(dirty)side.append(btn(t('Вернуть исходную фигуру','Revert shape'),async()=>{
     resetTrial();height=originalHeight||'';render();await run(false);
   }));
   const contributing=item.ref.views.some(b=>used(item,b));
   const next=pending();
   if(contributing&&actor){
     const review=check(t('Проверил ракурсы на этом снимке','I checked the views in this image'),reviewed.has(item),ok=>{
       if(ok)reviewed.add(item);else reviewed.delete(item);
       render();
     });
     review.classList.add('fit-confirm');
     buttons.after(review);
   }
   build.textContent=next&&next!==item?t('К следующему снимку','Check next image'):
     dirty?t('Применить к фигуре','Apply to body'):t('Подогнать фигуру','Fit shape');
   preview.hidden=dirty;
   annotate.hidden=dirty;
   if(!dirty&&!compare&&!busy)status.textContent=actor&&next?t('Проверьте ракурсы и поставьте галочку справа.','Check the views and tick the box on the right.'):
     actor&&items.some(a=>a.ref.views.some(b=>used(a,b)))?t('Сначала покажем, как изменится фигура.','Preview the changes before applying.'):
     t('Доступно сохранение разметки.','Annotations only.');
   build.disabled=!actor||next===item||!items.some(a=>a.ref.views.some(b=>used(a,b)));
   preview.disabled=!actor;
   const notes=[];
   if(!actor)notes.push(t('Выберите человеческую фигуру. Разметку можно сохранить.','Select a human figure. Annotations can still be saved.'));
   if(item.ref.role==='pose')
     notes.push(t('Поза с фото автоматически не переносится. Для стойки на руках и сложных поз выберите «Поза» и настройте суставы вручную.','A photo cannot transfer a pose automatically. For handstands and complex poses choose Pose and adjust joints manually.'));
   if(item.ref.role==='body'){
     if(contributing&&!reviewed.has(item))notes.push(t('Подгонка меняет пропорции тела. Лицо, одежда и поза останутся прежними.','Fitting changes body proportions only. Face, clothing and pose will stay the same.'));
     if(contributing&&!reviewed.has(item))notes.push(t('Ракурсы предположительные. Проверьте каждую рамку. Профиль подходит, только если корпус повёрнут боком.','Views are guesses. Check each frame. Use a side view only if the torso is side-on.'));
     if(item.ref.views.some(b=>!b.exclude&&(!frontal(b)&&!profile(b)||b.points.head.origin==='template')))
       notes.push(t('Неясный контур или ракурс. Уточните точки и сторону. Вид под углом пропускается.','Unclear outline or angle. Check landmarks and side. Angled views are skipped.'));
     const samples=items.flatMap(a=>a.ref.views.filter(b=>used(a,b)).map(b=>({primary:b.primary,values:ratios(b,a.w/a.h)})));
     const {conflicts,goals}=combine(samples);
     if(section.endsWith('Span')||mode==='points'&&/^(wrist|elbow|knee|ankle)/.test(focus))
       notes.push(t('Для длины укажите на прямой конечности локоть и запястье или колено и лодыжку вручную. Нужен анфас или спина.','For length, mark the elbow and wrist or knee and ankle on a straight limb by hand. Use the front or back view.'));
     if(conflicts.length)notes.push(t('Не совпадают замеры — ','Measurements disagree — ')+conflicts.map(c=>fields[c]).join(', '));
     if(!Object.keys(goals).length)notes.push(t('Нет пригодных замеров. Проверьте, видна ли фигура целиком.','No usable measurements. Check whether the whole body is visible.'));
   }
   if(compare&&!canvas.hidden)notes.push(t('Красный контур показывает 3D в нейтральной стойке.','Red shows the neutral 3D outline.'));
   if(dirty&&canvas.hidden)notes.unshift(t('Сравните форму без смены лица, одежды и позы. До применения проект останется прежним.','Compare proportions with the same face, clothes and pose. The project stays unchanged until you apply.'));
   hintArea.textContent=notes.join(' ')||t('П — правая сторона героя. Скрытые точки не влияют на подгонку.','R marks the character’s right. Hidden landmarks are ignored.');
   draw();
 }
 let pos;
 function draw(){
   const dpr=clamp(window.devicePixelRatio||1,1,2),W=pane.clientWidth,H=pane.clientHeight;
   if(!W||!H)return;
   const {w,h,ref,bitmap}=item,box=zoom?v:{x:0,y:0,w:1,h:1};
   const k=Math.max(.001,Math.min((W-14)/(box.w*w),(H-14)/(box.h*h)));
   pos={x:(W-box.w*w*k)/2-box.x*w*k,y:(H-box.h*h*k)/2-box.y*h*k,w:w*k,h:h*k};
   canvas.width=Math.ceil(W*dpr);canvas.height=Math.ceil(H*dpr);
   ctx.scale(dpr,dpr);
   const drawRect=(b,col,width=1.5)=>{
     ctx.lineWidth=width;ctx.strokeStyle=col;
     ctx.strokeRect(pos.x+b.x*pos.w,pos.y+b.y*pos.h,b.w*pos.w,b.h*pos.h);
   };
   ctx.drawImage(bitmap,pos.x,pos.y,pos.w,pos.h);
   if(showMask||mode==='mask'){
     const overlay=el('canvas');overlay.width=w;overlay.height=h;
     const cx=overlay.getContext('2d'),im=cx.createImageData(w,h);
     const colours=[[0,0,0,0],[0,205,252,95],[255,172,26,175],[162,119,255,170]];
     for(let i=0;i<item.mask.length;i++)if(item.mask[i])im.data.set(colours[item.mask[i]],4*i);
     cx.putImageData(im,0,0);ctx.drawImage(overlay,pos.x,pos.y,pos.w,pos.h);
   }
   for(const [i,b] of ref.views.entries()){
     if(zoom&&v!==b)continue;
     const x=pos.x+b.x*pos.w,y=pos.y+b.y*pos.h,bw=b.w*pos.w,bh=b.h*pos.h;
     ctx.save();
     ctx.beginPath();ctx.rect(x,y,bw,bh);ctx.clip();
     if(b.mirror){
       const copy=el('canvas');copy.width=canvas.width;copy.height=canvas.height;
       copy.getContext('2d').drawImage(canvas,0,0);
       ctx.translate(x*2+bw,0);ctx.scale(-1,1);
       ctx.clearRect(x,y,bw,bh);ctx.drawImage(copy,0,0,canvas.width/dpr,canvas.height/dpr);
     }
     if(compare&&!b.hide&&comparison.has(b.side)){
       const {pic,scale}=comparison.get(b.side),top=b.points.head,feet=b.points.feet;
       const z=clamp(+b.zoom||100,25,400)*.01;
       const height=Math.max(.03,feet.y-top.y)*pos.h*scale*z;
       const cx=pos.x+((feet.x+top.x)*.5+b.w*clamp(+b.dx||0,-100,100)*.01)*pos.w;
       const cy=pos.y+((feet.y+top.y)*.5+b.h*clamp(+b.dy||0,-100,100)*.01)*pos.h;
       ctx.drawImage(pic,cx-height*.32,cy-height*.5,height*.64,height);
     }
     if(v===b&&showMarks&&mode!=='mask'&&mode!=='portrait'){
       for(const [name,p] of Object.entries(b.points)){
         if(!signal(b,name)||p.hidden)continue;
         const px=pos.x+p.x*pos.w,py=pos.y+p.y*pos.h;
         if(name.endsWith('A')&&b.points[name.slice(0,-1)+'B']&&!/^(wrist|elbow|knee|ankle)/.test(name)){
           const pair=b.points[name.slice(0,-1)+'B'];
           if(!pair.hidden){
             ctx.beginPath();ctx.moveTo(px,py);ctx.lineTo(pos.x+pair.x*pos.w,pos.y+pair.y*pos.h);
             ctx.strokeStyle='#7ed9f4ab';ctx.lineWidth=1;ctx.stroke();
           }
         }
         ctx.beginPath();ctx.arc(px,py,name===focus?6:3.5,0,Math.PI*2);
         ctx.fillStyle=p.locked?'#f68f25':name===focus?'#fcde70':p.origin==='manual'?'#8cffb5':'#84efff';
         ctx.fill();ctx.strokeStyle='#05283d';ctx.lineWidth=1.5;ctx.stroke();
       }
     }
     if(ref.portrait)drawRect(ref.portrait,'#ffc549',2);
     ctx.restore();
     const selected=b===v;
     drawRect(b,selected?'#42dfff':'#c6def2',selected?2:1);
     if(frontal(b)){
       const p=b.points[(b.side==='front')?'shouldersA':'shouldersB'];
       if(!p.hidden){
         const markX=pos.x+(b.mirror?2*b.x+b.w-p.x:p.x)*pos.w,markY=pos.y+p.y*pos.h;
         ctx.fillStyle='#063959';ctx.beginPath();ctx.arc(markX,markY-15,9,0,Math.PI*2);ctx.fill();
         ctx.font='bold 11px Segoe UI';ctx.fillStyle='#dbfaff';ctx.fillText(t('П','R'),markX-4,markY-11);
       }
     }
     ctx.fillStyle=selected?'#126be6':'#22374b';ctx.fillRect(x,y,21,19);
     ctx.font='bold 12px Segoe UI';ctx.fillStyle='white';ctx.fillText(i+1,x+6,y+14);
   }
   if(drag?.box)drawRect(drag.box,'#ffb247',2);
 }
 function cursor(e){
   const r=canvas.getBoundingClientRect();
   let x=clamp((e.clientX-r.left-pos.x)/pos.w),y=clamp((e.clientY-r.top-pos.y)/pos.h);
   if(v.mirror&&mode!=='box')x=clamp(v.x*2+v.w-x);
   return {x:round(x),y:round(y)};
 }
 function move(p){
   const marker=v.points[focus];
   if(!marker||marker.locked)return;
   marker.x=round(clamp(p.x,v.x,v.x+v.w));marker.y=round(clamp(p.y,v.y,v.y+v.h));
   marker.origin='manual';marker.hidden=false;
 }
 function paint(p){
   const patches=item.ref.brush;
   if(patches.length>=2500){status.textContent=t('Уберите лишние мазки.','Remove extra brush strokes.');return}
   const patch={...p,value:toolValue,size,stroke:drag.stroke};
   patches.push(patch);paintMask(item,item.mask,patch);
 }
 canvas.onpointerdown=e=>{
   if(!pos||busy||drag||e.button!==0)return;
   canvas.focus();
   const p=cursor(e);
   if(mode==='points'){
     if(!zoom&&!v.mirror){
       const hit=item.ref.views.find(a=>p.x>=a.x&&p.x<=a.x+a.w&&p.y>=a.y&&p.y<=a.y+a.h);
       if(hit&&hit!==v){changeFrame(hit);return}
     }
     const pts=Object.entries(v.points).filter(([k,a])=>signal(v,k)&&!a.hidden);
     const distance=a=>Math.hypot((a[1].x-p.x)*pos.w,(a[1].y-p.y)*pos.h);
     pts.sort((a,b)=>distance(a)-distance(b));
     if(pts.length&&distance(pts[0])<17)focus=pts[0][0];
     else return;
   }
   canvas.setPointerCapture(e.pointerId);
   drag={start:p,stroke:item.ref.brush.length+1,points:structuredClone(v.points),length:item.ref.brush.length};
   if(mode==='mask')paint(p);
   draw();
 };
 canvas.onpointermove=e=>{
   if(!drag||busy)return;
   const p=cursor(e),a=drag.start;
   if(mode==='points')move(p);
   if(mode==='mask')paint(p);
   if(mode==='portrait'||mode==='box'){
     const x=clamp(Math.min(p.x,a.x),0,.99),y=clamp(Math.min(p.y,a.y),0,.99);
     drag.box=rect(x,y,Math.abs(a.x-p.x),Math.abs(a.y-p.y));
   }
   draw();
 };
 canvas.onpointerup=()=>{
   if(!drag)return;
   if(drag.box){
     if(mode==='portrait')putPortrait(drag.box);
     if(mode==='box'){reviewed.delete(item);Object.assign(v,drag.box);updateMarks(item,v,false)}
   }
   if(mode==='mask')item.ref.views.forEach(q=>updateMarks(item,q));
   drag=null;render();
 };
 canvas.onpointercancel=()=>{
   if(!drag)return;
   v.points=drag.points;
   if(mode==='mask'){
     item.ref.brush.length=drag.length;item.mask=item.initial.slice();
     for(const p of item.ref.brush)paintMask(item,item.mask,p);
   }
   drag=null;render();
 };
 canvas.onkeydown=e=>{
   if(mode!=='points'||busy)return;
   const dir={ArrowUp:[0,-1],ArrowDown:[0,1],ArrowLeft:[-1,0],ArrowRight:[1,0]}[e.key];
   if(!dir)return;
   e.preventDefault();e.stopPropagation();
   const p=v.points[focus],step=e.shiftKey?6:1;
   move({x:p.x+dir[0]*(v.mirror?-1:1)*step/item.w,y:p.y+dir[1]*step/item.h});if(dirty)render();else draw();
 };
 async function outline(side){
   const img=new Image();
   img.src=await view.capture(side==='angle'?'threeQuarter':side,320,500,'mask',true);await img.decode();
   const pic=el('canvas');pic.width=320;pic.height=500;
   const cx=pic.getContext('2d',{willReadFrequently:true});
   cx.drawImage(img,0,0);
   const original=cx.getImageData(0,0,320,500).data,edge=cx.createImageData(320,500);
   const body=i=>original[i*4]>0&&original[i*4+3]>0;
   let low=500,high=0;
   for(let i=0;i<160000;i++)if(body(i)){
     const y=Math.floor(i/320);
     low=Math.min(low,y);high=Math.max(high,y);
     if(!body(i+1)||!body(i-1)||!body(i+320)||!body(i-320))edge.data.set([255,89,80,255],i*4);
   }
   cx.putImageData(edge,0,0);comparison.set(side,{pic,scale:500/Math.max(1,high-low+1)});
 }
 async function run(apply){
   if(!actor||busy||apply&&pending())return;
   busy=true;work.inert=true;status.textContent=t('Сравниваем…','Comparing…');
   const before=structuredClone(actor.params),priorHeight=actor.fitHeight;
   try{
     const samples=items.flatMap(a=>a.ref.views.filter(b=>used(a,b))
       .map(b=>({asset:a.ref.asset,primary:b.primary,values:ratios(b,a.w/a.h)})));
     const {goals,conflicts}=combine(samples);
     const measure=async(initial=false)=>{
       // Compare body proportions at rest, never the pose or production camera.
       const clone={...actor,params:initial?original:actor.params,rotation:[0,0,0],position:[0,0,0],visible:true,pose:'stand',joints:{},pins:{},hands:{},contact:'none',
         clothes:{...actor.clothes,jacket:false,skirt:{visible:false}}};
       await view.setScene({...scene,refs:[],objects:[clone]});
       return fitMeasures(view,actor);
     };
     if(apply){
       const baseline=await measure(true);
       const changed=await estimate(actor,goals,measure,section,height?height/100:0);
       if(changed.includes('height'))actor.fitHeight=height;
       if(changed.length){
         await trial.present(baseline,await measure(),measure,view,{height,goals});
         signature=inputs();dirty=true;
         appliedSources=[...new Set(samples.filter(s=>changed.some(k=>k!=='height'&&s.values[k]!=null&&
           (s.primary||!samples.some(other=>other.primary&&other.values[k]!=null)))).map(s=>s.asset))];
       }
       status.textContent=dirty?t('Предпросмотр · фигура ещё не сохранена','Preview · changes not yet saved'):
         t('Фигура не изменилась. Проверьте точки и закреплённые размеры.','No change. Check landmarks and locked measurements.');
     }else{
       await measure();status.textContent=t('Сравнение с 3D','3D comparison');
     }
     comparison.clear();
     for(const side of new Set(items.flatMap(x=>x.ref.views.map(b=>b.side))))
       if(['front','back','right','left','angle'].includes(side))await outline(side);
     compare=true;
     if(!goals.depth)status.textContent+=t(' · Глубина от шаблона',' · Depth from template');
     render();
   }catch{
     resetTrial();actor.params=before;actor.fitHeight=priorHeight;compare=false;render();
     status.textContent=t('Не удалось сравнить. Можно настроить вручную.','Comparison failed. Adjust manually.');
   }finally{busy=false;work.inert=false}
 }
 trial.toggle.addEventListener('click',render);
 const observer=new ResizeObserver(draw);observer.observe(pane);
 render();
 return done;
}
