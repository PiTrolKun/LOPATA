import {t,tr,select,btn,el,row,hint,check,ask,note,space,div} from './ui.mjs';
import {paws,pawPose} from './canvas/quadruped.mjs';
import {verifyMesh,seamButton} from './rig-checks.mjs';

const choices=new WeakMap();
function number(label,initial,change,step=.01){
 const i=el('input');i.type='number';i.value=Number(initial.toFixed(5));i.step=step;
 i.setAttribute('aria-label',label);
 i.onchange=()=>{if(Number.isFinite(i.valueAsNumber))change(i.valueAsNumber);else i.value=initial};
 return i;
}
function cat(ctx,body,o){
 const names=tr({spine:['Корпус','Trunk'],neck:['Шея','Neck'],head:['Голова','Head'],earL:['Левое ухо','Left ear'],earR:['Правое ухо','Right ear'],
 frontL:['Левая передняя лапа','Left foreleg'],frontR:['Правая передняя лапа','Right foreleg'],hindL:['Левая задняя лапа','Left hind leg'],hindR:['Правая задняя лапа','Right hind leg'],
 kneefrontL:['Левое запястье','Left wrist'],kneefrontR:['Правое запястье','Right wrist'],kneehindL:['Левое колено','Left knee'],kneehindR:['Правое колено','Right knee'],tail:['Хвост','Tail']});
 Object.assign(names,tr({turn:['Разворот корпуса','Turn trunk'],roll:['Наклон вбок','Roll trunk'],sway:['Хвост в сторону','Tail sweep']}));
 for(let i=0;i<9;i++)names['tail'+i]=names.tail+' '+(i+1);
 body.append(el('h3','',t('Опора лап','Paw contacts')),
   hint(t('Закрепите лапу перед поворотом или сменой позы. Если она не дотянется, уменьшите наклон или сдвиньте корпус.',
     'Plant a paw before turning or posing. If it cannot reach, reduce the angle or move the trunk.')));
 for(const name of paws){
   const state=pawPose(o,name);
   body.append(check(names[name],state.pinned,v=>{
     o.pawAnchors??={};
     if(v)o.pawAnchors[name]=state.contact;else delete o.pawAnchors[name];
     ctx.edit(names[name]);
   }));
   if(state.miss>.0005)body.append(hint(t('До опоры, мм · ','Out of reach, mm · ')+(state.miss*1000).toFixed(1)))
 }
 const lift=t('Подъём корпуса, см','Raise trunk, cm');
 body.append(row(lift,space(),number(lift,100*(o.trunkLift??0),v=>{o.trunkLift=Math.max(-.12,Math.min(.18,v/100));ctx.edit(lift)},1)));
 body.append(el('h3','',t('Суставы','Joints')));
 for(const [k,l] of Object.entries(names)){
   const field=number(l,o.joints?.[k]?.[0]??0,x=>{
     o.joints??={};o.joints[k]=[x,0,0];ctx.edit(l)
   },5);
   field.disabled=!!o.pawAnchors?.[k.replace(/^knee/,'')];
   body.append(row(l,space(),field));
 }
 body.append(btn(t('Сбросить углы','Reset angles'),()=>{o.joints={};o.trunkLift=0;ctx.edit(names.spine)}))
}
export function rig(ctx,body){
 const obj=ctx.object();
 if(obj.kind==='cat'){cat(ctx,body,obj);return}
 if(obj.kind!=='glb'||!ctx.view.rigInfo)return;
 const info=ctx.view.rigInfo(obj.id);if(!info)return;
 rigEditor(ctx,body,obj,info)
}

