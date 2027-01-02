import {groups, baseState, poses as builtins, mimics, presets, motions, features, keys} from './engine.mjs';
import {sites} from './contact.mjs';
import {anatomy,paired} from './shape-controls.mjs';
export {sideKey,sideValue,setSideValue} from './shape-controls.mjs';
export {mimics,presets,sites};
export const poses={...builtins,sit:['Сидя','Сидя с согнутыми коленями'],reach:['К полке','Вытянуть правую руку'],step:['Шаг','Шаг правой ногой'],cross:['Скрестить руки','Скрестить предплечья'],stair:['На ступеньке','Поднять правую ногу на ступеньку']};
const core=[
 ['waist','Ширина талии','Waist width','Корпус'],['tummy','Живот вперёд','Belly depth','Корпус'],
 ['chest','Грудь вперёд','Chest depth','Корпус'],['rib','Ширина груди','Chest width','Корпус'],
 ['hip','Ширина таза','Hips','Корпус'],['seat','Ягодицы','Seat','Корпус'],['back','Прогиб спины','Lower back','Корпус'],
 ['shoulder','Ширина плеч','Shoulder width','Руки'],['arm','Объём рук','Arm size','Руки'],['reach','Длина рук','Arm length','Руки'],
 ['thigh','Бёдра над коленом','Thigh size','Ноги'],['shin','Икры','Calf size','Ноги'],
 ['leg','Длина ног','Leg length','Ноги'],['knee','Высота коленей','Knee height','Ноги'],['height','Рост','Height','Масштаб']
];
const names=['Chin width','Chin height','Cheekbones','Cheek fullness','Nose width','Nose tip','Nose depth',
 'Mouth width','Lip fullness','Brow curve','Resting smile','Left brow at rest','Right brow at rest','Left lip corner at rest','Right lip corner at rest',
 'Look sideways','Look up/down',...['Left','Right'].flatMap(s=>['brow','inner brow','outer brow','eye squint','nose wrinkle','lip corner'].map(k=>s+' '+k)),
 'Pucker','Press lips','Upper lip','Pressure','Ball radius','Horizontal offset','Vertical offset','Trunk volume','Arm mass','Leg mass',
 'Head size','Neck width','Shoulder slope','Soft arm volume','Soft leg volume','Overall definition',
 ...['','Working '].flatMap((t,i)=>[...(i?['Overall effort']:[]),...['Deltoids','Upper arms','Forearms','Back','Pectorals','Abdominal','Glutes','Thighs','Calves'].map(k=>t+k)]),
 'Lower abdomen','Belly distribution','Volume transfer','Overall firmness','Chest','Abdomen','Sides','Seat','Upper arms','Thighs'];
const categories={'Корпус':'Torso','Руки':'Arms','Ноги':'Legs','Масштаб':'Scale','Черты лица':'Face','Мимика':'Expression',
 'Контакт':'Contact','Сложение':'Build','Рельеф':'Definition','Нагрузка':'Effort','Упругость':'Firmness','Поза':'Pose'};
const extraRegions=new Map(anatomy.map(([id,,,,region])=>[id,region]));
const regions = {
 waist:'waist back frame lats sideFlex',tummy:'tummy pressure ballSize pressX pressZ abs lower apron transfer spring bellyFlex tone effort',
 chest:'chest rib pecs chestFlex',head:'head neck',shoulder:'slope shoulder cap',hip:'hip seat seatFlex glute',
 arm:'arm reach armMass fatArm bicep forearm armFlex',thigh:'thigh upperleg legMass fatThigh leg knee legFlex',shin:'shin calf',
 height:'height'
};
export const regionFor = id=> {
 if(extraRegions.has(id))return extraRegions.get(id);
 for(const [region,ids] of Object.entries(regions))if(ids.split(' ').includes(id.replace(/^work_/,'')))return region;
 return 'head';
};
const record=(id,label,en,group,hint)=>({id,label,en,group,groupEn:categories[group],region:regionFor(id),hint,paired:paired.has(id)});
export const controls = [...core.map(r=>record(...r)), ...groups.map(([id,label,hint,group],i)=>record(id,label,names[i],group,hint)),
 ...anatomy.map(([id,label,en,group])=>record(id,label,en,group))];
export const actorKinds = ['female','male'];
export const isBody = obj=>actorKinds.includes(obj.kind);
export const garment = {cut:'open',top:'#164657',bottom:'#173c52',trim:'#ce9757',hair:'#783921',jacket:false,jacketColor:'#306ea3',
 sleeve:.75,drape:.32,folds:.5,fit:.5,slide:0,pinned:false,patch:'left'};
export function makeObject(kind,id){
 const base={kind,id,visible:true,position:[0,0,0],rotation:[0,0,0],scale:[1,1,1],color:'#a9bacf',locks:[]};
 if(isBody(base))return {...base,...baseState(),color:kind==='male'?'#ad765a':'#d7a283',
    sculpt:[],joints:{},pins:{},compression:.5,collision:'stop',clothes:{...garment,...(kind==='male'?{hair:'#392822'}:{})}};
 if(kind==='cat')return {...base,color:'#d18e4e',position:[.47,0,0],joints:{},pose:'stand'};
 if(kind==='glb')return {...base,asset:''};
 const support={table:[[0,-.55,0],'#76573f'],wall:[[0,.96,0],'#8c8f93'],floor:[[0,0,0],'#706960'],chair:[[0,.06,0],'#665444'],shelf:[[-.19,-.48,1.17],'#b78551'],
   box:[[.49,0,.2],'#398cb0'],sphere:[[.4,0,.2],'#db7842']};
 if(!Object.hasOwn(support,kind))throw Error('Unknown object type');
 const [position,color]=support[kind];
 return {...base,position,color};
}
export function defaultScene(){
 return {objects:[makeObject('female','actor')],
   camera:{position:[0,-4,.86],target:[0,0,.86],projection:'orthographic',orthoHeight:2.05,fovY:40,near:.01,far:30},
   background:'#758499',
   lights:[{position:[-2.2,-2.6,3.8],target:[0,0,1],power:165,size:3,color:'#fff1df'},
           {position:[2.3,-1.7,1.7],target:[0,0,1],power:71,size:2,color:'#e2efff'},
           {position:[.8,1.9,3],target:[0,0,1.2],power:101,size:2,color:'#fff2df'}]};
}
export function regionAt(b,i){
 if(i>=b.n)return 'head';
 const r=b.f.r[i],x=Math.abs(b.a.base[3*i]);
 if(b.f.limb[i]>.47)return r<229?'shoulder':'arm';
 if(r<157)return 'head';
 if(r<217&&x>.09)return 'shoulder';
 if(r<326)return 'chest';
 if(r<381)return 'waist';
 if(r<463)return 'tummy';
 if(r<536)return 'hip';
 return r<721?'thigh':'shin';
}
export const isLocked = (o,k)=> o.locks?.includes(k)||o.locks?.includes('all');
export const validColor=(s,fallback='#9aa8be')=> typeof s==='string' && /^#[0-9a-f]{6}$/i.test(s)?s:fallback;
