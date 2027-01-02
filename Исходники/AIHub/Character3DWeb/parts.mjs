import {btn,tool,el,row,space,hint,modal,t,tr,img,div,select,english,note} from './ui.mjs';
import {createCanvas,defaultScene,makeObject,controls} from './canvas/index.mjs';
import {loadBody} from './canvas/actors.mjs';
import {sideKey,sideValue,setSideValue} from './canvas/schema.mjs';
import {covers} from './canvas/part-mask.mjs';

const names=()=>tr({tummy:['Живот','Abdomen'],waist:['Талия','Waist'],hip:['Таз и ягодицы','Pelvis and seat'],
 chest:['Грудь','Chest'],shoulder:['Плечи','Shoulders'],arm:['Руки','Arms'],hand:['Кисть','Hand'],
 thigh:['Бёдра','Thighs'],shin:['Голени','Calves'],height:['Рост','Height'],head:['Голова и шея','Head and neck'],
 nose:['Нос','Nose'],chin:['Подбородок','Chin'],mouth:['Рот','Mouth'],brows:['Брови','Eyebrows'],
 cheeks:['Скулы и щёки','Cheeks'],eyes:['Глаза','Eyes'],ears:['Уши','Ears'],build:['Телосложение целиком','Whole build']});
const sides=()=>tr({both:['Обе стороны','Both sides'],left:['Слева','Left'],right:['Справа','Right']});
const facial={nose:/^nose/,mouth:/^(lip|mouth|restLip|cornerRest)/,chin:/^chin/,brows:/^brow/,cheeks:/^cheek/,eyes:/^eye/,ears:/^ear/};
const schema='adult-mpfb-1';
function inRegion(c,region,side){
 if(['Мимика','Поза','Нагрузка','Контакт'].includes(c.group))return false;
 if(side==='left'&&c.id.endsWith('R')||side==='right'&&c.id.endsWith('L'))return false;
 if(side!=='both'&&!c.paired&&!/[LR]$/.test(c.id))return false;
 if(Object.hasOwn(facial,region))return c.group==='Черты лица'&&facial[region].test(c.id);
 if(c.group==='Черты лица'||region!=='build'&&['tone','spring'].includes(c.id))return false;
 if(/^(handSize|fingerLength|thumbLength)$/.test(c.id))return region==='hand'||region==='build';
 if(region==='hand')return false;
 if(region==='height')return c.id==='height';
 return region==='build'?c.region!=='head':c.region===region;
}
let body;
function mirrorIndex(b,at){
 const base=b.a.base,x=-base[3*at],y=base[3*at+1],z=base[3*at+2];
 let best=Infinity,index=at;
 for(let i=0;i<b.n;i++){
   const d=(base[3*i]-x)**2+(base[3*i+1]-y)**2+(base[3*i+2]-z)**2;
   if(d<best){best=d;index=i;if(d<1e-14)break}
 }
 return index
}
export async function snapshot(obj,region,side,project){
 const values={};
 for(const c of controls)if(inRegion(c,region,side)){
   values[c.id]=obj.params[c.id]??0;
   if(c.paired)for(const tag of ['L','R']){
     if(side!=='both'&&tag!==(side==='left'?'L':'R'))continue;
     const key=sideKey(c.id,tag);values[key]=obj.params[key]??0;
   }
 }
 const strokes=[];
 if(region!=='height'&&obj.sculpt?.length){
   const b=await(body??=loadBody());
   for(const s of obj.sculpt){
     if(!['pull','smooth','inflate','press'].includes(s.mode)||!Number.isInteger(s.at)||s.at<0||s.at>=b.n||s.muted||s.poseKey)continue;
     let at=s.at;
     if(!covers(b,at,region,side)&&s.mirror&&side!=='both')at=mirrorIndex(b,at);
     if(!covers(b,at,region,side))continue;
     const delta=s.delta.slice();if(at!==s.at)delta[0]*=-1;
     const clip=region==='build'&&s.partRegion?s.partRegion:region;
     strokes.push({at,delta,mode:s.mode,radius:s.radius,strength:s.strength,falloff:s.falloff,gain:s.gain,
       mirror:side==='both'&&s.mirror,partRegion:clip,partSide:side==='both'&&s.partSide?s.partSide:side});
   }
 }
 return {id:crypto.randomUUID(),kind:obj.kind,region,side,values,strokes,template:schema,version:3,
   scale:[...obj.scale],source:{project:project.id,revision:project.revision,object:obj.id},time:Date.now()};
}
export function compatible(a,obj){
 return obj?.kind===a.kind&&(!a.template||a.template===schema)&&(!a.version||[2,3].includes(a.version))&&Object.hasOwn(names(),a.region);
}
export function applyPart(obj,a,strength){
 const changed=[],locks=obj.locks??[];
 if(locks.includes('all')||!compatible(a,obj)||!Number.isFinite(strength)||strength<=0||strength>1)return changed;
 for(const c of controls){
   if(!inRegion(c,a.region,a.side??'both')||locks.includes(c.id))continue;
   const val=a.values?.[c.id];
   if(!Number.isFinite(val))continue;
   if(c.paired&&(a.side==='left'||a.side==='right'||['L','R'].some(tag=>locks.includes(sideKey(c.id,tag))))){
     let diff=false;
     for(const tag of ['L','R']){
       if((a.side==='left'&&tag!=='L')||(a.side==='right'&&tag!=='R')||locks.includes(sideKey(c.id,tag)))continue;
       const prev=sideValue(obj.params,c.id,tag),target=sideValue(a.values,c.id,tag);
       if(prev===target||!Number.isFinite(target))continue;
       setSideValue(obj.params,c.id,tag,prev+strength*(target-prev));diff=true;
     }
     if(!diff)continue;
   }else{
     const ids=[c.id];
     if(c.paired&&a.version===3)ids.push(sideKey(c.id,'L'),sideKey(c.id,'R'));
     let diff=false;
     for(const key of ids){
       const prev=obj.params[key]??0,target=a.values[key]??0;
       if(prev===target||!Number.isFinite(target))continue;
       obj.params[key]=prev+strength*(target-prev);diff=true;
     }
     if(!diff)continue;
   }
   changed.push(english?c.en:c.label);
 }
 if(!locks.includes('sculpt')&&a.strokes?.length&&strength){
   if(obj.sculpt.length+a.strokes.length>2000)throw Error(t('Слишком много штрихов для одной фигуры.','Too many sculpt strokes for this figure.'));
   for(const s of a.strokes)obj.sculpt.push({...structuredClone(s),gain:(s.gain??1)*strength});
   changed.push(t('Лепка','Sculpt')+' × '+a.strokes.length);
 }
 return changed;
}
function framing(view,region,id,side){
 const face=Object.hasOwn(facial,region);
 const name=['nose','tummy','chest','hip'].includes(region)?'side':'front';
 view.configure({id,views:[name]});
 view.focus(face?'head':['build','height'].includes(region)?null:region==='hand'?'arm':region);
 const camera=view.getCamera(0);
 camera.orthoHeight*=region==='height'?1.5:1.26;
 if(region==='hand'){
   const key=side==='right'?'handR':'handL';
   const anchor=view.pose(128,128).joints.find(j=>j.objectId===id&&j.id===key);
   if(anchor){
     const [x,z,ny]=anchor.world;
     camera.target=[x,-ny,z];camera.position=[x,-ny-4,z];camera.orthoHeight=.48;
   }
 }
 return camera
}
function persist(ctx,next){
 const prev=ctx.prefs.parts;
 ctx.prefs.parts=next;
 try{
   ctx.persist();
   // The writer can report quota failures only through the status bar.
   const actual=localStorage.getItem('prefs1');
   if(actual&&JSON.stringify(JSON.parse(actual).parts)===JSON.stringify(next))return;
 }catch{}
 ctx.prefs.parts=prev;
 throw Error(t('Не удалось записать библиотеку. Проверьте свободное место.','Could not save your library. Check the available space.'));
}
function offscreen(m){
 let done=false;
 const pending=createCanvas(div(''));
 m.onclose=()=>{done=true;pending.then(v=>v.dispose(),()=>{})};
 return {pending,closed:()=>done||!m.open};
}
export function savePart(ctx){
 const obj=ctx.object();if(!obj?.params)return;
 let region=Object.hasOwn(names(),ctx.ui.region)?ctx.ui.region:'build',side='both',entry=null,ticket=0;
 const name=el('input');name.maxLength=80;name.value=names()[region];
 const thumb=div(''),summary=hint(''),error=hint('');
 const regionBox=select(names(),region,v=>{region=v;name.value=names()[v];side=sideBox.value='both';update()});
 const sideBox=select(sides(),side,v=>{side=v;update()});
 const save=btn(t('Сохранить','Save'),()=>{
   if(!entry||!name.value.trim())return;
   try{
     persist(ctx,[...(ctx.prefs.parts??[]),{...entry,name:name.value.trim()}]);
     m.close();note(t('Заготовка сохранена','Part saved'))
   }catch(e){error.textContent=e.message}
 },'primary');
 const m=modal(t('Сохранить часть','Save part'),row(regionBox,sideBox),name,row(thumb,div('stack',summary,
   hint(t('Бирюзовым показана область и мягкий край. Поза, мимика, одежда и изображения останутся в проекте.','Cyan marks the selected area and its soft edge. Posing, expression, clothing and references stay in the project.')))),error,save);
 m.style.maxWidth='min(93vw,640px)';
 m.addEventListener('close',()=>m.style.removeProperty('max-width'),{once:true});
 const mini=offscreen(m);
 async function update(){
   const serial=++ticket;
   entry=null;save.disabled=true;error.textContent='';
   sideBox.disabled=!controls.some(c=>inRegion(c,region,'left'));
   try{
     const item=await snapshot(obj,region,side,ctx.project),view=await mini.pending;
     if(serial!==ticket||mini.closed())return;
     const base=makeObject(item.kind,'actor');
     applyPart(base,item,1);
     base.partPreview={region,side};
     await view.setScene({...defaultScene(),objects:[base]});
     if(serial!==ticket||mini.closed())return;
     item.thumbnail=view.capture(framing(view,item.region,'actor',item.side),148,174,'color',true);
     const image=img(item.thumbnail);image.width=148;image.height=174;thumb.replaceChildren(image);
     const n=Object.keys(item.values).filter(k=>!/^side[LR]_/.test(k)).length;
     summary.textContent=names()[region]+' · '+t('Параметров ','Parameters ')+n+t(' · Штрихов ',' · Strokes ')+item.strokes.length;
     if(!n&&!item.strokes.length){
       error.textContent=t('Здесь пока нет штрихов лепки. Измените эту область кистью.','There are no sculpt strokes in this region yet.');return
     }
     entry=item;save.disabled=false
   }catch(e){error.textContent=e.message}
 }
 name.onkeydown=e=>{if(e.key==='Enter')save.click()};
 update();name.select()
}

