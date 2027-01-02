import {t,el,row,space,btn,select,hint,note,tr,modal,check} from './ui.mjs';
import {fabricSettings} from './canvas/fabric.mjs';
import {garment} from './canvas/schema.mjs';

// Exercise the real viewport and the same freeze operation as the inspector.
// The saved version joins the branch/recovery round trip in ShapeProbe.cs.
export async function clothProbe(view,after,fixture){
 const o=after.objects[0],g=o.clothes;
 const depth=view.measure(o.id).depth;
 const f=g.fabric={mode:'live',shortenL:fixture.shortenL};
 g.jacket=true;
 async function mount(){await view.setScene(after);return view.cloth(o.id)}
 const mesh=await mount();
 const control=new AbortController();
 let cancelled=false;
 try{await mesh.bake(control.signal,()=>control.abort())}
 catch(error){if(error.name!=='AbortError')throw error;cancelled=true}
 f.save=await mesh.bake();f.mode='fixed';
 const first=await mount();
 f.direction='up';
 const stale=(await mount()).stale;
 f.direction='down';
 const restored=await mount();
 return {count:first.count,deltaZ:restored.deltaZ,cancelled,stale,
   restored:first.valid&&restored.valid&&first.deltaZ===restored.deltaZ&&depth===view.measure(o.id).depth};
}

export function cloth(ctx,body){
 const obj=ctx.object(),g=obj.clothes;
 const hair=t('Движение волос под тяжестью','Hair gravity');
 if(g.hairVisible!==false)body.append(check(hair,g.hairGravity!==false,v=>{g.hairGravity=v;ctx.edit(hair)}));
 if(g.cut!=='open'){
   for(const [key,name] of Object.entries(tr({topSleeve:['Рукав футболки','Shirt sleeve'],trouserLength:['Длина брюк','Trouser length']}))){
     const r=el('input');r.type='range';r.min=0;r.max=1;r.step=.01;r.value=g[key]??(key==='topSleeve'?0:1);
     r.setAttribute('aria-label',name);
     r.onchange=()=>{g[key]=Number(r.value);ctx.edit(name)};
     body.append(row(name,r));
   }
 }
 const s={visible:false,color:'#647597',length:.64,flare:.38,pleats:.35,...g.skirt};
 const skirt=t('Юбка','Skirt');
 const set=(key,value)=>{g.skirt={...s,[key]:value};ctx.edit(skirt)};
 body.append(check(skirt,s.visible,v=>set('visible',v)));
 if(s.visible){
   const color=el('input');color.type='color';color.value=s.color;
   color.onchange=()=>set('color',color.value);
   body.append(row(t('Цвет юбки','Skirt colour'),space(),color));
   if(g.jacket){
     const order=t('На талии','At the waist');
     body.append(row(order,select(tr({under:['Под курткой','Under jacket'],over:['Над курткой','Over jacket']}),
       s.layer??'under',v=>set('layer',v),order)));
   }
   s.fit??=.5;s.drape??=.62;
   for(const [key,name] of Object.entries(tr({length:['Длина юбки','Skirt length'],flare:['Расклешение','Flare'],pleats:['Складки юбки','Skirt folds'],
     drape:['Провисание юбки','Skirt drape'],fit:['Прилегание юбки','Skirt fit']}))){
     const r=el('input');r.type='range';r.min=0;r.max=1;r.step=.01;r.value=s[key];r.setAttribute('aria-label',name);
     r.onchange=()=>set(key,Number(r.value));body.append(row(name,r));
   }
   panel(ctx,body,obj,g.skirt,true);
 }
 if(!g.jacket)return;
 panel(ctx,body,obj,g,false);
}

