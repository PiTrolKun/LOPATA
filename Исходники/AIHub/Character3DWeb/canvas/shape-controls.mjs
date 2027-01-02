// Common values stay in the original parameter dictionary. Optional deltas
// are relative to that value, so a linked edit preserves a chosen asymmetry.
export const anatomy=[
 ['fullness','Общая полнота','Overall fullness','Сложение','height'],
 ['torsoLength','Длина корпуса','Torso length','Сложение','height'],
 ['neckLength','Длина шеи','Neck length','Сложение','head'],
 ['headWidth','Ширина головы','Head width','Сложение','head'],
 ['ribDepth','Глубина грудной клетки','Rib cage depth','Корпус','chest'],
 ['waistDepth','Глубина талии','Waist depth','Корпус','waist'],
 ['chestHeight','Высота груди','Chest position','Корпус','chest'],
 ['chestSpread','Расстояние между центрами груди','Chest spacing','Корпус','chest'],
 ['chestRound','Округлость груди','Chest roundness','Корпус','chest'],
 ['bellyHeight','Высота живота','Abdomen position','Корпус','tummy'],
 ['pelvisDepth','Глубина таза','Pelvis depth','Корпус','hip'],
 ['pelvisTilt','Наклон таза','Pelvic tilt','Корпус','hip'],
 ['pelvisHeight','Высота таза','Pelvis height','Корпус','hip'],
 ['seatHeight','Высота ягодиц','Seat position','Корпус','hip'],
 ['groinVolume','Объём паховой области','Groin volume','Корпус','hip'],
 ['upperArmLength','Длина руки до локтя','Upper arm length','Руки','arm'],
 ['forearmLength','Длина предплечья','Forearm length','Руки','arm'],
 ['handSize','Размер кисти','Hand size','Руки','arm'],
 ['fingerLength','Длина четырёх пальцев','Finger length','Руки','arm'],
 ['thumbLength','Длина большого пальца','Thumb length','Руки','arm'],
 ['thighLength','Длина бедра','Thigh length','Ноги','thigh'],
 ['calfLength','Длина голени','Lower leg length','Ноги','shin'],
 ['footSize','Размер стопы','Foot size','Ноги','shin'],
 ['eyeSize','Размер глаз','Eye size','Черты лица','head'],
 ['eyeSpace','Расстояние между глазами','Eye spacing','Черты лица','head'],
 ['eyeHeight','Высота глаз','Eye position','Черты лица','head'],
 ['eyeTilt','Наклон глаз','Eye tilt','Черты лица','head'],
 ['earSize','Размер ушей','Ear size','Черты лица','head'],
 ['earFlare','Разворот ушей','Ear flare','Черты лица','head'],
 ['earTip','Заострение ушей','Ear tips','Черты лица','head'],
 ['earHeight','Высота ушей','Ear position','Черты лица','head']
];

export const paired=new Set([
 'hip','seat','shoulder','arm','reach','thigh','shin','knee','chest',
 'slope','armMass','legMass','fatArm','fatThigh','cap','bicep','forearm','lats','pecs','glute','upperleg','calf',
 'chestFlex','seatFlex','armFlex','legFlex','sideFlex','cheekBone','cheekFull','browAngle','restLip',
 'seatHeight','chestHeight','chestSpread','chestRound','pelvisDepth','pelvisHeight','groinVolume',
 ...anatomy.filter(([, , ,g])=>['Руки','Ноги','Черты лица'].includes(g)).map(([id])=>id)
]);
export const sideKey=(id,side)=>'side'+side+'_'+id;
export const sideValue=(p,id,side)=>(p[id]??0)+(paired.has(id)?p[sideKey(id,side)]??0:0);
export function setSideValue(p,id,side,value){
 if(!paired.has(id)||!['L','R'].includes(side)||!Number.isFinite(value))throw Error('Invalid paired edit');
 const key=sideKey(id,side),offset=value-(p[id]??0);
 if(!offset)delete p[key];else p[key]=offset;
}

export function shapeProfiles(params){
 let l=params,r=params;
 if(params.fullness){
   // A global build adjustment remains additive to all local values.
   const gain=Math.asinh(params.fullness);
   l=r={...params};
   for(const [id,k] of Object.entries({frame:.38,waist:.21,tummy:.66,lower:.29,seat:.31,
     armMass:.23,fatArm:.38,legMass:.24,fatThigh:.38,neck:.18,cheekFull:.38}))
     l[id]+=k*gain;
 }
 const base=l;
 for(const id of paired){
   const a=params[sideKey(id,'L')],b=params[sideKey(id,'R')];
   if((a!==undefined&&!Number.isFinite(a))||(b!==undefined&&!Number.isFinite(b)))throw Error('Invalid paired edit');
   if(a){
     if(l===base)l={...base};
     l[id]+=a;
   }
   if(b){
     if(r===base)r={...base};
     r[id]+=b;
   }
 }
 return [l,r];
}
