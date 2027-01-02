// All masks live on the rest mesh in metres or in the fitted 0–1000 body
// stations. They follow their original vertices across changes of pose.
const ramp=(a,b,x)=>{
 const t=Math.max(0,Math.min(1,(x-a)/(b-a)));
 return t*t*(3-2*t);
};
const band=(a,b,c,d,x)=>ramp(a,b,x)*ramp(d,c,x);
const grow=(x,k)=>Math.exp(k*Math.asinh(x))-1;
const move=(x,k)=>Math.asinh(x)*k;

export function faceShape(b,v,p,over){
 if(!(p.eyeSize||p.eyeSpace||p.eyeHeight||p.eyeTilt||p.earSize||p.earFlare||p.earTip||p.earHeight))return;
 const size=grow(p.eyeSize,.18),spacing=move(p.eyeSpace,.004),height=move(p.eyeHeight,.005);
 const tilt=move(p.eyeTilt,.18),cos=Math.cos(tilt)*(1+size),sin=Math.sin(tilt)*(1+size);
 const ear=grow(p.earSize,.24),lift=move(p.earHeight,.009),flare=move(p.earFlare,.008),tip=move(p.earTip,.025);
 const angle=over?-53*Math.PI/180:0,c=Math.cos(angle),s=Math.sin(angle),{base}=b.a;
 for(const i of b.faceIds){
   const j=i*3,x=Math.abs(base[j]),sign=Math.sign(base[j]),y=base[j+1],z=base[j+2];
   // The eye shell, lid edges, lashes and iris share one transform. Fade
   // into the brow, nasal bridge and cheek instead of scaling a separate iris.
   const orbit=band(.002,.014,.047,.071,x)*band(1.51,1.538,1.574,1.609,z)*ramp(-.068,-.104,y);
   const pinna=i<b.n?ramp(.060,.078,x)*band(1.486,1.511,1.556,1.581,z)*band(-.084,-.057,-.027,-.004,y):0;
   if(!(orbit||pinna))continue;
   const ex=x-.03,ez=z-1.555;
   const apex=pinna*ramp(1.528,1.567,z)*ramp(.065,.078,x);
   const dx=orbit*(spacing+(cos-1)*ex-sin*ez)+pinna*((x-.066)*ear+flare)+apex*tip;
   const dy=orbit*(y+.118)*size+pinna*((y+.04)*ear+flare*.45)+apex*tip*.46;
   const dz=orbit*(height+sin*ex+(cos-1)*ez)+pinna*((z-1.534)*ear+lift)+apex*tip*.78;
   v[j]+=sign*dx;v[j+1]+=dy*c-dz*s;v[j+2]+=dy*s+dz*c;
 }
}

// Anchor a change in hand or foot scale to a narrow section of the *current*
// mesh. The wrist/ankle may already have moved with a build or length edit.
function pivot(b,v,station,arm){
 const result=[[0,0,0,0],[0,0,0,0]];
 for(let i=0;i<b.n;i++){
   const w=(1-Math.abs(b.f.r[i]-station)/15)*(arm?b.f.limb[i]:1-b.f.limb[i]);
   if(w<.1)continue;
   const j=3*i,q=result[+(b.a.base[j]<0)];
   for(let k=0;k<3;k++)q[k]+=w*v[j+k];
   q[3]+=w;
 }
 for(const q of result)if(q[3])for(let k=0;k<3;k++)q[k]/=q[3];
 return result;
}

