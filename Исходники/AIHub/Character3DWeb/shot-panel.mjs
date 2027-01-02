import {Vector3} from 'three';
import {$,el,div,row,btn,tool,ask,select,t,hint,img,check,note,space} from './ui.mjs';

export const sizes={'768x1024':'768 × 1024','1024x1024':'1024 × 1024','1920x1080':'1920 × 1080','1080x1920':'1080 × 1920','3840x2160':'3840 × 2160'};
export function shotPanel(ctx,add,change,value){
 const {scene,view}=ctx,cam=scene.camera;
 const format=Object.hasOwn(sizes,cam.format)?cam.format:'768x1024';
 const [w,h]=format.split('x').map(Number);
 const title=t('Камера','Camera');
 const preview=img(view.capture(cam,Math.round(320*w/h),320));
 preview.alt=t('Предпросмотр кадра','Frame preview');
 const box=div('camera-preview',preview,div('safety'));
 const cuts=view.cropped(w/h);
 const alarms=cuts.map(id=>scene.objects.find(o=>o.id===id)?.name||String(scene.objects.findIndex(o=>o.id===id)+1));
 add(box,select(sizes,format,f=>{cam.format=f;change(title)},t('Формат кадра','Output size')),
  hint(alarms.length?t('За рамкой есть части объектов ','Objects partly outside frame ')+alarms.join(', '):t('Пунктир показывает отступ 5%.','The dotted line shows a 5% margin.')));
 const cameras=scene.cameras||[];
 add(row(btn(t('Запомнить камеру','Save camera'),()=>{
   ask(title,title+' '+(cameras.length+1),name=>{scene.cameras=[...cameras,{id:crypto.randomUUID(),name,camera:structuredClone(cam)}];change(title)})
 }),btn(t('Весь кадр','Frame all'),()=>{
   scene.camera={...view.framed(w/h),format};change(title)
 })));
 for(const shot of cameras){
   add(row(btn(el('span','clip',shot.name),()=>{scene.camera=structuredClone(shot.camera);change(title+' · '+shot.name)},'','camera'),
     space(),tool('close',t('Удалить камеру','Remove camera'),()=>{scene.cameras=cameras.filter(c=>c!==shot);change(title)})))
 }
 const roll={
   get angle(){return cam.roll||0},
   set angle(degrees){
     const axis=new Vector3(...cam.target).sub(new Vector3(...cam.position)).normalize();
     const up=new Vector3(...(cam.up||[0,0,1]));
     cam.up=up.applyAxisAngle(axis,(degrees-(cam.roll||0))*Math.PI/180).normalize().toArray();
     cam.roll=degrees
   }
 };
 value(t('Крен, °','Roll, °'),roll,'angle',-180,180,.1);
 value(t('Ближняя граница, м','Near clip, m'),cam,'near',.001,Math.min(10,cam.far-.001),.001);
 value(t('Дальняя граница, м','Far clip, m'),cam,'far',cam.near+.001,1000,.01)
}