function panel(ctx,body,obj,g,skirt){
 const current=()=>skirt?ctx.view.cloth(obj.id)?.skirt:ctx.view.cloth(obj.id);
 const f=fabricSettings(g.fabric),net=current();
 const update=(patch,title)=>{
   if(ctx.object()!==obj)return;
   g.fabric={...g.fabric,...patch};
   return ctx.edit(title);
 };
 const bakeLabel=t('Рассчитать и закрепить','Solve and freeze');
 async function freeze(){
   if(!net||ctx.pending)return;
   const control=new AbortController(),bar=el('progress');
   bar.value=0;bar.max=1;bar.style.width='100%';
   const cancel=()=>control.abort();
   const dialog=modal(bakeLabel,bar,btn(t('Отменить','Cancel'),cancel));
   dialog.onclose=dialog.oncancel=cancel;
   try{
     const save=await net.bake(control.signal,p=>{bar.value=p});
     if(!dialog.open||control.signal.aborted||ctx.object()!==obj||current()!==net)return;
     await update({mode:'fixed',save},bakeLabel);
   }catch(error){
     if(!control.signal.aborted)note(t('Не удалось рассчитать ткань. Предыдущая версия сохранена.',
       'Cloth calculation failed. The previous version is unchanged.'),true);
   }finally{
     if(dialog.onclose===cancel){dialog.onclose=dialog.oncancel=null;dialog.close()}
   }
 }
 const mode=skirt?t('Динамика юбки','Skirt dynamics'):t('Динамика куртки','Jacket dynamics');
 const modes=tr({off:['Выключена','Off'],live:['Упрощённо при движении','Quick preview']});
 if(f.save)modes.fixed=t('Закреплённая сетка','Frozen mesh');
 const start=btn(bakeLabel,freeze,'primary');
 start.disabled=!net;
 body.append(el('h3','',mode),select(modes,f.mode,x=>update({mode:x},mode),mode),start);
 if(net?.stale)body.append(hint(t('Посадка или поза изменились. Прежняя сетка сохранена. Рассчитайте заново.',
    'The cut or pose has changed. The previous mesh is preserved. Solve again.')));
 if(net?.valid&&f.mode==='fixed')body.append(hint(t('Сетка закреплена. Складки можно поправить вручную.',
    'Mesh frozen. You can still adjust folds.')));
 if(net?.contact?.blocked)body.append(hint(t('Ткань зажата. Сдвиньте опору или уменьшите зазор.',
    'Cloth is trapped. Move the support or reduce the gap.')));
 else if(net?.contact?.corrected)body.append(hint(t('Ткань касается опоры.','Cloth touches a support.')));
 if(f.save)body.append(btn(t('Снять фиксацию','Unfreeze'),()=>update({mode:'live',save:null},mode)));
 function slider(key,label,lo=0,hi=1,step=.01){
   const r=el('input'),value=el('output','',String(f[key]));
   r.type='range';r.min=lo;r.max=hi;r.step=step;r.value=f[key];r.setAttribute('aria-label',label);
   r.oninput=()=>{value.textContent=r.value};
   r.onchange=()=>update({[key]:Number(r.value)},label);
   body.append(row(el('span','clip',label),space(),value),row(r));
 }
 const direction=t('Тяжесть ткани','Cloth gravity');
 const gravity=f.gravity??obj.gravity;
 body.append(check(direction,gravity,v=>update({gravity:v},direction)));
 if(gravity)body.append(row(t('Направление','Direction'),select(tr({
   down:['Вниз','Down'],up:['Вверх','Up'],left:['Влево','Left'],right:['Вправо','Right'],
   front:['Вперёд','Forward'],back:['Назад','Back'],none:['Нет','None']
 }),f.direction,x=>update({direction:x},direction),direction)));
 slider('wind',t('Боковой ветер','Crosswind'),-1);
 slider('stiffness',t('Жёсткость','Stiffness'));
 slider('friction',t('Трение','Friction'));
 slider('stretch',t('Эластичность','Stretch'));
 slider('thickness',t('Толщина, мм','Thickness, mm'),1,8,.5);
 slider('gap',t('Зазор между слоями, мм','Layer gap, mm'),1,22,.5);
 if(!skirt){
   const zip=t('Жёсткая застёжка','Rigid zipper');
   const fixed=t('Сохранять ширину при правке тела','Keep width when reshaping body');
   body.append(check(zip,!!f.fastened,v=>update({fastened:v},zip)));
   if(net?.width)body.append(check(fixed,!!g.keepWidth,v=>{g.keepWidth=v?[...net.width]:null;ctx.edit(fixed)}));
   if(net?.tight)body.append(hint(t('Ширины не хватает. Вещь растянута по телу.','Too narrow. Garment stretched around body.')));
 }
 if(skirt||!g.pinned){
   body.append(el('h3','',t('Нижний край','Hem')),hint(t('Влево — ниже, вправо — выше.','Drag left to lower, right to lift.')));
   slider('hemL',t('Левый край','Left edge'),-1);
   slider('hemR',t('Правый край','Right edge'),-1);
 }
 if(!skirt){
   body.append(el('h3','',t('Рукава','Sleeves')));
   slider('shortenL',t('Поднять левый','Raise left'));
   slider('shortenR',t('Поднять правый','Raise right'));
 }
 slider('creaseL',t('Складки слева','Left folds'),-1);
 slider('creaseR',t('Складки справа','Right folds'),-1);
 const reset=skirt?t('Вернуть посадку юбки','Reset skirt fit'):t('Вернуть посадку куртки','Reset jacket fit');
 body.append(btn(reset,()=>{
   if(skirt)Object.assign(g,{length:.64,flare:.38,pleats:.35,fit:.5,drape:.62});
   else for(const key of ['sleeve','drape','folds','fit','slide','pinned'])g[key]=garment[key];
   delete g.keepWidth;
   g.fabric={...g.fabric,mode:'live',hemL:0,hemR:0,shortenL:0,shortenR:0,creaseL:0,creaseR:0};
   return ctx.edit(reset);
 }));
}