export function segmentLengths(b,v,p,over){
 if(!(p.upperArmLength||p.forearmLength||p.handSize||p.fingerLength||p.thumbLength||
      p.thighLength||p.calfLength||p.footSize||p.neckLength||p.torsoLength||p.headWidth))return;
 const neck=move(p.neckLength,.019),width=grow(p.headWidth,.115),torso=move(p.torsoLength,.051);
 const upper=grow(p.upperArmLength,.155)*.191,fore=grow(p.forearmLength,.17)*.21;
 const thigh=grow(p.thighLength,.15)*.37,calf=grow(p.calfLength,.15)*.39;
 const hand=grow(p.handSize,.215),foot=grow(p.footSize,.205);
 const fingers=grow(p.fingerLength,.22)*.055,thumb=grow(p.thumbLength,.22)*.048;
 const wrist=hand&&pivot(b,v,462,true),ankle=foot&&pivot(b,v,945,false);
 const {f,a,m,n,N}=b;
 for(let i=0;i<N;i++){
   const j=i*3,r=f.r[i],x=a.base[j],side=+(x<0),arm=f.limb[i];
   const head=i>=n?1:ramp(191,142,r)*ramp(.13,.062,Math.abs(x));
   const trunk=arm+(1-arm)*ramp(438,229,r);
   v[j]*=1+width*head;
   let dz=neck*head+torso*trunk;
   if(i<n){
     if(arm){
       const h=hand*arm*ramp(429,489,r);
       if(h)for(let k=0;k<3;k++)v[j+k]+=h*(v[j+k]-wrist[side][k]);
       dz+=(over?1:-1)*arm*(upper*ramp(212,338,r)+fore*ramp(338,462,r));
       if((fingers||thumb)&&r>475&&m.fore[i]){
         const tip=m.digits[5*i+4]*thumb*ramp(474,529,r);
         const last=fingers*ramp(508,562,r)*(1-m.digits[5*i+4]);
         const gain=arm*m.fore[i]*(1+hand);
         if(over){
           // Both palms rest on a plane in the inverted template.
           v[j]-=Math.sign(x)*gain*tip;
           v[j+1]+=gain*(last+.55*tip);
         }else{
           v[j+1]-=gain*tip*.74;
           dz-=gain*(last+.65*tip);
         }
       }
     }
     if(r>492&&arm<1){
       const w=foot*ramp(898,968,r);
       if(w)for(let k=0;k<3;k++)v[j+k]+=w*(v[j+k]-ankle[side][k]);
       dz-=(1-arm)*(thigh*ramp(492,712,r)+calf*ramp(712,945,r));
     }
   }
   v[j+2]+=dz;
 }
}

export function torsoShape(b,v,p){
 if(!(p.ribDepth||p.waistDepth||p.chestHeight||p.chestSpread||p.chestRound||p.bellyHeight||
      p.pelvisDepth||p.pelvisTilt||p.pelvisHeight||p.seatHeight||p.groinVolume))return;
 const rib=grow(p.ribDepth,.14),chest=move(p.chestHeight,.024),distance=move(p.chestSpread,.011);
 const waist=grow(p.waistDepth,.16);
 const round=move(p.chestRound,.016),belly=move(p.bellyHeight,.033);
 const depth=grow(p.pelvisDepth,.17),tilt=move(p.pelvisTilt,.13),pelvis=move(p.pelvisHeight,.03);
 const seat=move(p.seatHeight,.024),groin=move(p.groinVolume,.018);
 const {a,f,n}=b;
 for(let i=0;i<n;i++){
   const r=f.r[i],tr=1-f.limb[i];
   if(!tr||r<160||r>662)continue;
   const j=3*i,bx=a.base[j],x=Math.abs(bx),y=a.base[j+1];
   const bust=tr*band(178,254,286,351,r)*ramp(-.045,-.145,y);
   const lobe=bust*band(.001,.048,.089,.148,x);
   const abs=tr*band(296,380,434,529,r)*ramp(.01,-.108,y);
   const hips=tr*band(336,446,517,662,r);
   const posterior=hips*ramp(.002,.093,y)*band(363,449,510,612,r);
   const pubis=tr*ramp(.095,.021,x)*band(437,496,518,581,r)*ramp(-.011,-.096,y);
   const angle=tilt*hips,c=Math.cos(angle),s=Math.sin(angle);
   const py=v[j+1]*(1+depth*hips),pz=v[j+2]-.884;
   v[j]+=Math.sign(bx)*distance*lobe;
   const section=rib*band(163,219,292,389,r)+waist*band(275,344,360,420,r);
   v[j+1]=py*c-pz*s+section*(v[j+1]+.026)*tr-round*lobe-groin*pubis;
   v[j+2]+=(c-1)*pz+s*py+pelvis*hips+seat*posterior+chest*bust+belly*abs-groin*.48*pubis;
 }
}

export function joinSides(b,left,right){
 // Use material space, not current X. The original L hand remains L even
 // after crossing arms or rolling the entire figure upside down.
 for(let i=0;i<b.N;i++){
   const j=3*i,x=b.a.base[j],r=b.f.r[i];
   // Blend at the connected bridge and pelvis, never across separated
   // feet or the two eye surfaces. Keep the two leg lengths independent.
   const width=.036-.029*ramp(500,550,r)-.026*ramp(165,125,r);
   const w=ramp(-width,width,x);
   if(w===1)continue;
   for(let k=j;k<j+3;k++)left[k]=w===0?right[k]:left[k]*w+right[k]*(1-w);
 }
}
