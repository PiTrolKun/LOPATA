import {$,el,div,btn,tool,t,tr,ask,hint,row,select,check,note,modal} from './ui.mjs';
import {isLocked} from './canvas/schema.mjs';

const swap=s=>s==='L'?'R':'L';
export function mirrored(snapshot){
 const {joints={},hands={},digits={}}=snapshot;
 const result={pose:snapshot.pose,hands:{},digits:{},joints:{}};
 for(const side of ['L','R']){
   if(hands[side])result.hands[swap(side)]=hands[side];
   if(digits[side])result.digits[swap(side)]=structuredClone(digits[side])
 }
 for(const [key,value] of Object.entries(joints)){
   const id=key.replace(/[LR]$/,swap);
   if(!Array.isArray(value)||value.length!==3){result.joints[id]=value;continue}
   const [x,y,z]=value;
   result.joints[id]=/^(rotate_|bend_|basis_)/.test(key)?[x,-y,-z]:[-x,y,z]
 }
 return result
}
export function poseLibrary(ctx,obj,add,commit){
 const {scene}=ctx;
 const snapshot=()=>structuredClone({pose:obj.pose,joints:obj.joints||{},hands:obj.hands||{},digits:obj.digits||{}});
 const saved=scene.poses||[];
 const apply=(data,label)=>{
   if(isLocked(obj,'pose')){note(t('Поза закреплена.','Pose is locked.'),true);return}
   if(Object.keys(obj.pins||{}).length&&!window.confirm(t('Снять опоры и применить позу?','Release pins and apply pose?')))return;
   Object.assign(obj,structuredClone(data));obj.pins={};commit(label)
 };
 const mirror=t('Отразить позу','Mirror pose');
 add(row(btn(t('Запомнить позу','Save pose'),()=>ask(t('Название позы','Pose name'),t('Поза ','Pose ')+(saved.length+1),name=>{
   scene.poses=[...saved,{id:crypto.randomUUID(),name,data:snapshot()}];commit(name)
 })),btn(mirror,()=>apply(mirrored(snapshot()),mirror))));
 for(const item of saved)add(row(btn(item.name,()=>apply(item.data,item.name),'','pose'),tool('close',t('Удалить позу','Delete pose'),()=>{
   scene.poses=saved.filter(p=>p.id!==item.id);commit(item.name)
 })));
 const lock=t('Закрепить позу','Lock pose');
 add(check(lock,isLocked(obj,'pose'),v=>{obj.locks=v?[...obj.locks,'pose']:obj.locks.filter(k=>k!=='pose');commit(lock)}))
}
export function fingers(ctx,obj,side,add,value){
 const names=tr({0:['Указательный','Index'],1:['Средний','Middle'],2:['Безымянный','Ring'],3:['Мизинец','Little'],4:['Большой','Thumb']});
 const expand='digits'+side;
 add(btn((ctx.ui[expand]?'− ':'+ ')+t('Сгиб пальцев','Finger curl'),()=>{ctx.ui[expand]=!ctx.ui[expand];ctx.refresh()}));
 if(!ctx.ui[expand])return;
 if(['raised','hands'].includes(obj.pose)){
   add(hint(t('В этой заготовке кисти заданы вместе с опорой.','This preset includes a fixed hand position.')));return
 }
 const angles={};
 for(const [i,name] of Object.entries(names)){
   Object.defineProperty(angles,i,{get:()=>obj.digits?.[side]?.[i]??0,set:x=>{obj.digits??={};(obj.digits[side]??={})[i]=x}});
   value(name+' (°)',angles,i,-60,90,1)
 }
}
export function supportOptions(ctx,obj,joint,add,commit){
 const pin=obj.pins?.[joint];
 if(!pin)return;
 if(pin.kind==='surface'){
   const label=t('Поверхность','Surface');
   const targets=Object.fromEntries(ctx.scene.objects.filter(o=>o.visible!==false).map((o,i)=>[o.id,o.name||(o.id===obj.id?t('Своё тело','Own body'):t('Объект ','Object ')+(i+1))]));
   add(row(label,select(targets,pin.target,id=>{
     try{const result=ctx.view.pin(joint,'surface',obj.id,id);Object.assign(ctx.scene,result.scene);commit(label)}
     catch{ctx.refresh();note(t('Нет подходящей опоры.','No suitable surface.'),true)}
   },label)))
 }
 if(ctx.view.warnings(obj.id)?.includes(joint))add(hint(t('Опора пропала или слишком далеко. Подвиньте её или отпустите точку.','Support lost or out of reach. Move it closer or release the point.')))
}
