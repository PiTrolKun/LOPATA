import {probeForm} from './form-probe.mjs';
import {conflicts,confirmRelease} from './measurements.mjs';
import {$,el,div,row,heading,btn,tool,space,select,check,language,english,t,tr,hint,ask,modal,note,img,icon,assetURL,kinds,views} from './ui.mjs';
import {createCanvas,defaultScene,makeObject,controls} from './canvas/index.mjs';
import {inspect,names,human,regions} from './inspector.mjs';
import {fit} from './fit.mjs';
import {output,compare,gallery} from './output.mjs';
import {clothProbe} from './cloth.mjs';
import {probeFit} from './fit-probe.mjs';
import {probePose} from './pose-probe.mjs';
import {probeContacts} from './contact-probe.mjs';
import {probeSketch} from './sketch-probe.mjs';
import {jointLabel} from './pose-controls.mjs';
import {savePart as storeBodyPart,parts as libraryOfParts} from './parts.mjs';
import {keys} from './keys.mjs';

const bridge=window.chrome.webview, pending=new Map();
let number=0;
function request(op,data={}){
 return new Promise((resolve,reject)=>{
   const id=++number;pending.set(id,{resolve,reject});
   try{bridge.postMessage({id,op,data,v:1})}catch(err){pending.delete(id);reject(err)}
 })
}
const failure=e=>{note(e?.message||String(e),true);if($('modal').open)$('modal').append(hint(e?.message||String(e)))};
window.addEventListener('unhandledrejection',e=>failure(e.reason));
window.addEventListener('error',e=>failure(e.error||e.message));
bridge.addEventListener('message',({data:m})=>{
 if(m.type==='blur'){window.dispatchEvent(new Event('blur'));return}
 if(m.type==='restored'){
   replace(m.result).then(()=>$('modal').querySelector('.result-strip')?.dispatchEvent(new Event('restored')));
   return
 }
 if(m.type==='progress'){
   const messages=tr({audit:['Проверка Blender','Checking Blender'],prepare:['Подготовка Blender','Preparing Blender'],render:['Рендер кадра','Rendering'],verify:['Проверка результата','Checking output']});
   $('work').textContent=messages[m.stage]||m.stage;return
 }
 const task=pending.get(m.id);if(!task)return;
 pending.delete(m.id);if(m.ok)task.resolve(m.result);else task.reject(Error(m.error))
});
const prefs={sessions:{},favs:[],keys:{},hidden:[],level:1,parts:[],views:['front','side'],...JSON.parse(localStorage.getItem('prefs1')||'{}')};
const ui={id:'actor',tab:'body',mode:'basic',region:'tummy',active:0};
const config={tool:'select',axis:null,grid:true,wire:false,radius:.08,strength:.3,falloff:.5,mirror:true,brush:'pull',...prefs.tools};
let view,p,scene,initial,focusViews,dirty=false,chain=Promise.resolve(),generation=0;
const ctx={ui,prefs,config,get view(){return view},get scene(){return scene},get project(){return p},get pending(){return dirty},
 request,edit,change,persist,configure,refresh,tab,setViews,replace,object:()=>scene.objects.find(o=>o.id===ui.id)||scene.objects[0],
 startValue:k=>initial?.objects.find(o=>o.id===ui.id)?.params?.[k]??0,
 compare:()=>compare(ctx),output:()=>output(ctx),savePart,parts,preview:()=>view.setScene(scene),fitSize,
 action:async fn=>{try{await fn()}catch(err){failure(err)}},
 save:copy=>save(!!copy),jump:i=>jump(i),getScene:revision=>request('scene',{revision})};
