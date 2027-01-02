import {poseLibrary,fingers,supportOptions} from './pose-library.mjs';
import {shotPanel} from './shot-panel.mjs';
import {$,el,div,row,heading,btn,tool,space,select,check,english,t,tr,hint,ask,modal,note,kinds,views} from './ui.mjs';
import {groupsForShape,shortcuts,visibleControls,loadControl,contactControl,pressureGroup,muscleGroup,groupTitle,read,write,restore,changed,origin,sideKeys,sides} from './shape-panel.mjs';
import {pressureTools} from './pressure.mjs';
import {sculptLayers} from './sculpt-layers.mjs';
import {measurements} from './measurements.mjs';
import {cloth} from './cloth.mjs';
import {poseControls} from './pose-controls.mjs';
import {rig} from './rig.mjs';
import {controls,poses,mimics,presets,sites} from './canvas/index.mjs';

export const regions=()=>tr({tummy:['Живот','Abdomen'],waist:['Талия','Waist'],hip:['Таз и ягодицы','Pelvis and seat'],chest:['Грудь','Chest'],shoulder:['Плечи','Shoulders'],arm:['Руки','Arms'],thigh:['Бёдра','Thighs'],shin:['Голени','Calves'],head:['Голова и шея','Head and neck'],height:['Рост','Height']});
const names=()=>tr({body:['Фигура','Body'],face:['Лицо','Face'],pose:['Поза','Pose'],clothes:['Одежда','Clothes'],camera:['Камера','Camera'],light:['Свет','Light'],scene:['Объект','Object'],fav:['Избранное','Favourites'],changes:['Только изменённые','Changes only']});
const presetNames={neutral:'Original',pear:'Wide hips',glass:'Defined waist',taper:'Wide shoulders',low:'Soft abdomen',dome:'Round abdomen',test:'Gravity test',round:'Full torso',dense:'Defined',compact:'Heavy',fine:'Lean',mixed:'Hybrid',sport:'Athletic',soft:'Soft tissue',calm:'Neutral',doubt:'Doubt',wink:'Wink',glad:'Smile',focus:'Focus',worry:'Concern',stand:'Standing',lean:'Leaning',raised:'Arms up',hands:'Handstand',sit:'Seated',reach:'Reaching',step:'Walking',cross:'Folded arms',stair:'Step up'};
const presetsFor=list=>Object.fromEntries(Object.entries(list).map(([id,[label]])=>[id,english?presetNames[id]||id:label]));
const human=o=>o.params!=null;
const labelOf=c=>{
 const label=english?c.en||c.id:c.label;
 return c.id.endsWith('Flex')?t('Упругость · ','Firmness · ')+label:label
};
const spans=new Map();
function sliderSpan(id,value,release=false){
 let max=spans.get(id)||2;
 while(max<Math.abs(value)&&max<10000)max*=2;
 if(release&&Math.abs(value)>=max-.000001)max*=2;
 max=Math.min(max,10000);spans.set(id,max);return max
}
const color=(name,target,key,commit)=>{
 const i=el('input');i.type='color';i.value=target[key];i.onchange=()=>{target[key]=i.value;commit(name)};
 return row(name,space(),i)
};

