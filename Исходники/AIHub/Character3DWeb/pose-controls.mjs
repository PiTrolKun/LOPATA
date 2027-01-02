import {t,tr,select,btn,hint,check,div,note} from './ui.mjs';
import {rotateJoint,jointLimits} from './canvas/posture.mjs';
import {isLocked} from './canvas/schema.mjs';

const labels=()=>tr({
 lumbar:['Поясница','Lower back'],head:['Голова','Head'],
 shoulderR:['Правое плечо','Right shoulder'],elbowR:['Правый локоть','Right elbow'],handR:['Правая кисть','Right hand'],
 shoulderL:['Левое плечо','Left shoulder'],elbowL:['Левый локоть','Left elbow'],handL:['Левая кисть','Left hand'],
 hipR:['Правое бедро','Right hip'],kneeR:['Правое колено','Right knee'],footR:['Правая стопа','Right foot'],
 hipL:['Левое бедро','Left hip'],kneeL:['Левое колено','Left knee'],footL:['Левая стопа','Left foot']
});
export const jointLabel=key=>labels()[key]??'';
export function poseControls({view},obj,add,title,value,commit){
 const key=view.selectedJoint(),options=labels();
 const prompt=t('Выберите точку на фигуре или в списке','Pick a point on the figure or in the list');
 const locked=isLocked(obj,'pose'),natural=obj.naturalPose!==false;
 const guard=t('Естественные движения','Natural movement');
 const safe=check(guard,natural,on=>{obj.naturalPose=on;commit(guard)});
 safe.querySelector('input').disabled=!!locked;
 add(safe,hint(natural?t('Углы ограничены. При движении кисть и стопа стараются обойти препятствия.','Angles are limited. Dragged hands and feet try to go around obstacles.'):
   t('Ограничения суставов отключены.','Joint limits are off.')));
 if(!locked){
   title(t('Касание рукой','Hand contact'));
   for(const side of ['R','L']){
     const joint='hand'+side;
     const touch=(zone,label)=>{
       const b=btn(label,()=>{
         if(obj.pins?.[joint]){note(t('Сначала отпустите закреплённую кисть в разделе опор.','Release this hand in Surface constraints first.'),true);return}
         const result=view.bodyContact(obj.id,joint,zone+side);
         if(!result?.object||!result.ok){
           note(t('До этой точки не дотянуться. Попробуйте изменить наклон корпуса.','Out of reach. Try bending the torso.'),true);
           return;
         }
         Object.assign(obj,result.object);
         commit(options[joint]+' · '+label);
       });
       b.setAttribute('aria-label',options[joint]+' · '+label);
       return b;
     };
     add(div('stack',hint(options[joint]),div('wrap',touch('knee',t('На колено','On knee')),
       touch('thighBack',t('Сзади на бедро','Back of thigh')))));
   }
 }
 title(t('Поворот сустава','Joint rotation'));
 add(select({'':prompt,...options},key??'',id=>view.selectJoint(id),prompt));
 if(isLocked(obj,'pose')){
   add(hint(t('Поза закреплена.','Pose is locked.')));
   return;
 }
 if(!key){
   add(hint(t('Золотая точка на талии — поясница. Выберите её и потяните красное кольцо X в виде сбоку, чтобы наклониться. Кисти и стопы можно тянуть за саму точку.',
     'The gold point at the waist is the lower back. Drag its red X ring in side view to bend forward. Drag hand and foot points directly to move them.')));
   return;
 }
 add(hint(t('Тяните за цветное кольцо. Shift — шаг 5°. Esc отменяет поворот.',
   'Drag a coloured ring. Hold Shift for 5° steps. Esc cancels the turn.')));
 const name='rotate_'+key,angles={};
 const axes=key==='lumbar'?[t('X · Наклон вперёд','X · Bend forward'),t('Y · Наклон вбок','Y · Bend sideways'),t('Z · Разворот','Z · Twist')]:['X','Y','Z'];
 for(const [axis,label] of axes.entries()){
   Object.defineProperty(angles,axis,{get:()=>obj.joints?.[name]?.[axis]??0,set:x=>rotateJoint(obj,key,axis,x)});
   const [lo,hi]=(natural&&jointLimits(obj,key,axis))||[-180,180];
   value(label+' (°)',angles,axis,lo,hi,.1);
 }
 add(btn(t('Сбросить поворот точки','Reset point rotation'),()=>{
   if(obj.joints?.[name]){delete obj.joints[name];commit(options[key])}
 }));
}