export function parts(ctx){
 const obj=ctx.object();if(!obj?.params)return;
 const list=ctx.prefs.parts??[];
 const rows=list.map((a,i)=>{
   const ok=compatible(a,obj),label=names()[a.region]||a.region;
   const pick=btn(a.name+' · '+label,()=>preview(ctx,a));
   pick.disabled=!ok;
   const extra=ok?null:hint(t('Нужен совместимый шаблон','Compatible template required')+' · '+a.kind);
   const remove=tool('close',t('Удалить','Remove'),()=>{
     try{persist(ctx,list.filter((_,k)=>k!==i));parts(ctx)}catch(e){note(e.message,true)}
   });
   const thumb=typeof a.thumbnail==='string'&&a.thumbnail.startsWith('data:image/png;base64,')?img(a.thumbnail):null;
   if(thumb){thumb.width=62;thumb.height=68}
   return row(thumb??'',div('stack',pick,extra),space(),remove);
 });
 modal(t('Заготовки','Library'),...rows,rows.length?null:hint(t('Сначала сохраните часть фигуры.','Save a body part first.')));
}

function preview(ctx,entry){
 const id=ctx.object().id,original=structuredClone(ctx.scene),revision=ctx.project.revision;
 const before=div('stack'),after=div('stack'),affected=hint(''),contact=hint(''),percent=el('b');
 const range=el('input');range.type='range';range.min=0;range.max=100;range.value=100;
 range.setAttribute('aria-label',t('Сила','Strength'));
 const save=btn(t('Принять','Apply'),()=>accept(false),'primary');
 const separate=btn(t('В отдельный вариант','New branch'),()=>accept(true));
 let overlay=false;
 const blend=btn(t('Наложить исходник','Overlay original'),()=>{
   overlay=!overlay;blend.classList.toggle('active',overlay);updateOverlay()
 });
 function updateOverlay(){
   after.querySelector('[data-overlay]')?.remove();
   if(!overlay||!before.querySelector('img')||!after.querySelector('img'))return;
   const mix=before.querySelector('img').cloneNode();
   mix.dataset.overlay='true';
   Object.assign(mix.style,{position:'absolute',bottom:0,left:0,width:'100%',opacity:.44,filter:'hue-rotate(155deg)'});
   after.style.position='relative';after.append(mix)
 }
 const m=modal(entry.name,row(names()[entry.region]+(sides()[entry.side]?' · '+sides()[entry.side]:''),space(),entry.template||t('Архив','Legacy')),
   div('compare',before,after),row(t('Сила','Strength'),range,percent),affected,contact,row(blend,save,separate));
 const mini=offscreen(m);
 let ticket=0,proposed=null,camera=null;
 async function draw(){
   const serial=++ticket,strength=+range.value/100;
   percent.textContent=range.value+'%';save.disabled=separate.disabled=true;
   proposed=null;
   try{
     const view=await mini.pending;if(mini.closed()||ticket!==serial)return;
     view.configure({id});
     const thumb=()=>view.capture(camera,258,286,'color',true);
     if(!before.children.length){
       await view.setScene(original);
       if(mini.closed()||ticket!==serial)return;
       camera=framing(view,entry.region,id,entry.side);
       before.replaceChildren(t('Сейчас','Current'),img(thumb()))
     }
     const next=structuredClone(original);
     const target=next.objects.find(o=>o.id===id);
     const changes=applyPart(target,entry,strength);
     if(changes.length){
       target.partOrigins??=[];
       target.partOrigins.push({id:entry.id,template:entry.template,version:entry.version,source:structuredClone(entry.source),
         region:entry.region,side:entry.side,scale:entry.scale?.slice(),strength,name:entry.name});
     }
     await view.setScene(next);
     if(mini.closed()||ticket!==serial)return;
     after.replaceChildren(t('После применения','Preview'),img(thumb()));
     updateOverlay();
     affected.textContent=changes.join(' · ')||t('Нечего менять. Проверьте закрепления.','No changes. Check locks.');
     affected.style.maxWidth='58ch';
     const warnings=view.warnings(id);
     contact.textContent=warnings.length?t('Проверьте закрепления ','Check constraints ')+warnings.join(', '):
       t('Сверьте переходы и опоры перед принятием.','Check transitions and contacts before applying.');
     if(changes.length){proposed=next;save.disabled=separate.disabled=false}
   }catch(e){contact.textContent=e.message}
 }
 async function accept(fork){
   if(!proposed||ctx.project.revision!==revision||ctx.pending)return;
   const next=proposed;
   const oldBranch=ctx.project.branch;
   m.close();
   if(fork){
     await ctx.change('fork',entry.name);
     if(ctx.project.branch===oldBranch)return
   }
   await ctx.change('edit',entry.name,next)
 }
 range.oninput=draw;draw()
}