export function inspect(ctx){
 const {scene,ui:u,view,config,refresh,edit,prefs,configure}=ctx;
 const obj=ctx.object(), panel=$('inspector'), oldScroll=panel.scrollTop;
 const tab=u.tab, locks=obj.locks??[], manual=tab==='body'&&human(obj), filters=tab==='fav'||tab==='changes';
 const visible=manual?visibleControls(u):[];
 const selected=manual?(u.query?t('Поиск','Search'):groupsForShape()[u.section]||regions()[u.region]||names().body):names()[tab];
 const body=div('pad stack');
 const add=(...nodes)=>body.append(...nodes);
 const title=name=>add(el('h3','',name));
 const redraw=()=>{configure();refresh()};
 const commit=label=>edit(label);
 const value=(name,parent,k,min=-1,max=1,step=.01,c=null)=>{
   const id=c?.id, locked=id&&locks.includes(id), initial=c?read(c,obj,u):parent[k]??0;
   const update=n=>{if(c)write(c,obj,u,n);else parent[k]=n};
   const input=el('input'), range=el('input'), top=row(el('span','clip',name),space());
   const setBounds=(n=initial,release=false)=>{
     const span=c?sliderSpan(id,n,release):0;
     range.min=c?-span:Math.min(min,n);range.max=c?span:Math.max(max,n);
     if(c)range.title=t('У края шкала расширяется. Двойной щелчок возвращает обычный масштаб.','Drag to either end to extend. Double-click to reset the scale.')+' ±'+span
   };
   input.type='number';range.type='range';setBounds();
   for(const node of [input,range]){
     node.step=c&&node===input?'any':step;node.value=initial;node.disabled=!!locked;node.setAttribute('aria-label',name);
     if(id)node.dataset.param=id;
   }
   if(c){
     const isFav=prefs.favs.includes(k);
     const fav=tool('star',names().fav,()=>{prefs.favs=isFav?prefs.favs.filter(x=>x!==k):[...prefs.favs,k];redraw()});
     if(isFav)fav.classList.add('gold');
     const reset=tool('undo',t('Вернуть исходное','Reset parameter'),()=>{restore(c,obj,ctx);commit(name)});
     reset.disabled=!!locked;
     if(filters||u.mode==='exact')top.append(hint('← '+Number(origin(c,u,ctx).toFixed(4))));
     if(c.paired&&u.side)top.prepend(hint(u.side==='L'?t('Л','L'):t('П','R')));
     top.append(fav,reset);top.title=(english?name:c.hint||name);
     if(changed(c,obj,ctx))top.classList.add('modified');
   }
   const line=div('range',range);
   if(id){
     const padlock=tool(locked?'lock':'unlock',t('Закрепить или отпустить','Lock or unlock'),()=>{
       obj.locks=locked?locks.filter(x=>x!==id):[...locks,id];commit((locked?'− ':'+ ')+name)
     });
     if(locked)padlock.classList.add('gold');line.append(padlock)
   }
   line.append(input);
   range.oninput=()=>{input.value=range.value;update(+input.value);ctx.preview()};
   range.onchange=()=>{const n=+range.value;update(n);if(c)setBounds(n,true);commit(name)};
   if(c)range.ondblclick=()=>{spans.delete(id);setBounds(+input.value)};
   input.onchange=()=>{
     const n=input.valueAsNumber;if(!Number.isFinite(n)||Math.abs(n)>10000){input.value=initial;note(t('Введите число от −10 000 до 10 000.','Enter a number between −10,000 and 10,000.'),true);return}
     const next=c?n:Math.min(max,Math.max(min,n));update(next);setBounds(next);range.value=next;commit(name)
   };
   input.onkeydown=e=>{if(e.key==='Enter')input.blur()};
   add(div('param',top,line))
 };
 const ctrl=c=>{if(c&&obj.params)value(labelOf(c),obj.params,c.id,-2,2,.01,c)};
 const vec=(name,parent,k,min,max,step=.01)=>{title(name);for(const [i,l] of ['X','Y','Z'].entries())value(l,parent[k],i,min,max,step)};
 const group=(list,excluded=[])=>{
   const headings=new Set();
   for(const c of list){
     if(excluded.includes(c.id))continue;
     if(!headings.has(c.group)){title(english?c.groupEn:c.group);headings.add(c.group)}
     ctrl(c)
   }
 };
 const apply=(set,key,details=false)=>{
   const [label,params]=set[key];
   const reset=details?controls.filter(c=>c.group==='Мимика'):controls.filter(c=>!['Мимика','Поза','Черты лица','Контакт'].includes(c.group));
   for(const c of reset)if(!locks.includes(c.id)){
     restore(c,obj,ctx);obj.params[c.id]=params[c.id]??ctx.startValue(c.id)
   }
   commit(english?presetNames[key]:label)
 };
 const accordion=(name,element)=>{const box=el('details','',el('summary','',name),element);add(box)};
 const reset=tool('undo',t('Сбросить область','Reset region'),()=>{
   for(const c of visible)if(!locks.includes(c.id))restore(c,obj,ctx);
   commit(t('Сброс','Reset')+' · '+selected)
 });
 panel.replaceChildren(heading(selected,...(manual?[reset]:[])),body);
 if(manual){
   add(div('seg',...Object.entries(tr({basic:['Обычный','Basic'],exact:['Точный','Precise'],sculpt:['Лепка','Sculpt']})).map(([key,title])=>
     btn(title,()=>{u.mode=u.bodyMode=key;config.tool=key==='sculpt'?'sculpt':'select';panel.scrollTop=0;redraw()},u.mode===key?'active':''))));
   if(u.mode!=='sculpt')add(shortcuts(ctx,redraw));
   add(row(select({...((u.query||u.section)?{'':t('Выбрать область…','Choose region…')}:{}),...regions()},u.query||u.section?'':u.region,k=>{if(!k)return;u.region=k;u.query='';u.section='';u.tape=null;panel.scrollTop=0;redraw()},t('Область','Region')),
     tool('star',names().fav,()=>ctx.tab('fav')),tool('compare',names().changes,()=>ctx.tab('changes'))));
   if(u.mode==='sculpt'){
     add(check(t('Манекен без одежды','Unclothed mannequin'),prefs.sculptBare!==false,v=>{prefs.sculptBare=v;redraw()}));
     const brushes=tr({pull:['Тянуть','Pull'],inflate:['Добавить','Inflate'],press:['Вдавить','Press'],smooth:['Сгладить','Smooth'],mask:['Защитить','Mask'],erase:['Снять защиту','Unmask']});
     add(select(brushes,config.brush,k=>{config.brush=k;redraw()}));
     for(const [key,name,max] of [['radius',t('Радиус','Radius'),.5],['strength',t('Сила','Strength'),1],['falloff',t('Мягкость','Falloff'),1]]){
       const i=el('input');i.type='range';i.min=.01;i.max=max;i.step=.01;i.value=config[key];
       i.oninput=()=>{config[key]=+i.value;configure()};add(row(name,i))
     }
     add(check(t('Зеркально','Mirror'),config.mirror,x=>{config.mirror=x;configure()}),
       btn(t('Сбросить лепку','Clear strokes'),()=>{obj.sculpt=[];commit(t('Сброс лепки','Clear strokes'))}),
       hint(t('Колесо меняет радиус. F — размер, Shift+F — сила.','Wheel changes radius. F adjusts size, Shift+F strength.')))
     sculptLayers(ctx,obj,add,redraw);
   }else{
     sides(ctx,obj,visible,add,redraw);
     if(u.mode==='exact')measurements(ctx,obj,add,redraw);
     if(u.section==='build')add(select({'':t('Телосложение…','Body presets…'),...presetsFor(presets)},'',k=>{if(k)apply(presets,k)}));
     if(!visible.length)add(hint(t('Нет совпадений. Попробуйте другое слово.','Try a different search.')));
     let last='';
     for(const c of visible){
       const section=groupTitle(c);
       if(last!==section){
         if(u.section==='all'||u.query)title(section);
         if(muscleGroup(c))add(loadControl(obj,commit));
         if(pressureGroup(c)){add(contactControl(obj,commit));pressureTools(ctx,obj,add,commit)}
         last=section
       }
       if(pressureGroup(c)&&obj.contact==='none')continue;
       ctrl(c)
     }
     if(u.section==='contact'&&obj.contact==='none')add(hint(t('Выберите участок, чтобы включить опору.','Choose a contact area to enable the probe.')));
     add(check(t('Гравитация','Gravity'),obj.gravity,x=>{obj.gravity=x;commit(t('Гравитация','Gravity'))}));
     add(btn(t('Было / Стало','Before / After'),ctx.compare,'','compare'));
     if(u.section!=='build')add(select({'':t('Телосложение…','Body presets…'),...presetsFor(presets)},'',k=>{if(k)apply(presets,k)}));
     add(row(btn(t('Запомнить часть','Save part'),ctx.savePart),btn(t('Заготовки','Library'),ctx.parts)));
   }
 }else if(filters&&human(obj)){
   const list=controls.filter(c=>tab==='fav'?prefs.favs.includes(c.id):changed(c,obj,ctx));
   if(!list.length)add(hint(tab==='fav'?t('Нажмите звезду рядом с параметром.','Click a star next to a slider.'):t('Нет изменений','Unchanged')));
   sides(ctx,obj,list,add,redraw);group(list);add(btn(names().body,()=>ctx.tab('body')))
 }else if(tab==='face'&&human(obj)){
   add(select({'':t('Выражение…','Expression…'),...presetsFor(mimics)},'',k=>{if(k)apply(mimics,k,true)}));
   const face=controls.filter(c=>['Черты лица','Мимика'].includes(c.group));
   sides(ctx,obj,face,add,redraw);group(face);
 }else if(tab==='pose'&&(human(obj)||obj.kind==='cat')){
   add(select(obj.kind==='cat'?tr({stand:['Стоя','Standing'],sit:['Сидя','Sitting'],step:['Шаг','Step']}):presetsFor(poses),obj.pose,k=>{if(locks.includes('pose')){refresh();return}obj.pose=k;obj.joints={};obj.pins={};commit(names().pose)}));
   if(human(obj)){
     poseControls(ctx,obj,add,title,value,commit);
     poseLibrary(ctx,obj,add,commit);
     if(!locks.includes('pose')&&!locks.includes('all')){
     title(t('Кисти и стопы','Hands and feet'));
     for(const key of ['R','L']){
       const name=key==='R'?t('Правая кисть','Right hand'):t('Левая кисть','Left hand');
       add(row(name,select(tr({open:['Открыта','Open'],grip:['Хват','Grip'],point:['Указать','Point'],fist:['Кулак','Fist']}),obj.hands?.[key]||'open',v=>{obj.hands??={};obj.hands[key]=v;commit(name)})));
       fingers(ctx,obj,key,add,value);
     }
     add(btn(t('Отпустить суставы','Release joints'),()=>{obj.joints={};obj.pins={};commit(names().pose)}));
     title(t('Опора и закрепления','Surface constraints'));
     for(const [joint,label] of Object.entries(tr({handR:['Правая кисть','Right hand'],handL:['Левая кисть','Left hand'],footR:['Правая стопа','Right foot'],footL:['Левая стопа','Left foot']}))){
       const choices=tr({release:['Свободно','Free'],world:['Здесь','Here'],surface:['По поверхности','On surface']});
       add(row(label,select(choices,obj.pins?.[joint]?.kind||'release',kind=>{
         try{const bound=view.pin(joint,kind,obj.id);Object.assign(scene,bound.scene);commit(label+' · '+choices[kind])}
         catch{note(t('Не удалось закрепить. Подведите ближе к опоре.','Could not pin. Move closer to the support.'),true);refresh()}
       })))
       supportOptions(ctx,obj,joint,add,commit)
     }
     if(view.warnings(obj.id)?.length)add(hint(t('Проверьте досягаемость опоры и пересечения.','Check reach and collisions.')));
     }
     title(t('Напряжение мышц','Muscle effort'));
     add(select(tr({auto:['Автоматически','Automatic'],off:['Выключено','Off'],manual:['Вручную','Manual']}),obj.load,x=>{obj.load=x;commit(names().pose)}));
     title(t('Контакт с опорой','Contact probe'));
     add(contactControl(obj,commit));pressureTools(ctx,obj,add,commit);
     add(select(tr({stop:['Остановить у поверхности','Stop on contact'],soft:['Мягкий контакт','Soft contact'],exaggerate:['Преувеличить','Exaggerate'],off:['Без проверки','Ignore contact']}),obj.collision||'stop',x=>{obj.collision=x;commit(names().pose)}));
     if(['exaggerate','soft'].includes(obj.collision))value(t('Сжатие','Compression'),obj,'compression',0,1);
     add(check(t('Тяжесть мягких тканей','Soft tissue gravity'),obj.gravity,x=>{obj.gravity=x;commit(names().pose)}));
     if(obj.gravity)add(select(tr({down:['Вниз','Down'],up:['Вверх','Up'],left:['Влево','Left'],right:['Вправо','Right'],front:['Вперёд','Forward'],back:['Назад','Back']}),obj.gravityDirection||'down',k=>{obj.gravityDirection=k;commit(names().pose)},t('Направление тяжести','Gravity direction')));
     group(controls.filter(c=>c.group==='Поза'||c.group==='Нагрузка'||(c.group==='Контакт'&&obj.contact!=='none')))
   }else rig(ctx,body);
 }else if(tab==='clothes'&&human(obj)){
   const g=obj.clothes;
   add(select(tr({open:['Открытый комплект','Two-piece kit'],sport:['Спортивный костюм','Tracksuit']}),g.cut||'sport',key=>{g.cut=key;commit(names().clothes)},t('Базовая одежда','Base outfit')));
   for(const [k,name] of Object.entries(tr({hair:['Волосы','Hair'],top:['Топ','Top'],bottom:['Низ','Bottom'],trim:['Отделка','Trim']})))add(color(name,g,k,commit));
   add(check(t('Куртка','Jacket'),g.jacket,v=>{g.jacket=v;commit(names().clothes)}));
   if(g.jacket){
     add(color(t('Цвет куртки','Jacket colour'),g,'jacketColor',commit));
     for(const [k,l] of Object.entries(tr({sleeve:['Длина рукава','Sleeve'],drape:['Провисание','Drape'],fit:['Прилегание','Fit'],folds:['Складки','Folds'],slide:['Сдвиг','Slip']})))
       if(k!=='slide'||!g.pinned)value(l,g,k,k==='slide'?-1:0,1);
     add(check(t('Закрепить','Pin'),g.pinned,v=>{g.pinned=v;commit(names().clothes)}),
      row(t('Нашивка','Patch'),select(tr({left:['Слева','Left'],right:['Справа','Right'],none:['Нет','None']}),g.patch,v=>{g.patch=v;commit(names().clothes)})))
   }
   cloth(ctx,body);
   add(btn(t('Карточка и примерка','Card and outfit'),ctx.output))
 }else if(tab==='camera'){
   const cam=scene.camera;
   shotPanel(ctx,add,commit,value);
   add(btn(t('Снять отсюда','Use current view'),()=>{scene.camera={...cam,...view.getCamera()};commit(names().camera)}),
    btn(t('Вид из камеры','Look through camera'),()=>ctx.setViews(['camera'])),
    select(tr({orthographic:['Без перспективы','Orthographic'],perspective:['Перспектива','Perspective']}),cam.projection,k=>{cam.projection=k;commit(names().camera)}));
   if(cam.projection==='orthographic')value(t('Высота кадра','Frame height'),cam,'orthoHeight',.12,12);
   else value(t('Угол обзора','Field of view'),cam,'fovY',10,110,1);
   vec(t('Положение','Position'),cam,'position',-8,8);vec(t('Цель','Target'),cam,'target',-4,4);
 }else if(tab==='light'){
   add(color(t('Фон','Background'),scene,'background',commit));
   scene.lights.forEach((lamp,i)=>{
     title([t('Основной','Key'),t('Заполняющий','Fill'),t('Контровой','Rim')][i]||String(i+1));
     add(color(t('Оттенок','Colour'),lamp,'color',commit));value(t('Мощность','Power'),lamp,'power',0,1600,1);
     value(t('Размер','Size'),lamp,'size',.1,10);vec(t('Положение','Position'),lamp,'position',-8,8);vec(t('Направить на','Aim at'),lamp,'target',-6,6)
   })
 }else{
   if(tab==='scene'&&['glb','cat'].includes(obj.kind))rig(ctx,body);
   add(btn(t('Переименовать','Rename'),()=>ask(t('Имя объекта','Object name'),obj.name||kinds()[obj.kind],name=>{obj.name=name;commit(name)})));
   if(!human(obj))add(check(t('Препятствие','Solid obstacle'),obj.solid!==false,v=>{obj.solid=v;commit(names().scene)}),
     check(t('Сохранять опору при скрытии','Keep support when hidden'),!!obj.keepContact,v=>{obj.keepContact=v;commit(names().scene)}));
   add(color(t('Цвет','Colour'),obj,'color',commit));
   vec(t('Положение, м','Position, m'),obj,'position',-3,3);vec(t('Поворот, °','Rotation, °'),obj,'rotation',-180,180,1);
   vec(t('Масштаб','Scale'),obj,'scale',.05,8);
   for(const [k,l] of Object.entries(tr({position:['Закрепить положение','Lock position'],rotation:['Закрепить поворот','Lock rotation'],scale:['Закрепить размер','Lock scale']})))
     add(check(l,locks.includes(k),checked=>{obj.locks=checked?[...locks,k]:locks.filter(x=>x!==k);commit(l)}));
   if(scene.objects.length>1)add(btn(t('Удалить объект','Remove object'),()=>{scene.objects=scene.objects.filter(o=>o.id!==obj.id);u.id=scene.objects[0].id;commit(t('Удаление','Remove'))}))
 }
 panel.scrollTop=oldScroll
}
export {names,human};