function persist(){
 prefs.tools={...config,axis:null};
 if(p&&view){
   const {tab,region,mode,id,section,side,bodyMode}=ui;
   delete prefs.sessions[p.id];
   prefs.sessions[p.id]={tab,region,mode,id,section,side,bodyMode,views:prefs.views,focusViews,workViews:ui.workViews,angles:view.getViews?.(),tool:config.tool};
   if(Object.keys(prefs.sessions).length>32)delete prefs.sessions[Object.keys(prefs.sessions)[0]]
 }
 try{localStorage.setItem('prefs1',JSON.stringify(prefs))}
 catch{note(t('Не удалось сохранить настройки вида.','Could not save display preferences.'),true)}
}
let persistTimer;
for(const event of ['pointerup','wheel','keyup'])window.addEventListener(event,()=>{
 clearTimeout(persistTimer);persistTimer=setTimeout(()=>{if(p)persist()},280)
},{passive:true});
window.addEventListener('pagehide',()=>{if(p)persist()},{once:true});
function configure(){
 view.configure({...config,listing:!!(ui.section||ui.query),sculptBare:ui.tab==='body'&&ui.mode==='sculpt'&&prefs.sculptBare!==false,tape:ui.tab==='body'&&ui.mode==='exact'?ui.tape:null,views:prefs.views,id:ui.id,region:ui.region,tab:ui.tab,level:prefs.level,light:!document.documentElement.classList.contains('light')});
 persist()
}
ctx.applyPins=updated=>{scene=updated};
function restoreLayout(){
 for(const key of ['left','right','bottom']){
   document.body.classList.toggle('no-'+key,prefs.hidden.includes(key));
   if(prefs[key])document.documentElement.style.setProperty('--'+key,prefs[key]+'px');
   else document.documentElement.style.removeProperty('--'+key)
 }
 const show=prefs.leftForced&&!prefs.hidden.includes('left');
 $('left').classList.toggle('force',!!show);document.querySelector('main').classList.toggle('force',!!show)
}
function showProperties(){
 if(!prefs.hidden.includes('right'))return;
 prefs.hidden=prefs.hidden.filter(k=>k!=='right');restoreLayout()
}
function layouts(){
 const buttons=Object.entries(tr({left:['Сцена','Scene'],right:['Свойства','Inspector'],bottom:['Варианты','Variants']})).map(([k,l])=>btn(l,()=>{
    if(k==='left'&&innerWidth<=880&&!prefs.leftForced){prefs.leftForced=true;prefs.hidden=prefs.hidden.filter(x=>x!==k)}
    else prefs.hidden=prefs.hidden.includes(k)?prefs.hidden.filter(x=>x!==k):[...prefs.hidden,k];
    restoreLayout();persist()
 }));
 const level=select(tr({0:['Манекен','Mannequin'],1:['Детальное тело','Detailed body'],2:['Скульптура','Sculpture'],3:['Чистовой вид','Final look']}),prefs.level,k=>{
    prefs.level=+k;configure()
 });
 $('layouts').replaceChildren(level,...buttons,btn('↺',()=>{prefs.hidden=[];delete prefs.left;delete prefs.right;delete prefs.bottom;delete prefs.leftForced;restoreLayout();persist()}));
 for(const [id,key] of [['splitL','left'],['splitR','right']]){
   const handle=$(id);
   handle.onpointerdown=e=>handle.setPointerCapture(e.pointerId);
   handle.onpointermove=e=>{if(handle.hasPointerCapture(e.pointerId)){
     prefs[key]=Math.max(key==='right'?254:145,Math.min(innerWidth*.36,key==='left'?e.clientX-48:innerWidth-e.clientX));restoreLayout()
   }};handle.onpointerup=persist
 }
 restoreLayout()
}
async function replace(next,remount=true){
 if(!next)return;
 const switched=!p||next.id!==p.id;
 p=next;scene=structuredClone(p.scene);
 for(const o of scene.objects)if(human(o))for(const c of controls)o.params[c.id]??=0;
 if(switched){
   const session=prefs.sessions[p.id];
   initial=await ctx.getScene(p.history.at(-1).id);
   ui.id=session?.id||scene.objects[0].id;
   ui.region=session?.region||'tummy';ui.tab=session?.tab||'body';ui.mode=session?.mode||'basic';
   ui.section=session?.section||'';ui.side=session?.side||'';ui.bodyMode=session?.bodyMode||ui.mode;
   ui.query='';ui.tape=null;
   config.tool=session?.tool||'select';config.axis=null;focusViews=session?.focusViews;ui.workViews=session?.workViews;
   prefs.views=session?.views||['front','side'];ui.active=0;view.reset();
   if(session?.angles)view.restoreViews?.(session.angles)
   if(view.selectedJoint())view.selectJoint(null);
 }
 if(!scene.objects.some(o=>o.id===ui.id))ui.id=scene.objects[0].id;
 if(!human(ctx.object())&&['body','face','clothes','changes','fav'].includes(ui.tab))ui.tab='scene';
 if(remount)await view.setScene(scene);
 configure();refresh()
}
function change(operation,value='',next){
 const serial=++generation;dirty=true;
 const copy=next?structuredClone(next):undefined;
 chain=chain.then(async()=>{
   try{
     if(operation==='edit'&&p.history[0].id!==p.revision){
       if(!window.confirm(t('Продолжить отсюда в новом варианте?','Continue from here in a new variant?'))){
         await replace(p);return
       }
     }
     if(operation==='edit')for(const obj of copy.objects){
       if(!obj.measurementLocks)continue;
       const blocked=conflicts(view,obj,p.scene.objects.find(old=>old.id===obj.id));
       if(blocked.length&&!confirmRelease(obj,blocked)){await replace(p);return}
     }
     const response=await request('change',{operation,value,scene:copy,sequence:p.sequence});
     if(serial===generation){await replace(response);note(value&&operation==='edit'?value:t('Черновик сохранён','Draft saved'))}
     else p=response
   }catch(e){try{await replace(await request('sync'))}catch{}failure(e)}
   finally{if(serial===generation)dirty=false}
 });
 return chain
}
function edit(label){return change('edit',label,scene)}
async function save(copy=false){await chain;if(!p)return;if(await request('save',{copy}))note(t('Проект сохранён','Project saved'))}
function jump(offset){const target=p.history[p.history.findIndex(x=>x.id===p.revision)+offset];if(target)change('jump',target.id)}
function setViews(a){prefs.views=a;ui.active=0;configure();overlay()}
function overlay(){
 $('overlay').replaceChildren(...prefs.views.map((key,i)=>{
   const b=btn(views()[key]+'  ⌄',()=>{
     clearTimeout(b.timer);b.timer=setTimeout(()=>{
       modal(t('Ракурс','View'),div('wrap',...Object.entries(views()).map(([k,l])=>btn(l,()=>{
         $('modal').close();const list=prefs.views.slice();list[i]=k;setViews(list)
       }))),btn(t('Анфас и профиль','Front and profile'),()=>{$('modal').close();setViews(['front','side'])}),
       btn(t('Показать целиком','Frame all'),()=>{$('modal').close();view.reset()}))
     },310)
   });
   b.title=t('Двойной щелчок — развернуть или вернуть','Double-click to maximise or restore');
   b.ondblclick=()=>{clearTimeout(b.timer);if(prefs.views.length>1){focusViews=prefs.views.slice();setViews([key])}else setViews(focusViews||['front','side'])};
   const zoom=div('zoom-tools',btn('−',()=>view.zoom(1/1.2,i)),btn('+',()=>view.zoom(1.2,i)),
     tool('boxSelect',t('К выделению','Frame selection'),()=>view.focus(ui.region)));
   return div('',b,zoom)
 }))
}
function chooseTool(key){
 config.tool=key;config.axis=null;
 if(key==='sculpt'){
   if(!human(ctx.object()))return;
   showProperties();ui.mode='sculpt';ui.tab='body';ui.bodyMode='sculpt';$('inspector').scrollTop=0
 }
 else if(ui.mode==='sculpt'){ui.mode='basic';if(key!=='pose')ui.bodyMode='basic'}
 if(key==='pose'){ui.tab='pose';showProperties()}
 configure();refresh()
}
ctx.chooseTool=chooseTool;
function tab(name){
 if(['body','face','clothes','fav','changes'].includes(name)&&!human(ctx.object())){
   const actor=scene.objects.find(o=>human(o)&&o.visible!==false);
   if(!actor){note(t('Сначала добавьте фигуру.','Add a figure first.'));return}
   ui.id=actor.id;
 }
 showProperties();
 if(ui.tab==='body')ui.bodyMode=ui.mode;
 const separate=k=>['face','camera','light'].includes(k);
 if(separate(name)&&!separate(ui.tab))ui.workViews={layout:prefs.views.slice(),angles:view.getViews()};
 const previous=ui.tab;
 ui.tab=name;ui.mode=name==='body'?ui.bodyMode||'basic':'basic';ui.query='';
 config.tool=name==='pose'?'pose':ui.mode==='sculpt'?'sculpt':'select';$('inspector').scrollTop=0;
 if(name==='face'&&previous!==name){setViews(['front','side']);view.focus('head')}
 else if(name==='camera'||name==='light')setViews(['camera']);
 else if(!separate(name)&&separate(previous)){
   setViews(ui.workViews?.layout||['front','side']);
   view.restoreViews(ui.workViews?.angles||{});ui.workViews=null
 }
 configure();refresh()
}
function top(){
 $('file').replaceChildren(el('span','clip',p.name),icon('down'));
 $('file').onclick=()=>modal(p.name,btn(t('Имя проекта','Project name'),()=>ask(t('Имя проекта','Project name'),p.name,s=>change('title',s))),
   btn(t('Сохранить копию','Save a copy'),()=>{$('modal').close();save(true)}),btn(t('Новый или открыть…','New or open…'),async()=>start(await request('recent'))),
   btn(t('Кадры и рисунки','Frames and drawings'),()=>gallery(ctx)));
 $('undo').disabled=p.revision===p.history.at(-1).id;$('redo').disabled=p.revision===p.history[0].id;
 $('tabs').replaceChildren(...['body','face','pose','clothes','camera','light'].map(k=>btn(names()[k],()=>tab(k),ui.tab===k?'chosen':'',k)));
 const tools=tr({select:['Выбрать','Select'],move:['Переместить · V','Move · V'],rotate:['Повернуть · R','Rotate · R'],scale:['Масштаб · S','Scale · S'],sculpt:['Лепка · B','Sculpt · B'],pose:['Поза','Pose'],pan:['Рука · Пробел','Hand · Space'],orbit:['Осмотреть','Orbit'],boxSelect:['Рамка · B','Box select · B']});
 if(ctx.shortcut){
   for(const [key,action] of Object.entries({move:'moveTool',rotate:'rotate',scale:'scale',sculpt:'brush',boxSelect:'box',pan:'pan'}))
     tools[key]=tools[key].split(' · ')[0]+' · '+ctx.shortcut(action);
   for(const key of ['undo','redo']){
     const b=$(key);b.title=b.title.split(' · ')[0]+' · '+ctx.shortcut(key);b.setAttribute('aria-label',b.title)
   }
 }
 $('tools').replaceChildren(...Object.entries(tools).map(([k,l])=>tool(k,l,()=>chooseTool(k),config.tool===k)),
   space(),tool('grid',t('Сетка','Grid'),()=>{config.grid=!config.grid;configure();top()},config.grid),
   tool('scene',t('Каркас','Wireframe'),()=>{config.wire=!config.wire;configure();top()},config.wire))
}
async function addObject(kind,fresh=false,refs=[]){
 const obj=makeObject(kind,fresh?'actor':'o'+crypto.randomUUID().replaceAll('-',''));
 if(kind==='glb'){
   const [file]=await request('import',{kind});if(!file)return;
   obj.asset=file.asset;obj.name=file.name
   await chain;
   const trial=fresh?defaultScene():structuredClone(scene);
   trial.objects=fresh?[obj]:[...trial.objects,obj];
   try{await view.setScene(trial)}finally{await view.setScene(scene??defaultScene())}
 }
 if(fresh){
   await chain;
   showProperties();
   const initialScene=defaultScene();initialScene.objects=[obj];initialScene.refs=refs;
   await replace(await request('new',{name:t('Персонаж','Character'),scene:initialScene}))
 }else{
   if(human(obj))obj.position[0]=.7;
   scene.objects.push(obj);ui.id=obj.id;await edit(kinds()[kind])
 }
 $('modal').close();tab(human(obj)?'body':'scene')
}
function addMenu(fresh=false){
 const kindsList=fresh?['female','male','cat']:Object.keys(kinds());
 const m=modal(t('Добавить в сцену','Add to scene'),div('stack',...kindsList.map(k=>btn(kinds()[k],()=>addObject(k,fresh),'',humanKind(k)?'body':'scene'))),
   fresh?btn(t('Загрузить GLB','Import GLB'),()=>addObject('glb',true)):null);
 if(!p)m.onclose=async()=>{if(!p)start(await request('recent'))}
}
function humanKind(k){return k==='female'||k==='male'}
function tree(){
 const left=$('tree'),object=ctx.object();
 left.replaceChildren(heading(t('Сцена','Scene'),tool('plus',t('Добавить','Add'),()=>addMenu())));
 for(const o of scene.objects){
   const active=o.id===ui.id;
   const name=o.name||kinds()[o.kind];
   left.append(div('line'+(active?' selected':''),btn(el('span','clip',name),()=>{ui.id=o.id;tab('scene')},'',human(o)?'body':'scene'),
     tool(o.visible?'eye':'hide',t('Видимость','Visibility'),()=>{o.visible=!o.visible;edit(name)})));
   if(active&&human(o))for(const k of ['body','face','clothes'])left.append(div('line',btn('  '+names()[k],()=>tab(k),ui.tab===k?'active':'',k)))
 }
 for(const k of ['camera','light'])left.append(div('line',btn(names()[k],()=>tab(k),'',k)));
 const list=div('pad refs');
 const refs=scene.refs||[],sources=object?.referenceFit?.sources;
 const applied=ref=>Array.isArray(sources)&&sources.includes(ref.asset);
 const refAction=div('stack ref-action');
 if(refs.length){
   const used=refs.filter(applied).length;
   const state=!human(object)?t('Выберите фигуру для подгонки','Select a figure to fit'):
     used?t('В последней подгонке использовано снимков: ','Images used for the last fit: ')+used:
     refs.some(r=>r.views)?t('Разметка сохранена. Можно подогнать фигуру.','Annotations saved. Ready to fit.'):
       t('Снимок добавлен. Фигура пока не менялась по нему.','Image added. No fit applied yet.');
   refAction.append(hint(state),btn(t('Подогнать по фото','Fit from photo'),()=>fitRefs([])));
 }
 for(const [index,ref] of refs.entries()){
   const b=btn(img(assetURL(ref.asset)),()=>fitRefs([],index));
   b.title=ref.name+' · '+(applied(ref)?t('Участвовал в подгонке','Used in the last fit'):t('Открыть разметку','Open annotations'));
   b.classList.toggle('used',applied(ref));list.append(b);
 }
 list.append(tool('plus',t('Выбрать изображения','Add images'),()=>importRefs('image')));
 $('refs').replaceChildren(heading(t('Референсы','References'),tool('plus',t('Добавить','Add'),()=>importRefs('image'))),...(refs.length?[refAction]:[]),list);
 const size=view.measure();
 const calibrated=object?.fitHeight||object?.calibration;
 const format=x=>(x*100/(calibrated?1:size.height)).toFixed(1)+(calibrated?t(' см',' cm'):'%');
 $('meter').textContent=human(object)&&size?.waist?t('Талия ','Waist ')+format(size.waist)+t(' · глубина ',' · depth ')+format(size.depth)+(calibrated?'':t(' от высоты',' of height')):''
}
async function fitRefs(refs,selected=refs.length?(scene.refs?.length||0):0){
 const copy=structuredClone(scene);
 copy.refs=[...(copy.refs||[]),...refs];
 try{
   const result=await fit({scene:copy,refs:copy.refs,selected,id:ui.id,view,english,modal:$('modal')});
   if(result){
     const current=ctx.object()?.params;
     const after=result.objects.find(o=>o.id===ui.id)?.params;
     const changed=after&&Object.keys(after).some(k=>after[k]!==current?.[k]);
     scene=result;
     await edit(changed?t('Подгонка по видам','Fit to references'):t('Разметка без изменения фигуры','Annotations only'));
   }
 }finally{await view.setScene(scene);configure();refresh()}
}
async function importRefs(kind,fresh=false){
 const refs=await request('import',{kind});if(!refs.length)return;
 if(!fresh&&refs.length+(scene.refs?.length||0)>64)throw Error(t('В проекте можно оставить до 64 исходников.','A project can contain up to 64 sources.'));
 if(!fresh)return fitRefs(refs);
 const launch=async template=>{
   await addObject(template,true,refs);
   await fitRefs([])
 };
 const picker=modal(t('Основа для подгонки','Template to fit'),
   hint(t('Выберите исходную фигуру. После разметки её пропорции можно менять.','Choose the starting figure. You can edit its proportions after fitting.')),
   ...['female','male'].map(template=>btn(kinds()[template],()=>launch(template),'','body')),
   btn(t('Назад','Back'),async()=>start(await request('recent'))));
 if(!p)picker.onclose=async()=>{if(!p)start(await request('recent'))}
}
function start(recent=[]){
 const box=div('stack start');
 const add=(icon,name,caption,fn)=>box.append(btn(el('span','',name,hint(caption)),fn,'',icon));
 add('body',t('Создать с нуля','Start from scratch'),t('Взрослый манекен, кот или модель GLB','Adult template, cat or GLB'),()=>addMenu(true));
 add('photo',t('По изображению','From images'),t('Один кадр, лист или несколько видов','Single shot, sheet or several views'),()=>importRefs('image',true));
 add('face',t('Из базы персонажей','Character library'),t('Использовать копию образа','Use a copy of a look'),()=>importRefs('library',true));
 add('grid',t('По готовой карточке','From a card'),t('Выбрать основу или образ 2D-конструктора','Choose a base or a look from a 2D project'),()=>importRefs('card',true));
 const load=async data=>{await chain;const opened=await request('open',data);if(opened){
   const old=p;
   try{await replace(opened);await request('finishOpen',{accept:true})}
   catch(err){
     await request('finishOpen',{accept:false});if(old)await replace(old);else{p=null;scene=null}failure(err);return
   }
   $('modal').close()
 }};
 add('folder',t('Открыть проект','Open project'),t('.lopata3d · до 512 МиБ и 1024 ресурсов. Файл до 64 МиБ, GLB до 32 МиБ и 400 тыс. вершин, снимок до 40 Мп.','.lopata3d · up to 512 MiB and 1024 assets. File up to 64 MiB, GLB up to 32 MiB and 400k vertices, image up to 40 MP.'),()=>load({}));
 if(recent.length)box.append(btn(t('Восстановить черновик','Recover a draft'),()=>{
   const entries=recent.map(d=>btn(d.name+'  ·  '+new Date(d.time).toLocaleString(english?'en':'ru'),()=>load({draft:d.id})));
   const list=modal(t('Черновики','Drafts'),...entries,btn(t('Назад','Back'),()=>start(recent)));
   if(!p)list.onclose=()=>{if(!p)start(recent)}
 }));
 const m=modal($('title').textContent,box);
 if(!p){m.querySelector('.heading button').hidden=true;m.oncancel=e=>e.preventDefault();m.onclose=()=>{if(!p)start(recent)}}
}
const thumbs=new Map();
// Draw inactive branches without replacing the live scene or touching the author's camera.
let previews=Promise.resolve(),mini,releaseMini;
const visibleTiles=new IntersectionObserver(entries=>{
 for(const {target,isIntersecting} of entries){
   if(!isIntersecting||!target.isConnected)continue;
   visibleTiles.unobserve(target);
   const {revision,id,region,key}=target.dataset;
   previews=previews.then(async()=>{
     if(!target.isConnected)return;
     clearTimeout(releaseMini);
     try{
       if(!thumbs.has(key)){
         const saved=await ctx.getScene(revision);
         if(!target.isConnected)return;
         mini??=await createCanvas(div(''));
         await mini.setScene(saved);
         mini.configure({id:saved.objects.some(o=>o.id===id)?id:saved.objects[0].id,views:['front'],region});
         thumbs.set(key,mini.thumbnail(region,170,135))
       }
       if(target.isConnected)target.replaceChildren(img(thumbs.get(key)))
     }finally{
       releaseMini=setTimeout(()=>{mini?.dispose();mini=null},2500)
     }
   }).catch(()=>{target.title=t('Нет миниатюры','No thumbnail')})
 }
});
window.addEventListener('pagehide',()=>{visibleTiles.disconnect();mini?.dispose()},{once:true});
function branches(){
 visibleTiles.disconnect();
 const cards=div('cards'),history=$('history');
 const name=t('Вариант','Variant');
 const fork=()=>ask(t('Создать вариант отсюда','Branch from here'),name+' '+p.branches.length,l=>change('fork',l));
 const manage=()=>modal(name,btn(t('Переименовать','Rename'),()=>ask(name,p.branches.find(b=>b.id===p.branch).name,l=>change('rename',l))),
   btn(t('Сделать основным','Set as main'),()=>{$('modal').close();change('main')}),
   ...p.branches.map(b=>btn(t('Сравнить с ','Compare with ')+b.name,()=>compare(ctx,b.current))));
 const variants=$('variants');
 const old=variants.querySelector('.cards')?.scrollLeft||0;
 variants.replaceChildren(div('',el('h3','',t('Варианты','Variants')),row(tool('plus',t('Создать вариант отсюда','Branch from here'),fork),tool('compare',t('Сравнить и настроить','Manage and compare'),manage))),cards);
 const cacheKey=(revision)=>revision+'/'+ui.id+'/'+ui.region;
 try{thumbs.set(cacheKey(p.revision),view.thumbnail(ui.region,170,135))}catch{}
 if(thumbs.size>140)thumbs.delete(thumbs.keys().next().value);
 for(const b of p.branches){
   const image=thumbs.get(cacheKey(b.current));
   const btt=btn('',()=>b.id===p.branch?manage():change('switch',b.id),'tile'+(p.branch===b.id?' selected':''));
   btt.title=b.name+' · '+b.fork.slice(0,6);btt.append(div('',image?img(image):icon('body')),el('span','clip',(p.main===b.id?'★ ':'')+b.name));cards.append(btt)
   if(!image){
     const preview=btt.firstElementChild;
     Object.assign(preview.dataset,{revision:b.current,key:cacheKey(b.current),region:ui.region,id:ui.id});
     visibleTiles.observe(preview)
   }
 }
 cards.append(tool('plus',t('Создать вариант отсюда','Branch from here'),fork));cards.scrollLeft=old;
 history.replaceChildren(el('h3','',t('История','History')),...p.history.map(r=>btn(el('span','clip',r.label),()=>change('jump',r.id),r.id===p.revision?'active':'')))
}
function refresh(){if(!p)return;top();tree();inspect(ctx);overlay();branches();persist()}
function savePart(){return storeBodyPart(ctx)}
function parts(){return libraryOfParts(ctx)}
async function fitSize(id,measurement,wanted,base=1,unit=t('см','cm')){
 if(!Number.isFinite(wanted)||wanted<=0)return;
 if(dirty)return;
 const obj=ctx.object(),original=obj.params[id]??0,size=()=>view.measure()[measurement]??view.tape(measurement);
 const first=size();if(!Number.isFinite(first)||obj.locks?.includes(id))return;
 const copy=structuredClone(scene),candidate=copy.objects.find(o=>o.id===obj.id);
 const revision=p.revision;
 let best=original,actual=first,diff=Math.abs(first-wanted);
 const sample=async x=>{
   candidate.params[id]=x;await view.setScene(copy);
   const length=size();
   if(!Number.isFinite(length))throw Error(t('Мерка недоступна.','Measurement unavailable.'));
   if(Math.abs(length-wanted)<diff){diff=Math.abs(length-wanted);best=x;actual=length}
   return length
 };
 try{
   let a=original,b=original,step=first<wanted?1:-1;
   for(let i=0;i<14&&diff>.0001;i++){
     b=Math.max(-10000,Math.min(10000,original+step));
     const y=await sample(b);
     if((y-wanted)*step>=0||Math.abs(b)>=10000)break;
     a=b;step*=2
   }
   if(a>b)[a,b]=[b,a];
   for(let i=0;i<16&&diff>.0001;i++){
     const x=(a+b)/2;
     if(await sample(x)<wanted)a=x;else b=x
   }
 }finally{await view.setScene(scene)}
 if(revision!==p.revision||dirty)return;
 const format=x=>(x*100/base).toFixed(1)+' '+unit;
 if(diff>.002&&!window.confirm(t('Запрошено ','Requested ')+format(wanted)+t('. Ближайшая мерка ','. Closest measurement ')+format(actual)+t('. Применить?','. Apply?')))return;
 if(best!==original){obj.params[id]=Number(best.toFixed(5));await edit(t('Размер','Size')+' · '+measurement)}
}
async function probe(fixture){
 if(fixture.kind==='form')return request('probe',await probeForm(view,fixture));
 if(fixture.kind==='fit')return request('probe',await probeFit(view));
 if(fixture.kind==='pose')return request('probe',await probePose(view,fixture));
 if(fixture.kind==='contacts')return request('probe',await probeContacts(view,fixture));
 if(fixture.kind==='sketch')return request('probe',await probeSketch(view,fixture));
 const before=defaultScene(),o=before.objects[0];o.params.waist=fixture.waist;o.locks=['waist'];
 await view.setScene(before);const a=view.measure();
 const after=structuredClone(before);after.objects[0].params.tummy=fixture.tummy;
 await view.setScene(after);const b=view.measure();
 const ok=Math.abs(a.waist-b.waist)<=fixture.widthTolerance&&b.depth-a.depth>=fixture.depthDelta&&
    ['front','side','back'].every(k=>view.capture(k,160,240,'outline').length>300);
 const fabric=await clothProbe(view,after,fixture);
 await request('probe',{ok,before,after,a,b,fabric})
}
async function main(){
 const init=await request('hello',{features:['scene','select','transform','capture','cancel','dispose']});
 language(init.english);ctx.version=init.version;
 document.documentElement.classList.toggle('light',init.dark===false);
 $('title').textContent=t('3D-конструктор','3D Character Studio');$('brand').textContent=t('ЛОПАТА','LOPATA');
 view=await createCanvas($('canvas'),{
   onCommit:next=>{scene=next;edit(names()[ui.tab])},
   onSelect:({id,region})=>{ui.id=id;if(region)ui.region=region;
     if(!human(ctx.object())&&config.tool!=='pose')ui.tab='scene';
     else if(config.tool==='select'&&region){
       ui.tab=region==='head'?'face':'body';ui.section='';ui.query='';ui.tape=null;
       showProperties();$('inspector').scrollTop=0
     }
     configure();refresh()},
   jointLabel,onJoint:()=>{if(p&&ui.tab==='pose')inspect(ctx)},
   onActive:i=>ui.active=i,
   onContext:({id,region,hits=[]})=>{
     const choose=(object,area,key)=>{
       ui.id=object;ui.region=area||ui.region;ui.section='';ui.query='';ui.tape=null;
       $('modal').close();tab(key)
     };
     const menus=human(scene.objects.find(o=>o.id===id)||ctx.object())?['body','pose','clothes','scene']:['scene'];
     modal(regions()[region]||names().scene,
       ...menus.map(k=>btn(names()[k],()=>choose(id,region,k))),
       ...(hits.length>1?[hint(t('Под указателем · от ближнего к дальнему','Under pointer · nearest first')),...hits.map(hit=>{
         const o=scene.objects.find(o=>o.id===hit.id);
         return btn([o.name||kinds()[o.kind],regions()[hit.region]].filter(Boolean).join(' · '),
           ()=>choose(o.id,hit.region,human(o)?'body':'scene'))
       })]:[]))
   },
   onBrush:settings=>{Object.assign(config,settings);if(p)inspect(ctx)},onError:msg=>note(msg,true)
 });
 window.addEventListener('pagehide',()=>view.dispose(),{once:true});
 if(init.probe)return probe(init.probe);
 for(const [key,text,run] of [['undo',t('Отменить','Undo')+' · Ctrl+Z',()=>jump(1)],['redo',t('Повторить','Redo')+' · Ctrl+Shift+Z',()=>jump(-1)]]){
   const b=$(key);b.className='icon';b.title=text;b.append(icon(key));b.onclick=run
 }
 $('save').textContent=t('Сохранить','Save');$('save').onclick=()=>save();
 $('gallery').textContent=t('Кадры','Frames');$('gallery').title=t('Кадры и рисунки','Frames and drawings');
 $('gallery').onclick=async()=>{await chain;gallery(ctx)};
 $('output').textContent=t('Создать кадр','Create frame');$('output').onclick=async()=>{await chain;output(ctx)};
 $('cancel').textContent=t('Остановить','Cancel');$('cancel').onclick=()=>request('cancel');
 layouts();keys(ctx);
 if(init.project)await replace(init.project);else start(init.recent)
}
main().catch(e=>{failure(e);modal(t('Не удалось открыть холст','Viewport unavailable'),el('p','',String(e)),btn(t('Повторить','Retry'),()=>location.reload()))});