function rigEditor(ctx,body,obj,info){
 const commit=()=>ctx.edit(t('Скелет и привязка','Rig and binding'));
 const draw=(...nodes)=>body.append(...nodes);
 const bones=obj.rig?.bones??[],{min,max}=info.bounds;
 const size=Math.max(...max.map((x,i)=>x-min[i])),origin=min.map((x,i)=>(x+max[i])/2);
 const state=choices.get(ctx)??{};choices.set(ctx,state);
 if(state.id!==obj.id)Object.assign(state,{id:obj.id,bone:null,part:0,radius:size*.1,strength:.5,weights:false});
 draw(el('h3','',t('Скелет и привязка','Rig and binding')),
   btn(t('Проверить сетку','Inspect mesh'),()=>verifyMesh(ctx,obj.id)));
 if(!bones.length){
   draw(hint(t('Импортирована статичная поверхность. Добавьте центр тела, затем присоедините конечности и проверьте сгибы.','Imported static surface. Add a body centre, attach limbs and verify the bends.')),
     btn(t('Добавить центр тела','Add body centre'),()=>{
       obj.rig={asset:obj.asset,bones:[{id:'root',name:t('Корпус','Trunk'),parent:null,side:'center',point:origin,rotation:[0,0,0]}],parts:{},strokes:[]};
       state.bone='root';commit()
     }));
   return;
 }
 const current=bones.find(b=>b.id===state.bone)??bones[0],root=bones[0];
 draw(hint(t('Автовеса — начальное приближение. Проверьте сгиб каждой ветви до использования.','Automatic weights are a starting point. Check each branch before use.')));
 state.bone=current.id;
 const show=()=>ctx.view.rigTool(obj.id,current.id,{show:state.weights});
 show();
 const labels=Object.fromEntries(bones.map((b,i)=>[b.id,(i+1)+' · '+b.name]));
 const refresh=()=>ctx.refresh();
 const pick=(mode,done)=>{
   note(t('Укажите участок на поверхности. Esc отменяет выбор.','Pick the surface. Press Esc to cancel.'));
   ctx.view.rigTool(obj.id,current.id,{mode,show:state.weights,radius:state.radius,strength:state.strength,
     locks:bones.filter(b=>b.locked).map(b=>b.id)},samples=>{if(body.isConnected)done(samples)})
 };
 draw(select(labels,current.id,key=>{state.bone=key;refresh()},t('Сустав','Joint')),
   row(btn(t('Ветвь','Branch'),()=>ask(t('Имя сустава','Joint name'),t('Сустав ','Joint ')+(bones.length+1),name=>{
     if(bones.length>=48)return note(t('Не более 48 суставов.','At most 48 joints.'),true);
     const id='j'+crypto.randomUUID();
     bones.push({id,name,parent:current.id,side:current.side,point:current.point.map((x,i)=>i===2?x+size*.1:x),rotation:[0,0,0]});
     state.bone=id;commit()
   }),'','plus'),btn(t('Назвать','Rename'),()=>ask(t('Имя сустава','Joint name'),current.name,name=>{current.name=name;commit()}))));
 if(current!==root){
   const disabled=new Set([current.id]);
   for(let i=0;i<bones.length;i++)for(const b of bones)if(disabled.has(b.parent))disabled.add(b.id);
   const parents=Object.fromEntries(Object.entries(labels).filter(([id])=>!disabled.has(id)));
   draw(row(t('Откуда','Parent'),select(parents,current.parent,key=>{current.parent=key;commit()})))
 }
 if(current!==root)draw(row(t('Сторона','Side'),select(tr({center:['Одиночная','Single'],left:['Левая','Left'],right:['Правая','Right']}),current.side,v=>{
   const partner=bones.find(b=>b.id===current.partner);
   if(partner)delete partner.partner;
   delete current.partner;
   current.side=v;commit()
 })));
 if(current!==root&&current.side!=='center'&&!current.partner){
   draw(btn(t('Парный сустав','Mirror joint'),()=>{
     if(bones.length>=48)return note(t('Не более 48 суставов.','At most 48 joints.'),true);
     const id='j'+crypto.randomUUID();
     const mirrored=structuredClone(current);
     mirrored.point[0]=2*root.point[0]-current.point[0];
     mirrored.rotation[1]*=-1;mirrored.rotation[2]*=-1;
     mirrored.parent=bones.find(b=>b.id===current.parent)?.partner??current.parent;
     mirrored.side=current.side==='left'?'right':'left';mirrored.partner=current.id;
     current.partner=id;
     bones.push({...mirrored,id,name:current.name+' ↔'});state.bone=id;commit()
   }))
 }
 function xyz(label,key,step){
   draw(hint(label));
   const strip=el('div');Object.assign(strip.style,{display:'grid',gridTemplateColumns:'repeat(3,minmax(0,1fr))',gap:'5px'});
   for(let i=0;i<3;i++){
     const field=number(label+' '+('XYZ'[i]),current[key][i],x=>{
       if(Math.abs(x)>=10000){note(t('Вне числового диапазона.','Outside numeric range.'),true);return}
       current[key][i]=x;commit()
     },step);
     Object.assign(field.style,{width:'100%',minWidth:'0'});
     strip.append(el('label','','XYZ'[i],field))
   }
   draw(strip);
 }
 xyz(t('Центр в исходной позе, м','Rest centre, m'),'point',.01);
 draw(btn(t('Указать на поверхности','Pick on surface'),()=>pick('point',([s])=>{current.point=s.center;commit()})));
 xyz(t('Местный поворот, °','Local rotation, °'),'rotation',5);
 const direction=['X','Y','Z','−X','−Y','−Z'];
 draw(row(t('Ось пробы','Test axis'),select(Object.fromEntries(direction.map((v,i)=>[i,v])),current.axis??0,
   v=>{current.axis=Number(v);commit()},t('Направление сгиба','Bend direction'))));
 draw(row(btn(t('Проба 15°','Bend 15°'),()=>{
   const axis=current.axis??0;
   current.rotation[axis%3]+=(axis<3?15:-15);commit()
 }),
   btn(t('Сброс позы','Reset pose'),()=>{bones.forEach(b=>b.rotation=[0,0,0]);commit()})));
 const parts=info.parts,part=parts.find(p=>p.id===state.part)??parts[0];state.part=part.id;
 const partNames=Object.fromEntries(parts.map(p=>[p.id,(p.id+1)+' · '+p.name+' ('+p.count+')']));
 draw(el('h3','',t('Привязка частей','Parts and weights')),
   select(partNames,part.id,id=>{state.part=Number(id);refresh()}),
   btn(t('Выбрать часть мышью','Pick part'),()=>pick('part',([s])=>{state.part=s.part;refresh()})),
   hint(t('Жёсткая привязка отключает кисть для этой части.','Rigid binding disables the brush on this part.')),
   select({'':t('Автовеса + кисть','Auto weights + brush'),...labels},obj.rig.parts[part.id]||'',value=>{
     if(value)obj.rig.parts[part.id]=value;else delete obj.rig.parts[part.id];commit()
   }),
   check(t('Веса цветом','Show weights'),state.weights,v=>{state.weights=v;show()}),
   check(t('Защитить вес сустава','Lock joint weight'),current.locked??false,v=>{current.locked=v;commit()}));
 if(!current.locked){
   draw(row(t('Радиус, м','Radius, m'),space(),number('R',state.radius,v=>state.radius=Math.max(.0001,v))),
     row(t('Сила','Strength'),space(),number('S',state.strength,v=>state.strength=Math.min(1,Math.max(0,v)),.1)));
   const commands=tr({add:['Добавить','Add'],remove:['Снять','Remove'],smooth:['Сгладить','Smooth']});
   const paint=(mode,samples)=>{
     const valid=samples.filter(s=>!obj.rig.parts[s.part]);
     if(!valid.length)return note(t('Часть жёстко привязана.','Part is rigidly bound.'),true);
     if(obj.rig.strokes.length+valid.length>512)return note(t('Достигнут предел 512 отметок кисти.','Brush limit of 512 stamps.'),true);
     if(bones.length<2)return note(t('Для перераспределения веса нужен второй сустав.','A second joint is needed to redistribute weights.'),true);
     state.weights=true;obj.rig.strokes.push(...valid);commit()
   };
   draw(row(...Object.entries(commands).map(([k,l])=>btn(l,()=>pick(k,s=>paint(k,s))))))
 }
 const diag=info.diagnostics;
 const seam=seamButton(ctx,obj,part,parts);
 if(seam)draw(seam);
 if(part.seam)draw(hint(t('Общий край · вершин ','Shared boundary · vertices ')+part.seam));
 if(diag.foreign)draw(hint(t('Проверьте вес на противоположной стороне · вершин ','Check opposite-side weights · vertices ')+diag.foreign+
   t(' · на выбранной части ',' · on selected part ')+part.foreign));
 draw(hint(t('Вес синего участка близок к нулю, красного — к единице. Новый сгиб проверьте с двух сторон.','Weight runs from blue to red. Check each bend on both sides.')),
   hint(t('Без весов · ','Unweighted · ')+diag.unbound+t('   Открытых рёбер · ','   Open edges · ')+diag.open),
   hint(t('Вырожденных граней · ','Degenerate faces · ')+diag.degenerate+t('   Особых рёбер · ','   Non-manifold edges · ')+diag.nonmanifold));
 if(current!==root&&!bones.some(b=>b.parent===current.id))draw(btn(t('Удалить конечный сустав','Remove leaf joint'),()=>{
   obj.rig.bones=bones.filter(b=>b.id!==current.id);
   for(const b of obj.rig.bones)if(b.partner===current.id)delete b.partner;
   for(const [k,v] of Object.entries(obj.rig.parts))if(v===current.id)delete obj.rig.parts[k];
   obj.rig.strokes=obj.rig.strokes.filter(s=>s.bone!==current.id);
   state.bone=current.parent;commit()
 }))
}
