import {t,check,btn,hint,row,select,kinds} from './ui.mjs';

export function pressureTools(ctx,o,add,commit){
 const change=(title,patch)=>{
   Object.assign(o,patch);
   return commit(title);
 };
 const clear={contact:'none',pressureOff:false,hideProbe:false};
 const options={'':t('Нет исключений','No exceptions')};
 const labels=kinds();
 for(const [index,other] of ctx.scene.objects.entries()){
   if(other.solid===false||!['box','sphere','floor','chair','wall','shelf','table'].includes(other.kind))continue;
   options[other.id]=other.name||((labels[other.kind]||other.kind)+' · '+(index+1));
 }
 if(Object.keys(options).length>1||o.ignoreSupport){
   const label=t('Не проверять контакт с','Ignore contact with');
   add(row(label,select(options,o.ignoreSupport||'',key=>change(label,{ignoreSupport:key||null}),label)));
   if(o.ignoreSupport)add(hint(t('Исключение для этой фигуры — ','Exception for this figure — ')+(options[o.ignoreSupport]||o.ignoreSupport)));
 }
 if(o.contact&&o.contact!=='none'){
   const visible=t('Показывать шар в кадре','Show sphere in shot');
   const pressure=t('Давление шара','Sphere pressure');
   const freeze=t('Закрепить вмятину и убрать шар','Keep imprint and remove sphere');
   const remove=t('Убрать шар','Remove sphere');
   add(check(visible,!o.hideProbe,v=>change(visible,{hideProbe:!v})),
     check(pressure,!o.pressureOff,v=>change(pressure,{pressureOff:!v})));
   if(o.hideProbe&&!o.pressureOff)
     add(hint(t('Шар скрыт, давление действует.','Sphere hidden. Pressure is still active.')));
   if(!o.pressureOff&&!o.dent&&ctx.view.imprint){
     const save=btn(freeze,()=>{
       const dent=ctx.view.imprint(o.id);
       if(dent&&ctx.object()===o)return change(freeze,{...clear,dent});
     });
     save.disabled=!ctx.view.imprint(o.id);
     add(save);
   }
   add(btn(remove,()=>change(remove,clear)));
 }
 if(o.dent){
   const release=t('Снять вмятину','Clear imprint');
   add(row(hint(t('Вмятина закреплена','Imprint frozen')),btn(release,()=>change(release,{dent:null}))));
 }
}
