// Single static shape evaluator for both the offline editor and the independent checks.
// Distances in metres, Blender convention. Z always points up in the world.
import {probe} from './contact.mjs';
import {anatomy,shapeProfiles} from './shape-controls.mjs';
import {faceShape,segmentLengths,torsoShape,joinSides} from './proportion-fields.mjs';
export const unit=.0017;
export const poses={
  stand:['Стоя','Опора на стопы. Плечи опущены.'],
  lean:['Наклон','Ноги на полу, корпус наклонён вперёд.'],
  raised:['Руки вверх','Без опоры на кисти. Носки вытянуты, как в прыжке.'],
  hands:['На руках','Опора на две ладони. Прямые руки, носки вытянуты.']
};
export const keys=['cap','bicep','forearm','lats','pecs','abs','glute','upperleg','calf'];
export const weights={
  stand:[.03,.02,.02,.04,.02,.06,.10,.14,.12],
  lean:[.06,.04,.03,.35,.04,.20,.49,.42,.29],
  raised:[.43,.25,.08,.20,.13,.22,.11,.14,.34],
  hands:[.96,.94,.87,.61,.41,.81,.41,.38,.35]
};
export const softness=['chestFlex','bellyFlex','sideFlex','seatFlex','armFlex','legFlex'];
export const labels=['Грудь','Живот','Бока','Ягодицы','Верх рук','Бёдра'];
// Shape and expression share the mesh but have separate lifetimes. L/R belongs
// to the character. Work in the skull frame before applying the pose and height.
export const features=[
 ['chinWidth','Ширина подбородка'],['chinLift','Высота подбородка'],
 ['cheekBone','Скулы'],['cheekFull','Полнота щёк'],
 ['noseWidth','Ширина носа'],['noseTip','Кончик носа'],['noseLong','Выступ носа'],
 ['mouthWide','Ширина рта'],['lipSize','Полнота губ'],
 ['browAngle','Изгиб бровей'],['restLip','Уголки губ в покое'],
 ['browRestL','Левая бровь в покое'],['browRestR','Правая бровь в покое'],
 ['cornerRestL','Левый уголок в покое'],['cornerRestR','Правый уголок в покое']
];
export const motions=[
 ['gazeX','Взгляд по горизонтали'],['gazeY','Взгляд по вертикали'],
 ...['L','R'].flatMap((side,i)=>[
  ['browWork',i?'Правая бровь':'Левая бровь'],['inner',i?'Справа у переносицы':'Слева у переносицы'],
  ['outer',i?'Правый хвостик брови':'Левый хвостик брови'],
  ['eyeWork',i?'Прищур справа':'Прищур слева'],
  ['noseWork',i?'Сморщить нос справа':'Сморщить нос слева'],
  ['smile',i?'Правый уголок рта':'Левый уголок рта']
 ].map(([k,s])=>[k+side,s])),
 ['purse','Собрать губы'],['press','Сжать губы'],['curl','Приподнять губу']
];
export const mimics={
 calm:['Покой',{}],
 doubt:['Недоверие',{browWorkL:1.04,outerL:.74,innerR:-.33,browWorkR:-.37,eyeWorkR:.49,smileL:.70,smileR:-.52,gazeX:-.51}],
 wink:['Подмигнуть',{eyeWorkR:1,browWorkR:-.23,browWorkL:.56,smileR:.84,smileL:.36,noseWorkR:.34,outerL:.28}],
 glad:['Улыбка',{smileL:.84,smileR:.84,eyeWorkL:.24,eyeWorkR:.24,browWorkL:.25,browWorkR:.25}],
 focus:['Внимание',{browWorkL:-.58,browWorkR:-.58,innerL:-.21,innerR:-.21,eyeWorkL:.31,eyeWorkR:.31,press:.28,gazeY:.31}],
 worry:['Тревога',{innerL:1.02,innerR:.89,outerL:-.47,outerR:-.25,eyeWorkL:-.26,eyeWorkR:-.5,smileL:-.63,smileR:-.66}]
};
export function resetItems(p,items){
 for(const [key] of items)p[key]=0;
}
function expression(b,p,v,over){
 if(!features.some(([k])=>p[k])&&!motions.some(([k])=>p[k]))return;
 const {N,n,m,delta:d}=b;
 const list=[];
 const add=(name,gain,side=0)=>{if(gain)list.push([m['face_'+name],gain,side])};
 const mu=(x)=>ease(x,1.56);
 for(const [k] of features.slice(0,11))add(k,.79*mu(p[k]));
 for(const side of ['L','R']){
  const dir=side==='L'?1:-1;
  const brow=.76*mu(p['browRest'+side])+mu(p['browWork'+side]);
  add((brow>0?'browHigh':'browLow')+side,Math.abs(brow));
  add('browOuter'+side,mu(p['outer'+side]));
  add('browInner'+side,mu(p['inner'+side]));
  const eye=p['eyeWork'+side];
  if(eye>0){
    const t=sm(0,1,eye);
    add('blink'+side,t*(.87+.13*sm(1,1.6,eye)));
    add('slit'+side,.49*Math.sin(t*Math.PI)+.20*ease(Math.max(0,eye-1),.6));
  }else add('wide'+side,mu(-eye));
  add('sneer'+side,.71*mu(p['noseWork'+side]));
  const lip=.47*mu(p['cornerRest'+side])+.82*mu(p['smile'+side]);
  if(lip>0)add('lift',lip,dir);
  else if(lip<0)list.push([null,-lip,dir]);
 }
 for(const k of ['purse','press','curl'])add(k,mu(p[k])*.61);
 d.fill(0);
 for(const [delta,w,dir] of list){
   for(const i of b.faceIds){
     if(dir&&i>=n)continue;
     let u=w*(dir===1?m.cornerL[i]:dir===-1?1-m.cornerL[i]:1);
     if(!delta){
       // Slide both sides of the lip seam together. A direct, asymmetric
       // depression morph folds the fitted lower lip into the upper one.
       const x=b.a.base[i*3],y=b.a.base[3*i+1],z=b.a.base[3*i+2];
       d[3*i+2]-=.009*u*bell(Math.abs(x),.022,.013)*bell(z,1.485,.020)*sm(-.082,-.137,y);
       continue;
     }
     if(delta===m.face_blinkL||delta===m.face_blinkR||delta===m.face_slitL||delta===m.face_slitR){
        u*=sm(.017,.024,Math.abs(b.a.base[i*3]));
     }
     d[3*i]+=delta[3*i]*u;d[3*i+1]+=delta[3*i+1]*u;d[3*i+2]+=delta[3*i+2]*u;
   }
 }
 const ax=.47*mu(p.gazeX),ay=-.35*mu(p.gazeY);
 if(ax||ay){
  const c=Math.cos(ax),s=Math.sin(ax),ca=Math.cos(ay),sa=Math.sin(ay);
  for(const eye of [m.face_eyeL,m.face_eyeR])for(const i of b.faceIds){
    if(i<n)continue;
    const t=3*i,x=eye[t],y=eye[t+1],z=eye[t+2];
    const y1=y*ca-z*sa;
    d[t]+=x*c-y1*s-x;d[t+1]+=x*s+y1*c-y;d[t+2]+=y*sa+z*ca-z;
  }
 }
 const angle=over?-53*Math.PI/180:0;
 const co=Math.cos(angle),si=Math.sin(angle);
 for(const i of b.faceIds){
   const t=i*3;
   v[t]+=d[t];v[t+1]+=d[t+1]*co-d[t+2]*si;v[t+2]+=d[t+1]*si+d[t+2]*co;
 }
}
export const groups=[
  ...features.map(([k,t])=>[k,t,'Постоянная черта. Сохраняется при смене выражения и позы. Стороны указаны от лица персонажа.','Черты лица']),
  ...motions.map(([k,t])=>[k,t,'Только для этого кадра. Стороны указаны от лица персонажа.','Мимика']),
  ['pressure','Нажим','Вправо сильнее. При одинаковом нажиме более плотная область поддаётся меньше.','Контакт'],
  ['ballSize','Размер опоры','Радиус тестового шара. Вмятина меняется вместе с ним.','Контакт'],
  ['pressX','По горизонтали','Левее или правее выбранной точки на теле.','Контакт'],
  ['pressZ','По вертикали','Поднять или опустить опору.','Контакт'],
  ['frame','Объём корпуса','Меняет объём грудной клетки, боков и таза. Руки следуют за корпусом.','Сложение'],
  ['armMass','Толщина рук','Общая ширина плеча и предплечья. Размер кистей остаётся прежним.','Сложение'],
  ['legMass','Толщина ног','Толщина бедра и голени без удлинения ног.','Сложение'],
  ['head','Размер головы','Размер с учётом волос. Общий рост сохраняется.','Сложение'],
  ['neck','Шея','Толщина у основания головы.','Сложение'],
  ['slope','Наклон плеч','Поднять или опустить линию плечевого пояса.','Сложение'],
  ['fatArm','Мягкая часть рук','Дополнительная полнота над локтем и на предплечье.','Сложение'],
  ['fatThigh','Мягкая часть ног','Дополнительная полнота бёдер и голеней.','Сложение'],
  ['tone','Общий рельеф','Постоянный рельеф поверх заданных объёмов. Действует в любой позе.','Рельеф'],
  ...keys.map((id,i)=>[id,['Плечи','Руки над локтем','Предплечья','Спина','Грудные мышцы','Пресс','Ягодичные мышцы','Передняя часть бедра','Икроножные мышцы'][i],'Постоянная форма и рельеф этой области. Поправка к общему значению.','Рельеф']),
  ['effort','Общее усилие','При автоматическом расчёте прибавляется к оценке по опоре. В ручном режиме задаёт усилие с нуля.','Нагрузка'],
  ...keys.map((id,i)=>['work_'+id,['Плечи','Разгибатели рук','Предплечья','Спина','Грудные мышцы','Пресс','Ягодицы','Бёдра','Икры'][i],'Поправка к усилию этой области, без изменения постоянной формы. Нулевое усилие означает покой.','Нагрузка']),
  ['lower','Низ живота','Объём над лобком и переход к паховым складкам. Постоянная форма в любой позе.','Сложение'],
  ['apron','Положение объёма','При том же размере живота влево объём выше и плотнее, вправо больше внизу и мягче.','Сложение'],
  ['transfer','Распределение','Насколько широко смещается объём внутри корпуса и насколько далеко передаётся движение по соседним участкам. Влево локальнее, вправо шире.','Упругость'],
  ['spring','Общая упругость','Влево мягче, вправо плотнее. Напряжённые участки дополнительно поддерживают форму.','Упругость'],
  ...softness.map((id,i)=>[id,labels[i],'Отдельная поправка к общей упругости. Сравните с отключённой тяжестью в той же позе.','Упругость'])
];
export const presets={
 neutral:['Исходник',{}],
 pear:['Акцент на бёдрах',{hip:.92,shoulder:-.36,thigh:.42,seat:.48,waist:.06,rib:-.33}],
 glass:['Выраженная талия',{waist:-.48,hip:.46,rib:.51,shoulder:.44}],
 taper:['Широкие плечи',{shoulder:1.38,cap:.55,rib:1.03,hip:-.39,lats:.65,arm:.41,abs:.29}],
 low:['Мягкий низ живота',{tummy:3.60,lower:1.55,apron:.85,bellyFlex:-.33}],
 dome:['Округлый живот',{tummy:3.60,apron:-.87,bellyFlex:.44}],
 test:['Проверка тяжести',{tummy:8}],
 round:['Округлый корпус',{frame:.61,waist:.96,tummy:1.15,armMass:.3,legMass:.24,shoulder:-.14}],
 dense:['Объём и рельеф',{tone:.72,cap:.3,shoulder:.74,frame:.33,armMass:.56,legMass:.26,arm:.15,waist:.25}],
 compact:['Массивный',{frame:2.22,armMass:1.82,legMass:1.13,waist:1.27,tummy:2.14,hip:-.13,leg:-1.85,shoulder:.38,head:.19,neck:1.33,bellyFlex:-.32}],
 fine:['Тонкий силуэт',{frame:-1.55,armMass:-1.48,legMass:-1.72,leg:1.24,head:-.45,neck:-.59,waist:.05,chest:-1.14,seat:-.37,abs:.28}],
 mixed:['Гибрид',{frame:.55,legMass:-1.43,armMass:2.13,head:-.3,shoulder:.74,leg:-1.47,reach:1.15,cap:.75,neck:.83}],
 sport:['Спорт',{frame:.19,armMass:.23,tone:.26,waist:.24,legMass:.09}],
 soft:['Мягкие ткани',{frame:.45,waist:.44,legMass:.47,armMass:.55,tummy:.91,seat:.35,spring:-.52}]
};
const sm=(a,b,x)=>{const t=Math.max(0,Math.min(1,(x-a)/(b-a)));return t*t*(3-2*t)};
const hat=(a,b,c,d,x)=>sm(a,b,x)*sm(d,c,x);
const bell=(x,c,w)=>Math.exp(-((x-c)**2)/(2*w*w));
const scale=x=>x>=0?1+x:1/(1-x);
const ease=(q,s=1)=>s*Math.asinh(q/s);
// Keep original small edits exact. Continuation stays monotone away from the original interval.
const tail=(q,s)=>Math.abs(q)<=1?q:Math.sign(q)*(1+ease(Math.abs(q)-1,s));
export function effort(state){
 const {load='auto',pose='stand',params:p}=state;
 const base=state.presetLoad||weights[pose];
 return keys.map((id,i)=>load==='off'?0:Math.max(0,(load==='auto'?base[i]+(state.boost?.[i]||0):0)+(p.effort||0)+(p['work_'+id]||0)));
}
export function legacyNames(){return ['waist','tummy','chest','rib','hip','seat','back','shoulder','arm','reach','thigh','shin','leg','knee','height']}
const optionalNames=anatomy.map(([id])=>id);
export const allNames=[...legacyNames(),...groups.map(g=>g[0]),...optionalNames];
export const blank=()=>Object.fromEntries(allNames.map(i=>[i,0]));
export const baseState=(params={},pose='stand',gravity=true,load='auto')=>({params:{...blank(),...params},pose,gravity,load,contact:'none'});
async function inflate(raw){
 const stream=new Blob([Uint8Array.from(atob(raw.blob),x=>x.charCodeAt(0))]).stream();
 const body=await new Response(stream.pipeThrough(new DecompressionStream('gzip'))).arrayBuffer();
 if(body.byteLength!==raw.length)throw Error('Неполный файл фигуры');
 return body;
}
export async function fields(id,raw,forms){
 const a={},m={},body=await inflate(raw),bin=await inflate(forms);
 for(const [key,[off,n,type]] of Object.entries(raw.parts)){
  const C={float32:Float32Array,uint32:Uint32Array,uint8:Uint8Array}[type];
  a[key]=new C(body,off,n);
 }
 if(a.base.length!==forms.N*3||forms.actor!==id)throw Error('Неверный комплект фигуры');
 const n=forms.n,N=forms.N;
 for(const [key,[at,len,off,d]] of Object.entries(forms.fields)){
  const by=new Float32Array(bin,off,len*d);
  if(at<0){m[key]=by;continue}
  const indices=new Uint32Array(bin,at,len),p=m[key]=new Float32Array((key==='earsUp'||key.startsWith('face_')?N:n)*d);
  for(let j=0;j<len;j++)for(let c=0;c<d;c++)p[indices[j]*d+c]=by[j*d+c];
 }
 let last=0;
 while(last<a.tri.length&&a.tri[last]<n)last+=3;
 const b={id,a,m,raw,n,N,body:a.tri.subarray(0,last),h:id==='human'?1:0};
 prepare(b);
 return b;
}
export function volume(v,t){
 let s=0;
 for(let j=0;j<t.length;j+=3){
  const i=t[j]*3,u=t[j+1]*3,w=t[j+2]*3;
  s+=v[i]*(v[u+1]*v[w+2]-v[u+2]*v[w+1])+v[i+1]*(v[u+2]*v[w]-v[u]*v[w+2])+v[i+2]*(v[u]*v[w+1]-v[u+1]*v[w]);
 }
 return s/6;
}
// The inner and outer envelopes share material coordinates, not vertex distances.
// This avoids crossing between a nearby arm and the flank, and keeps very narrow
// triangles at the clothing borders on exactly the same continuous field.
function centreY(v,tri){
 let w=0,u=0;
 for(let t=0;t<tri.length;t+=3){
  const i=tri[t]*3,j=tri[t+1]*3,k=tri[t+2]*3;
  const a=v[i]*(v[j+1]*v[k+2]-v[j+2]*v[k+1])+v[i+1]*(v[j+2]*v[k]-v[j]*v[k+2])+v[i+2]*(v[j]*v[k+1]-v[j+1]*v[k]);
  w+=a;u+=a*(v[i+1]+v[j+1]+v[k+1]);
 }
 return u/(w*4);
}
// Approximate balance under a static two-hand or two-foot support. Sum the tetrahedra
// of the surface at equal density, then shear along the floor, leaving both supports fixed.
function balance(b,v,pose,support,amount){
 const up=pose==='hands';
 let lo=Infinity,hi=-Infinity;
 for(let i=0;i<b.n;i++)if(up?(b.m.fore[i]>.7&&support-v[i*3+2]<.001):v[i*3+2]<.001){
   lo=Math.min(lo,v[3*i+1]);hi=Math.max(hi,v[3*i+1]);
 }
 if(!(hi-lo>.005))return 0;
 const from=centreY(v,b.body);
 const edge=lo+(hi-lo)*.125, back=hi-(hi-lo)*.125;
 const shift=from<edge?edge-from:from>back?back-from:0;
 if(!shift)return 0;
 const height=up?support:Math.max(v[2],1.70);
 const displacement=shift*(up?1.21:1.04)*amount;
 for(let j=1;j<v.length;j+=3){
   const h=(up?support-v[j+1]:v[j+1])/height;
   const w=up?.58*sm(.025,.333,h)+.88*sm(.22,.862,h):sm(.044,.54,h);
   v[j]+=displacement*w;
 }
 return displacement;
}
function prepare(b){
 const {a,m,n,N,h}=b;
 const f=b.f={};
 const names=['head','neck','slope','frame','mass','limb','xArm','xFrame','leg','foot','dorsal','zerox','xz','r','lift','elbow','dorsalUp','stiff','hand','joints','belly','bellyFoot','bellyZ','bellyX'];
 for(const key of names)f[key]=new Float32Array(N);
 const surface=b.surface=new Float32Array(n*6);
 const shared=b.shared=new Float32Array(n*6);
 const region=b.region=[];
 const flex=b.flex=new Float32Array(n);
 const body=b.body;
 for(let i=0;i<N;i++){
  const t=3*i,x=a.base[t]/unit,y=a.base[t+1]/unit,r=f.r[i]=1000-a.base[t+2]/unit;
  const u=Math.abs(x),arm=i<n?m.arm[i]:0,limb=i<n?m.limb[i]:0,wrist=i<n?m.fore[i]:0;
  const d=f.limb[i]=Math.max(arm,sm(.005,.91,limb)*hat(145,207,620,640,r));
  const tr=1-d;
  const armMid=106+h*7+6*sm(300,360,r)+21*sm(334,494,r);
  f.xArm[i]=Math.sign(x)*armMid*unit;
  f.head[i]=i>=n?1:sm(184,130,r)*sm(103,65,u);
  f.neck[i]=i>=n?0:hat(131,164,185,223,r)*sm(66,32,u)*sm(-67,-41,y);
  f.slope[i]=sm(35,95,u)*hat(142,196,211,361,r)*(1-arm)+arm;
  f.frame[i]=hat(142,213,436,760,r);
  f.xFrame[i]=Math.sign(x)*(u+(armMid-19-u)*d)*unit;
  f.mass[i]=d*hat(166,230,364,489,r)*(1-wrist);
  f.leg[i]=tr*hat(452,650,854,984,r);
  f.dorsal[i]=bell(r,268,42)*hat(199,225,309,352,r)*sm(-14,5,y)*d;
  f.lift[i]=d*sm(202,460,r);
  f.elbow[i]=hat(206,231,303,351,r)*d;
  f.joints[i]=Math.max(sm(422,466,r)*limb,wrist);
  if(i>=n)continue;
  const mid=i*6,lo=1-h*.06;
  surface[mid]=tr*hat(200,265+h*8,280+h*8,350+h*8,r)*sm(39,93,-y)*(.33+.67*bell(u,38,25));
  surface[mid+1]=tr*hat(315+h*9,395+h*6,426,504,r)*sm(19,70,-y)*(.23+.77*bell(u,0,45));
  surface[mid+2]=tr*hat(269,354,404,492,r)*sm(35,82,u)*(.35+.65*bell(y,-9,25));
  surface[mid+3]=tr*hat(382,472,507,609,r)*sm(-6,59,y)*(.26+.74*bell(u,50,27));
  surface[mid+4]=d*hat(205,244,291,344,r)*(.18+.82*sm(-23,6,y));
  surface[mid+5]=tr*hat(522,573,611,699,r)*(.25+.75*sm(4,44,Math.abs(y+18)))*sm(0,22,u);
  // Wider load-bearing neighbours. Side and upper thigh fields connect the
  // abdomen and seat, while the ribs transmit less motion towards the chest.
  shared[mid]=tr*hat(179,256+h*7,289+h*7,373+h*8,r)*sm(20,102,-y)*(.26+.68*bell(u,38,33));
  shared[mid+1]=tr*hat(292+h*8,396,443,560,r)*sm(4,77,-y)*(.24+.66*bell(u,0,57));
  shared[mid+2]=tr*hat(232,343,419,539,r)*sm(23,87,u)*(.33+.57*bell(y,-9,41));
  shared[mid+3]=tr*hat(341,458,518,647,r)*sm(-24,65,y)*(.26+.64*bell(u,50,37));
  shared[mid+4]=d*hat(176,243,302,383,r)*(.18+.71*sm(-35,14,y));
  shared[mid+5]=tr*hat(467,568,621,742,r)*(.24+.65*sm(-5,58,Math.abs(y+18)))*sm(0,27,u);
  const level=r-(409+8*h);
  const t0=level/(level<0?111:139);
  const cap=tr*Math.max(0,1-t0*t0)**2;
  const side=sm(-6,54,-y);
  const xfall=sm(118,0,u);
  f.belly[i]=cap*side*(.29+.71*bell(u,0,66));
  f.bellyX[i]=cap*sm(36,-44,y)*tr;
  f.bellyZ[i]=f.belly[i]*(-level*unit)*(.52+.48*sm(10,72,-y));
  f.bellyFoot[i]=tr*hat(290,364,458,579,r)*sm(17,-88,y);
  let mx=Math.max(f.bellyFoot[i],f.belly[i],f.bellyX[i],tr*hat(218,241,557,601,r)*sm(68,45,y));
  for(let j=0;j<6;j++)mx=Math.max(mx,surface[mid+j],shared[mid+j]);
  if(mx>.00001){region.push(i);flex[i]=mx}
 }

 b.flow=new Float32Array(n);
 b.spread=new Float32Array(n);
 b.trim=new Float32Array(n);
 b.delta=new Float32Array(3*N);
 const ids=[];
 for(let i=0;i<N;i++)if(i<n?f.r[i]<174:i<b.raw.longHair)ids.push(i);
 b.faceIds=Uint32Array.from(ids);
 // Restrict checks to deformable triangles. The full-volume measurement is separate.
 const local=[];
 for(let q=0;q<body.length;q+=3){
  if(flex[body[q]]||flex[body[q+1]]||flex[body[q+2]])local.push(body[q],body[q+1],body[q+2]);
 }
 b.local=Uint32Array.from(local);
}
function inherited(b,p,v,over){
 const {a,m,f,n}=b;
 for(const key of legacyNames()){
  if(!p[key]||key==='height')continue;
  let u=tail(p[key],key==='leg'||key==='reach'?.84:key==='tummy'?2.8:1.04);
  if(key==='tummy')u*=1-sm(1,3,p.tummy);
  const at=a[key+'At'],by=a[key+'By'];
  for(let j=0;j<at.length;j++){
    const i=at[j],t=i*3;
    let q=u;
    if(over&&i<n){
     // Wrists follow the raised arm, independently of the pelvis or knee.
     if(['hip','thigh','knee','leg','seat','back','rib','chest','waist','arm','reach','shoulder'].includes(key)){
       q*=1-f.limb[i];
     }
    }
    v[t]+=by[j*3]*q;v[t+1]+=by[j*3+1]*q;v[t+2]+=by[j*3+2]*q;
  }
 }
}
function muscle(b,p,v,over,work){
 const {m,n,f}=b,z=over?1:0;
 const amps=[.69,.67,.62,.48,.39,.45,.4,.59,.45];
 const effort=[.46,.43,.39,.24,.14,.24,.15,.19,.16];
 const q=keys.map((key,i)=>[m[(key==='forearm'?'fore':key)+z]||m[(key==='forearm'?'fore':key)+'0'],
   amps[i]*ease(p.tone+p[key],1.3)+effort[i]*ease(work[i],1.3)]);
 q.push([m['armSoft'+z],.67*ease(p.fatArm)],[m['foreSoft'+z],.66*ease(p.fatArm)],[m.thighSoft0,.61*ease(p.fatThigh)],[m.shinSoft0,.51*ease(p.fatThigh)]);
 for(const [d,amount] of q){
   if(!amount)continue;
   for(let j=0;j<3*n;j++)v[j]+=d[j]*amount;
 }
 if(work[1]){
  const amount=.0048*ease(work[1]);
  // Local posterior contour of the upper arm in the two rig orientations.
  for(let i=0;i<n;i++)if(f.dorsal[i]){
    const t=i*3;
    const dx=over?b.a.base[t]+m.up[t]-Math.sign(v[t])*(.178+.012*b.h):0;
    const dy=over?b.a.base[t+1]+m.up[t+1]+.036:.04;
    const norm=Math.max(.014,Math.hypot(dx,dy));
    v[t]+=amount*f.dorsal[i]*dx/norm;
    v[t+1]+=amount*f.dorsal[i]*dy/norm;
  }
 }
}
// Smooth only the displacement of dominant edits, across neighbours on
// the same 3D surface. Leave the base, hand contacts and fine landmarks alone.
function blendLimbs(b,v,orig,amount){
 const {a,n,f}=b;
 if(!b.adj){
   const links=Array.from({length:n},()=>new Set());
   for(let j=0;j<b.body.length;j+=3)for(let u=0;u<3;u++){
     const x=b.body[j+u],y=b.body[j+(u+1)%3];links[x].add(y);links[y].add(x);
   }
   const rows=[],ids=[];
   for(let i=0;i<n;i++){
     const r=f.r[i],x=Math.abs(a.base[3*i]);
     const w=hat(142,178,432,496,r)*sm(.105,.157,x)*Math.max(f.limb[i],sm(272,191,r));
     if(w&&links[i].size){rows.push([i*3,ids.length,links[i].size,.72*w]);for(let y of links[i])ids.push(3*y)}
   }
   b.adj={rows:Float32Array.from(rows.flat()),ids:Uint32Array.from(ids),p:new Float32Array(3*n),q:new Float32Array(3*n)};
 }
 let {p,q,rows,ids}=b.adj;
 for(let j=0;j<p.length;j++)p[j]=v[j]-orig[j];
 q.set(p);
 for(let round=0;round<12;round++){
  for(let i=0;i<rows.length;i+=4){
   const j=rows[i],from=rows[i+1],num=rows[i+2],w=rows[i+3]*amount;
   let x=0,y=0,z=0;
   for(let k=from;k<from+num;k++){const a=ids[k];x+=p[a];y+=p[a+1];z+=p[a+2]}
   q[j]=p[j]+w*(x/num-p[j]);q[j+1]=p[j+1]+w*(y/num-p[j+1]);q[j+2]=p[j+2]+w*(z/num-p[j+2]);
  }
  [p,q]=[q,p];
 }
 for(let i=0;i<rows.length;i+=4)for(let j=rows[i];j<rows[i]+3;j++)v[j]=orig[j]+p[j];
}
// Preserve the linear 15 cm step down to 50 cm. Beyond it, approach zero
// smoothly with the same slope at the join and never invert the mesh.
const heightMetres=x=>x>=-8?1.70+.15*x:.50/(1-.30*(x+8));
function proportions(b,p,v,over){
 const {m,f,n,N,a,h}=b;
 const bulk=scale(.39*p.frame)-1,arm=scale(.51*p.armMass)-1,leg=scale(.43*p.legMass)-1;
 const head=scale(.21*p.head)-1,neck=scale(.32*p.neck)-1,sl=.027*ease(p.slope);
 const join=over?0:sm(.18,.67,Math.max(arm,bulk,leg));
 const orig=join?v.slice(0,3*n):null;
 const liftArm=(.026*Math.max(arm,0)+.009*Math.max(p.fatArm,0)+.0035*Math.max(0,p.tone+p.bicep));
 const pelvis=.42*sm(0,.66,bulk)*sm(.001,.34,leg);
 const wide=sm(1,3,p.tummy);
 const tummy=.03825*wide*tail(p.tummy,2.8);
 const balloon=.94*ease(tummy/.173,.95);
 const lower=.031*tail(p.lower,1.17);
 const apron=.019*ease(p.apron,1.52)*sm(0,1.5,p.tummy);
 const lift=tail(p.reach,.84)*.0391;
 const shift=tail(p.shoulder,1.04)*.026+.153*bulk+.045*Math.max(0,arm)+.009*Math.max(0,p.fatArm);

 for(let i=0;i<N;i++){
  let t=3*i,x=v[t],y=v[t+1],z=v[t+2];
  const r=f.r[i],s=Math.sign(x),d=f.limb[i],tr=1-d;
  const w=f.frame[i]*bulk;
  const mx=f.head[i]*head,my=f.neck[i]*neck;
  x+=mx*x+my*x;y+=(y+.036)*mx+(y+.026)*my;z+=(z-1.446)*mx;
  if(over&&i<n){x+=m.up[t];y+=m.up[t+1];z+=m.up[t+2]}
  if(over&&i>=n){x+=m.earsUp[t]*(1+head);y+=m.earsUp[t+1]*(1+head);z+=m.earsUp[t+2]*(1+head)}
  if(w!==0){
    const q=w*(1-pelvis*sm(360,505,r));
    const torso=tr*(1-.14*sm(0,.85,bulk)*sm(387,541,r));
    x+=q*torso*a.base[t];
    if(!over)x+=s*w*d*(.149+.036*sm(336,480,r))*(1-pelvis*.55*sm(375,513,r));
    y+=q*(a.base[t+1]+.027)*tr;
    y-=.062*bulk*tr*sm(0,.59,bulk)*hat(268,385,421,558,r)*sm(7,66,-a.base[t+1]/unit);
  }
  if(over){
    const sw=d*sm(153,227,r);
    const coef=arm+tail(p.arm,1)*.177;
    x+=s*sw*(shift+.008*Math.max(0,p.arm));
    z+=lift*f.lift[i];
    if(coef!==0&&f.mass[i]){
      const mid=s*(.178+.012*h+.011*sm(280,416,r));
      const u=f.mass[i]*coef;
      x+=u*(a.base[t]+m.up[t]-mid);
      y+=u*(a.base[t+1]+m.up[t+1]+.032+.023*sm(265,458,r));
    }
  }else if(d){
    x+=s*d*liftArm*hat(157,233,355,561,r);
    const taper=sm(300,476,r);
    const u=f.mass[i]*arm*(1-.18*taper*sm(.32,1,arm));
    x+=u*(a.base[t]-f.xArm[i]);
    y+=u*(a.base[t+1]+.022);
    x+=s*arm*d*(.019*sm(220,301,r)+.009*sm(321,434,r));
    x+=s*d*Math.max(0,leg)*.074*sm(362,510,r);
  }
  if(!over&&(arm||bulk||leg)){
    const armTop=hat(124,182,193,288,r)*sm(32,117,Math.abs(a.base[t]/unit));
    const fill=sm(0,.43,arm)*.6*arm+.28*sm(0,.52,bulk)*bulk;
    z+=.036*fill*armTop*(1-.79*sm(.175,.239,Math.abs(a.base[t])));
    x+=s*.019*fill*armTop;
    const grip=sm(.30,1,arm)*d*sm(385,495,r);
    x+=.24*grip*(a.base[t]-s*(.225+.008*h));
    y+=.24*grip*(a.base[t+1]+.014);
    z+=.17*grip*(a.base[t+2]-.884);
    x+=s*.016*sm(.47,1,arm)*d*hat(260,326,352,436,r);
    x-=s*.006*sm(.47,1,arm)*d*bell(r,391,29);
    if(i<n&&r>425){
      const shape=leg*sm(0,.41,leg);
      x+=s*tr*shape*(.018*hat(426,496,525,600,r)*sm(24,128,Math.abs(a.base[t]/unit))+.022*sm(675,764,r)*sm(0,40,Math.abs(a.base[t]/unit)));
      y-=tr*sm(520,645,r)*shape*.031*hat(509,676,778,933,r)*sm(-4,-39,a.base[t+1]/unit);
    }
  }
  if(tummy&&i<n){
    x+=.47*balloon*f.bellyX[i]*a.base[t];
    y-=tummy*f.belly[i];
    z+=.75*balloon*f.bellyZ[i];
    // Permanent grading on the fitted body: a broad apron into the pelvis versus
    // a shorter, firmer transition at the ribcage. These labels do not flip with gravity.
    const blend=hat(464,528,543,631,r)*sm(-.015,.095,-a.base[t+1])*tr;
    const base=sm(.127,.04,Math.abs(a.base[t]));
    const thorax=hat(236,302,327,398,r)*tr*sm(.018,.12,-a.base[t+1]);
    y-=balloon*(.022*blend*(.44+.56*base)+.0065*thorax);
    z-=balloon*.008*blend*base;
    x+=balloon*.059*blend*a.base[t];
    if(!over)x+=s*d*.058*balloon*sm(205,400,r);
    if(over)z-=.009*hat(290,322,355,403,r)*tr*sm(0,.121,-a.base[t+1])*balloon;
  }
  if(i<n&&(lower||apron)){
    const xc=Math.abs(a.base[t]),yc=a.base[t+1];
    const center=.57+.43*bell(xc,0,.093);
    const anchor=tr*sm(.018,-.098,yc)*center;
    // Blend the two sides of the lower abdomen into the upper thighs. Lay
    // this field on the original shape so turning upside down never moves its origin.
    const level=499+4*h;
    const pubic=tr*center*sm(.026,-.074,yc)*bell(r,level,r<level?65:70)*hat(340,424,551,662,r);
    const lobe=anchor*hat(307,372,414,521,r);
    const offset=Math.tanh((r-409)*.022);
    y-=lower*pubic+.85*apron*lobe*offset;
    z-=.23*lower*pubic+.35*apron*lobe;
    x+=1.68*lower*pubic*a.base[t];
  }
  z+=sl*f.slope[i];
  if(leg!==0&&f.leg[i]){
    const l=leg*f.leg[i];
    const mid=leg<0?.035+.009*sm(480,600,r)-.012*sm(727,913,r):.003+.026*sm(620,809,r);
    const anchor=(leg>0?Math.min(mid,Math.abs(a.base[t])*.77):mid)*s;
    x+=l*(a.base[t]-anchor);
    // Soften the join at the outside of the knee on deliberately heavy builds.
    if(leg>0)x+=s*tr*leg*sm(0,.35,leg)*sm(.060,.126,Math.abs(a.base[t]))*
      (.042*bell(r,691,36)-.021*bell(r,561,44)+.025*bell(r,447,52));
    y+=l*(a.base[t+1]+.028-.034*sm(642,788,r));
  }
  v[t]=x;v[t+1]=y;v[t+2]=z;
 }
 if(join)blendLimbs(b,v,orig,join);
 torsoShape(b,v,p);
 segmentLengths(b,v,p,over);
 // Height scales the vertical axis once. Head size is independent of total height.
 const factor=heightMetres(p.height)/(1.70+.254*head);
 if(!Number.isFinite(factor)||factor<=0)throw Error('Рост должен быть больше нуля');
 if(factor!==1)for(let t=2;t<v.length;t+=3)v[t]*=factor;
}
function incline(v,k,tummy,frame){
 // Rotate along a short circular arc through the pelvis, with tangent upper and lower parts.
 const y0=-.014,z0=.79*k,span=(.26+.092*sm(1,8,tummy)+.102*sm(.5,2.4,frame))*k,angle=.51-.05*sm(2,10,tummy),R=span/angle;
 for(let j=1;j<v.length;j+=3){
  const u=v[j]-y0,w=v[j+1]-z0;
  if(w<=0)continue;
  const z=Math.min(w,span),q=angle*z/span;
  const c=Math.cos(q),s=Math.sin(q);
  v[j]=y0+c*u-R*(1-c)-s*(w-z);
  // A free apron does not bend around the same short radius as the spine.
  const hang=sm(1,5,tummy)*sm(-.078,-.355,u);
  v[j+1]=z0+s*u+R*s+c*(w-z)-.64*s*u*hang;
 }
}
// Static elastic displacement. Direction is fixed in the world, material labels stay on the skin.
// Translate free tissue down, return displaced volume along the transverse surface normal.
// Every solve starts from scratch. No previous application of gravity is inherited.
export function settle(b,v,state,work,right=state.params){
 const {surface,region,flow,spread,trim,n,local,a,f}=b,p=state.params;
 const down=state.gravityVector||[0,0,state.pose==='hands'?1:-1];
 const inv=down[2]>0?-1:1;
 const lean=state.pose==='lean';
 const amounts=[.021,.019,.012,.016,.010,.009];
 const support=[work[4]*.21,work[5]*.50,work[3]*.28,work[6]*.42,work[1]*.43,work[7]*.33];
 const height=heightMetres(p.height)/1.70;
 function response(p){
   const mass=[.31*p.frame+.26*p.chest,.4*p.frame+.42*p.tummy+.12*p.lower,.32*p.frame+.17*p.waist,
    .32*p.frame+.28*p.seat,.27*p.armMass+.22*p.fatArm,.26*p.legMass+.22*p.fatThigh];
   return amounts.map((max,i)=>{
     const k=scale(.95*(p.spring+p[softness[i]]));
     const u=scale(mass[i])**1.12*height/(k*(1+support[i]));
     // Large deflections stretch the springs. This is a soft response without a clamp.
     return max*1.35*Math.asinh(u/1.35);
   });
 }
 const amps=response(p),other=p===right?amps:response(right);
 const wide=sm(1,3,p.tummy);
 const tummy=.03825*wide*tail(p.tummy,2.8);
 const spring=scale(.95*(p.spring+p.bellyFlex));
 const relax=(.96+.06*height)*(1+.11*Math.tanh(p.apron))/(1+support[1]*.77)*2.35/(1.35+spring);
 const load=Math.asinh(tummy*4.85)*.110*relax;
 const transfer=scale(.95*p.transfer);
 const send=transfer*2/(1+transfer);
 const share=.4*send;
 const floating=inv<0?1:.91;
 const pressure=load*.355*send*floating;
 const brace=1/(1+.24*work[5]);
 const shared=b.shared;
 const fall=inv<0?load*(.120+.100*2/(1+scale(p.chestFlex*.88))):0;
 const otherFall=inv<0?load*(.120+.100*2/(1+scale(right.chestFlex*.88))):0;
 const start=volume(v,local);
 for(const i of region){
   // Mix local responses, then restore volume on the whole joined surface.
   const blend=amps===other?0:sm(.036,-.036,a.base[3*i]);
   let q=0,r=0,a0=0;
   for(let j=0;j<6;j++){
     const wi=surface[6*i+j];
     const w=wi+(shared[6*i+j]-wi)*share;
     if(w===0)continue;
     const ds=w*(amps[j]+blend*(other[j]-amps[j]))*(j===1?1-wide:1);
     q+=ds;
     if(j===0||j===1)r-=ds;
     if(j===3)r+=ds;
     if(j===2||j===4||j===5)a0+=ds;
   }
   if(wide){
     const root=load*.39*f.bellyFoot[i], free=load*.61*f.belly[i];
     const level=f.r[i],x=a.base[3*i],y=a.base[i*3+1],tr=1-f.limb[i];
     const pos=inv*(level-413-7*b.h);
     const upper=hat(217,276,311,381,level),lower=hat(470,528,545,611,level);
     const ribs=inv<0?upper:lower;
     const pad=(inv<0?.19:.51)*ribs;
     const mass=f.bellyFoot[i];
     const core=tr*sm(.029,-.10,y)*hat(221,266,529,595,level);
     const skin=sm(.092,.015,Math.abs(x));
     const side=sm(.054,.14,Math.abs(x));
     // Asymmetric contour in world gravity. Shallow tissue hangs more freely, the
     // deeper layer trades volume between the two ends of the torso and both flanks.
     const stream=hat(-108,-54,58,139,pos)*Math.tanh(pos/65);
     const pocket=hat(26,79,93,154,pos);
     const receiving=pad*core*(.44+.56*skin);
     q+=(fall+blend*(otherFall-fall))*hat(198,281,307,379,level)*tr*sm(.019,.151,-y);
     q+=root+free+pressure*(receiving*.74+.115*mass+.33*pocket*core);
     // Transmission depends on which area receives the load. A supported chest
     // moves less with the abdomen than the fold over the upper thighs does.
     q+=load*.072*pocket*mass*sm(.012,.06,-y);
     v[3*i+1]-=pressure*core*(stream*.48+pad*.41)*brace;
     v[3*i]+=Math.sign(x)*pressure*side*core*(.56*stream+.30*pad);
     r-=tummy*(f.belly[i]*.80+.20*mass);
   }
   const t=i*3;
   v[t]+=down[0]*q;
   v[t+1]+=down[1]*q;
   v[t+2]+=down[2]*q;
   flow[i]=q;
   spread[i]=r;
   trim[i]=a0*Math.sign(v[t]);
 }
 const shifted=volume(v,local);
 function returnVolume(ratio){
  for(const i of region){
   v[3*i]+=ratio*trim[i];
   v[3*i+1]+=ratio*spread[i];
  }
 }
 // Estimate the first-order response on the actual triangle mesh, including shoulders and fold.
 returnVolume(.1);
 const first=volume(v,local);
 const slope=10*(first-shifted);
 let coeff=.1,left=first-start;
 if(Math.abs(slope)>1e-10){
   for(let iter=0;iter<3;iter++){
    const step=-left/slope;
    returnVolume(step);
    coeff+=step;
    left=volume(v,local)-start;
    if(Math.abs(left)<1e-9)break;
   }
 }else{returnVolume(-.1);coeff=0;left=shifted-start}
 return {amps,coeff,error:left};
}
export function geometry(b,state,v=new Float32Array(b.a.base.length)){
 const {n,a,m,f}=b,{pose,gravity}=state;
 const over=pose==='raised'||pose==='hands',inverted=pose==='hands';
 let params=state.params;
 if(optionalNames.some(n=>!Object.hasOwn(params,n)))params={...Object.fromEntries(optionalNames.map(n=>[n,0])),...params};
 if(!(pose in poses)||!['auto','off','manual'].includes(state.load)||typeof gravity!=='boolean'||allNames.some(n=>!Number.isFinite(params[n])))throw Error('Неполные параметры формы');
 if(v===a.base)throw Error('Нельзя изменить исходник');
 const [p,right]=shapeProfiles(params);
 state={...state,params:p};
 const work=effort(state);
 function form(p,out){
   out.set(a.base);
   inherited(b,p,out,over);
   expression(b,p,out,over);
   faceShape(b,out,p,over);
   muscle(b,p,out,over,work);
   proportions(b,p,out,over);
   if(pose==='lean')incline(out,heightMetres(p.height)/1.70,p.tummy,p.frame);
 }
 form(p,v);
 if(p!==right){
   const alternate=b.alternate??=new Float32Array(v.length);
   form(right,alternate);
   joinSides(b,v,alternate);
 }
 if(!over&&(p.thighLength||p.calfLength||p.footSize||right.thighLength||right.calfLength||right.footSize)){
   let floor=Infinity;
   for(let i=0;i<n;i++)if(f.r[i]>920&&f.limb[i]<.1)floor=Math.min(floor,v[3*i+2]);
   if(Number.isFinite(floor))for(let j=2;j<v.length;j+=3)v[j]-=floor;
 }
 let support=0;
 if(inverted){
   for(let i=0;i<n;i++)if(m.fore[i]>.7)support=Math.max(support,v[3*i+2]);
 }else if(over){
   for(let i=0;i<n;i++)support=Math.min(support,v[3*i+2]);
 }
 // Fade in the standing correction. Applying the full centre-of-mass
 // shift at the first positive step above 1 skipped 8–10 mm of depth.
 const stance=inverted?1:pose==='stand'?sm(1,1.65,p.tummy):0;
 const correction=stance?balance(b,v,pose,support,stance):0;
 const calc=gravity?settle(b,v,state,work,right):null;
 if(inverted){
  for(let i=0;i<v.length;i+=3){v[i]=-v[i];v[i+2]=support-v[i+2]}
 }else if(over)for(let i=2;i<v.length;i+=3)v[i]-=support;
 const contact=probe(b,v,state.contact?.endsWith('R')?{...state,params:right}:state,work,volume);
 const bounds=box(v);
 if(!Number.isFinite(bounds.x+bounds.y+bounds.z)||Math.min(bounds.x,bounds.y,bounds.z)<1e-8)throw Error('Эти значения не позволяют построить сетку');
 return {v,work,calc,bounds,support,over,correction,contact};
}
export function box(v){
 let x0=Infinity,x1=-Infinity,y0=Infinity,y1=-Infinity,z0=Infinity,z1=-Infinity;
 for(let j=0;j<v.length;j+=3){
   x0=Math.min(x0,v[j]);x1=Math.max(x1,v[j]);
   y0=Math.min(y0,v[j+1]);y1=Math.max(y1,v[j+1]);
   z0=Math.min(z0,v[j+2]);z1=Math.max(z1,v[j+2]);
 }
 return {x:x1-x0,y:y1-y0,z:z1-z0,x0,x1,y0,y1,z0,z1};
}
export function part(x,b,i){return x>=b.raw.longHair&&!b.raw.ears.some(([l,r])=>x>=l&&x<r)}
export function extent(b,v,short=false){
 let lo=Infinity,hi=-Infinity;
 for(let i=0;i<b.N;i++){if(short&&part(i,b))continue;lo=Math.min(lo,v[3*i+2]);hi=Math.max(hi,v[3*i+2])}
 return hi-lo;
}
