import {$,el,div,row,btn,tool,select,t,tr,english,hint,note,img,modal} from './ui.mjs';
import {controls,sideValue,setSideValue,sideKey,sites} from './canvas/schema.mjs';

export const groupsForShape=()=>tr({
 torso:['Корпус','Torso'],build:['Сложение','Build'],limbs:['Конечности','Limbs'],
 relief:['Рельеф','Definition'],soft:['Упругость','Firmness'],load:['Нагрузка','Effort'],contact:['Контакт','Contact'],all:['Все','All']
});
const groupMap={'Корпус':'torso','Сложение':'build','Масштаб':'build','Руки':'limbs','Ноги':'limbs','Рельеф':'relief','Упругость':'soft','Контакт':'contact','Нагрузка':'load'};
const category=c=>['lower','apron','bellyHeight'].includes(c.id)?'torso':groupMap[c.group];
const text=c=>english?c.en:c.label;
const name=c=>[text(c),english?c.groupEn:c.group,groupsForShape()[category(c)]].join(' ').toLowerCase().replaceAll('ё','е');
const forBody=controls.filter(c=>category(c));
const fields={
 tummy:['tummy','waist','bellyHeight','lower','apron','bellyFlex','transfer'],
 waist:['waist','waistDepth','back','frame','sideFlex'],head:['head','headWidth','neckLength','neck'],
 height:['height','torsoLength','leg','fullness','frame','armMass','legMass']
};
export function visibleControls(u){
 if(u.query)return forBody.filter(c=>u.query.toLowerCase().replaceAll('ё','е').trim().split(/\s+/).every(w=>name(c).includes(w)));
 if(u.section==='all')return forBody;
 if(u.section)return forBody.filter(c=>category(c)===u.section).sort((a,b)=>Number(b.id==='height')-Number(a.id==='height'));
 const ids=fields[u.region];
 return ids?ids.map(id=>controls.find(c=>c.id===id)).filter(Boolean):forBody.filter(c=>c.region===u.region&&!['contact','load'].includes(category(c)));
}
export function sideKeys(c){return c.paired?['L','R'].map(s=>sideKey(c.id,s)):[]}
export function read(c,obj,u){
 return c.paired&&u.side?sideValue(obj.params,c.id,u.side):obj.params[c.id]??0
}
export function write(c,obj,u,n){
 if(c.paired&&u.side)setSideValue(obj.params,c.id,u.side,n);
 else obj.params[c.id]=n
}
export function changed(c,obj,ctx){
 return [c.id,...sideKeys(c)].some(id=>(obj.params[id]??0)!==ctx.startValue(id))
}
export function restore(c,obj,ctx){
 for(const key of [c.id,...sideKeys(c)])obj.params[key]=ctx.startValue(key)
}
export function origin(c,u,ctx){
 return ctx.startValue(c.id)+(c.paired&&u.side?ctx.startValue(sideKey(c.id,u.side)):0)
}
// A side is always the actor's side. Preview a copy on an isolated scene and
// restore the live view before opening the dialog, even if capture fails.
async function previewCopy(ctx,obj,list){
 if(ctx.pending)return;
 const from=ctx.ui.side,to=from==='L'?'R':'L';
 const copy=structuredClone(ctx.scene),o=copy.objects.find(x=>x.id===obj.id);
 const fields=list.filter(c=>c.paired&&!obj.locks?.includes(c.id)&&sideValue(o.params,c.id,from)!==sideValue(o.params,c.id,to));
 if(!fields.length){note(t('Нет различий между доступными сторонами.','No differences between unlocked sides.'));return}
 for(const c of fields)setSideValue(o.params,c.id,to,sideValue(o.params,c.id,from));
 const label=from==='L'?t('Слева направо','Left to right'):t('Справа налево','Right to left');
 const revision=ctx.project.revision;
 const snap=()=>img(ctx.view.capture('front',350,500,'color'));
 const before=snap();let after;
 const m=modal(label,hint(t('Подготовка сравнения…','Preparing comparison…')));
 try{await ctx.view.setScene(copy);after=snap()}
 catch(e){m.close();throw e}
 finally{await ctx.view.setScene(ctx.scene)}
 if(!m.open||revision!==ctx.project.revision)return;
 modal(label,div('side-preview',div('stack',t('Сейчас','Before'),before),div('stack',t('После копирования','After copying'),after)),
   hint(fields.map(text).join(', ')),row(btn(t('Отмена','Cancel'),()=>m.close()),btn(t('Применить','Apply'),()=>{
     m.close();if(revision!==ctx.project.revision||ctx.pending)return;
     obj.params=o.params;ctx.edit(label)
   },'primary')))
}
export function sides(ctx,obj,list,add,redraw){
 const u=ctx.ui;
 if(!list.some(c=>c.paired))return;
 const choose=select(tr({'':['Обе стороны','Both sides'],L:['Левая сторона','Left side'],R:['Правая сторона','Right side']}),
  u.side||'',s=>{u.side=s;redraw()},t('Сторона персонажа','Character side'));
 choose.dataset.side='true';
 add(row(choose,u.side?btn(t('Копировать…','Copy…'),()=>ctx.action(()=>previewCopy(ctx,obj,list))):null));
 if(!u.side&&list.some(c=>c.paired&&sideValue(obj.params,c.id,'L')!==sideValue(obj.params,c.id,'R')))
   add(hint(t('Общая правка сохраняет разницу сторон.','Editing both sides preserves their difference.')))
}
export function shortcuts(ctx,redraw){
 const u=ctx.ui;
 const choose=(key,query='')=>{
   u.section=key;u.query=query;
   $('inspector').scrollTop=0;redraw()
 };
 const chips=div('shape-groups');
 for(const [key,label] of Object.entries(groupsForShape())){
   const b=btn(label,()=>choose(u.section===key?'':key),u.section===key?'active':'');
   b.dataset.section=key;chips.append(b)
 }
 const search=el('input');search.type='search';search.placeholder=t('Найти ползунок фигуры','Find a body slider');
 search.setAttribute('aria-label',search.placeholder);search.value=u.query||'';
 search.oninput=()=>{
   const at=search.selectionStart;choose('',search.value);
   const next=$('inspector').querySelector('[type=search]');next.focus({preventScroll:true});next.setSelectionRange(at,at)
 };
 const home=btn(t('Область','Region'),()=>choose(''),!u.section&&!u.query?'active':'');
 return div('shape-shortcuts',chips,row(home,search))
}
export function loadControl(obj,commit){
 return select(tr({auto:['Усилие по позе','Automatic effort'],off:['Усилие выключено','Effort off'],manual:['Усилие вручную','Manual effort']}),obj.load,x=>{obj.load=x;commit(t('Нагрузка','Effort'))})
}
export function contactControl(obj,commit){
 return select(english?{none:'No contact',abdomen:'Abdomen',thighL:'Left thigh',thighR:'Right thigh',seatL:'Left seat',seatR:'Right seat'}:sites,obj.contact,x=>{obj.contact=x;commit(t('Контакт','Contact'))},t('Контакт с опорой','Contact probe'))
}
export const muscleGroup=c=>category(c)==='load';
export const pressureGroup=c=>category(c)==='contact';
export const groupTitle=c=>groupsForShape()[category(c)];
