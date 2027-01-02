// Quasi-static contact with a movable test ball. Forces are illustrative. No time steps.
export const sites={
 none:'Без контакта', abdomen:'Живот', thighL:'Левое бедро', thighR:'Правое бедро',seatL:'Слева сзади',seatR:'Справа сзади'
};
const smooth=(a,b,x)=>{const u=Math.max(0,Math.min(1,(x-a)/(b-a)));return u*u*(3-2*u)};
const pos=x=>x>0?1+x:1/(1-x);
const signed=(a,t)=>a*Math.tanh(t);
// Support in the axis of approach for the continuous triangle patch. A ball
// resting on all mesh vertices can still cut through an edge or a face.
// Search for a tangent on each edge and in the open triangle in projected XZ.
export function tangentY(v,tri,x,z,side,radius){
 let best=-Infinity;
 const r2=radius*radius;
 function edge(i,j){
   const u=v[i]-x,w=v[i+2]-z,dx=v[j]-v[i],dz=v[j+2]-v[i+2],dy=side*(v[j+1]-v[i+1]);
   const len=dx*dx+dz*dz;
   const near=len>1e-20?-(u*dx+w*dz)/len:0;
   const rad=r2-(u+near*dx)**2-(w+near*dz)**2;
   if(rad<=0)return;
   const t=len>1e-20?Math.min(1,Math.max(0,near+dy*Math.sqrt(rad/(len*(len+dy*dy))))):dy>0?1:0;
   const h=r2-(u+t*dx)**2-(w+t*dz)**2;
   if(h>=0)best=Math.max(best,side*v[i+1]+t*dy+Math.sqrt(h));
 }
 for(let f=0;f<tri.length;f+=3){
   const i=tri[f]*3,j=tri[f+1]*3,k=tri[f+2]*3;
   if(Math.min(v[i],v[j],v[k])>x+radius||Math.max(v[i],v[j],v[k])<x-radius||
      Math.min(v[i+2],v[j+2],v[k+2])>z+radius||Math.max(v[i+2],v[j+2],v[k+2])<z-radius||
      side*v[i+1]+radius<best&&side*v[j+1]+radius<best&&side*v[k+1]+radius<best)continue;
   edge(i,j);edge(j,k);edge(k,i);
   const ax=v[j]-v[i],az=v[j+2]-v[i+2],ay=side*(v[j+1]-v[i+1]);
   const bx=v[k]-v[i],bz=v[k+2]-v[i+2],by=side*(v[k+1]-v[i+1]);
   const den=ax*bz-az*bx;
   if(Math.abs(den)<1e-14)continue;
   const gx=(ay*bz-az*by)/den,gz=(ax*by-ay*bx)/den;
   const h=radius/Math.sqrt(1+gx*gx+gz*gz);
   const u=x+gx*h-v[i],w=z+gz*h-v[i+2];
   const p=(u*bz-w*bx)/den,q=(w*ax-u*az)/den;
   if(p>=0&&q>=0&&p+q<=1)best=Math.max(best,side*v[i+1]+p*ay+q*by+h);
 }
 return best;
}
export function probe(b,v,state,work,volume){
 // Keep a sparse displacement layer in anatomical coordinates. It follows
 // subsequent posing, and does not recreate a hidden collision object.
 if(state.dent){
   const {count,offsets}=state.dent;
   if(count!==b.n||!Array.isArray(offsets)||offsets.length>2*b.n||offsets.length%2)throw Error('Pressure layer');
   let last=-1;
   for(let j=0;j<offsets.length;j+=2){
     const i=offsets[j],y=offsets[j+1];
     if(!Number.isInteger(i)||i<=last||i>=b.n||!Number.isFinite(y)||Math.abs(y)>.25)throw Error('Pressure offset');
     v[3*i+1]+=y;
     last=i;
   }
 }
 const site=state.contact||'none';
 if(!Object.hasOwn(sites,site))throw Error('Неизвестная точка контакта');
 if(site==='none')return null;
 const {n,a,body,f}=b,p=state.params;
 const down=state.pose==='hands'?-1:1;
 const face=site.startsWith('seat')?1:-1;
 const side=site.endsWith('L')?1:site.endsWith('R')?-1:0;
 const thigh=site.startsWith('thigh');
 const region=!side?'belly':thigh?'leg':'seat';
 const target=site==='abdomen'?411:thigh?601:482;
 const muscles=work[region==='belly'?5:thigh?7:6];
 const stiffness=pos(.56*(p.spring+p[region+'Flex']))*(1+.33*muscles);
 const size=pos(p.ballSize*.40);
 const radius=(!side?.088:.068)*size;
 const travel=radius*.52*(1-Math.exp(-.91*pos(p.pressure)/stiffness));
 if(radius<1e-5||!Number.isFinite(radius+travel))throw Error('Невозможно построить опору такого радиуса');
 const aim=(side||0)*.079;
 let best=-Infinity,at=-1;
 for(let i=0;i<n;i++){
   const k=i*3;
   if(f.limb[i]>.11)continue;
   const r=(f.r[i]-target)*.0017,dx=a.base[k]-aim;
   const value=face*a.base[k+1]-31*(r*r+dx*dx);
   if(value>best){at=k;best=value}
 }
 const x=(side?v[at]:0)+signed(.101,p.pressX)*down;
 const z=v[at+2]+signed(.133,p.pressZ);
 let top=-Infinity;
 for(let i=0;i<n;i++){
    const k=3*i;
    const d2=(v[k]-x)**2+(v[k+2]-z)**2;
    if(d2<radius*radius)top=Math.max(top,face*v[k+1]+Math.sqrt(radius*radius-d2));
 }
 if(!Number.isFinite(top))throw Error('Шар вне фигуры. Верните сдвиг к нулю.');
 if(state.pressureOff){
   const tangent=tangentY(v,body,x,z,face,radius+.00044);
   if(!Number.isFinite(tangent))throw Error('Invalid contact');
   return {site,center:[x,face*tangent,z],radius,travel:0,maxIn:0,restore:0,affected:0};
 }
 let center=top-travel;
 const upper=top-radius;
 const surface=volume(v,body);
 const ids=[],direction=[],initial=[],prior=[];
 // An outward safety offset accounts for the flat chord of a mesh triangle.
 // Extend a tangent cap over the rim for a smooth finite gradient.
 const skin=.0012;
 let maxIn=0;
 for(let t=0;t<n;t++){
    const k=t*3;
    const dx=v[k]-x,dz=v[k+2]-z;
    const dist=Math.sqrt(dx*dx+dz*dz)/radius;
    const y=face*v[k+1];
    if(dist>=2.52||upper-y>=1.97*radius||y-upper>1.5*radius)continue;
    const cap=(dist<.80?Math.sqrt(1-dist*dist):.60-4/3*(dist-.8))*radius;
    const gap=center-y-cap;
    const hinge=.128*radius;
    // Push into the body in the contact patch. The displaced volume is
    // returned in a broad elliptical ring, with continuous falloff at its ends.
    const transition=Math.max(0,Math.min(1,.5*(1-(gap-skin)/hinge)));
    const inward=transition>=1?skin-gap:transition**2*hinge;
    const ring=Math.exp(-((dist-1.10)**2)/.39)*smooth(.005,.36,(gap-skin)/radius)*smooth(2.51,1.71,dist);
    const support=smooth(1.95,.49,(upper-y)/radius)*smooth(1.49,.43,(y-upper)/radius);
    if(inward===0&&ring*support<.0000001)continue;
    ids.push(k+1);
    prior.push(v[k+1]);
    direction.push(face*support*ring);
    initial.push(v[k+1]-face*inward);
    maxIn=Math.max(maxIn,inward);
    v[k+1]-=face*inward;
 }
 const compressed=volume(v,body);
 function place(w){
   for(let j=0;j<ids.length;j++)v[ids[j]]=initial[j]+direction[j]*w;
   return volume(v,body);
 }
 const gradient=(place(.001)-compressed)/.001;
 if(Math.abs(gradient)<1e-10)throw Error('На краю фигуры не хватает поверхности для контакта.');
 const restore=(surface-compressed)/gradient;
 const final=place(restore);
 if(!Number.isFinite(restore)||restore<-.00001||Math.abs(restore)>.53*radius)
   throw Error('Для такого надавливания рядом мало свободной поверхности. Сместите шар ближе к центру или уменьшите нажим.');
 const fitted=tangentY(v,body,x,z,face,radius+.00044);
 if(!Number.isFinite(fitted))throw Error('Не удалось установить опору на поверхность.');
 const chord=fitted-center;
 center=fitted;
 let clearance=Infinity,hits=0;
 for(let t=0;t<n;t++){
   const k=t*3;
   const d=Math.hypot(v[k]-x,v[k+1]-face*center,v[k+2]-z)-radius;
   clearance=Math.min(clearance,d);if(d<.003)hits++;
 }
 const offsets=[];
 for(let t=0;t<ids.length;t++){
   const delta=v[ids[t]]-prior[t];
   if(delta)offsets.push((ids[t]-1)/3,delta);
 }
 const result={site,center:[x,face*center,z],radius,chord,travel,maxIn,restore,clearance,hits,affected:ids.length,displaced:surface-compressed,error:final-surface};
 if(!state.dent&&offsets.length&&offsets.every((x,j)=>j%2===0||Math.abs(x)<=.25))
   Object.defineProperty(result,'imprint',{value:()=>({site,count:n,offsets:[...offsets]})});
 return result;
}
