import {smooth,clamp} from './posture.mjs';

// Split triangles at continuous garment boundaries in the rest pose. Each
// intersection has a stable interpolation rule, shared by neighbouring faces.
// A fitted seam can therefore follow a bend without changing the editable mesh.
export function panels(b,fields,slots,outer=false){
 const extra=[],edges=new Map(),parts=slots.map(()=>[]);
 const n=b.N, last=fields.length-1;
 function crossing(x,y,level){
   const u=Math.min(x,y),v=Math.max(x,y);
   const id=(u*250000+v)*24+level;
   if(edges.has(id))return edges.get(id);
   const f=fields[level];
   const q=f[u]/(f[u]-f[v]);
   const j=n+extra.length;
   edges.set(id,j);extra.push([u,v,q]);
   for(let h=level+1;h<=last;h++){
     const a=fields[h];
     a[j]=a[u]+q*(a[v]-a[u]);
   }
   return j;
 }
 function cap(index,ids){
   if(index<0)return;
   for(let j=2;j<ids.length;j++)parts[index].push(ids[0],ids[j-1],ids[j]);
 }
 function cut(level,ids){
   while(level<=last){
     const f=fields[level];
     let num=0;
     for(const i of ids)if(f[i]<0)num++;
     if(!num){level++;continue}
     if(num===ids.length){cap(fields[level].slot,ids);return}
     const taken=[],remain=[];
     let prev=ids[ids.length-1];
     for(const cur of ids){
       if((f[cur]<0)!==(f[prev]<0)){
         const e=crossing(prev,cur,level);
         taken.push(e);remain.push(e);
       }
       (f[cur]<0?taken:remain).push(cur);
       prev=cur;
     }
     cap(fields[level].slot,taken);
     ids=remain;
     level++;
   }
   cap(outer?0:-1,ids);
 }
 const {tri,material}=b.a;
 for(let j=0;j<tri.length;j+=3){
   const x=tri[j],y=tri[j+1],z=tri[j+2];
   if(x>=b.n||material[j/3]===1){
     if(!outer)parts[material[j/3]].push(x,y,z);
   }else cut(0,[x,y,z]);
 }
 function fit(base){
   const v=new Float32Array(base.length+3*extra.length);
   v.set(base);
   for(let i=0;i<extra.length;i++){
     const [a,c,k]=extra[i];
     for(let q=0;q<3;q++)v[(n+i)*3+q]=v[3*a+q]+k*(v[3*c+q]-v[3*a+q]);
   }
   return v;
 }
 const source=new Uint32Array(n+extra.length);
 for(let i=0;i<n;i++)source[i]=i;
 for(let j=0;j<extra.length;j++){
    const [a,c,q]=extra[j];
    source[n+j]=source[q<.5?a:c];
 }
 return {slots,buckets:parts,fit,source};
}
export function field(name,slots){const row=[];row.slot=name?slots.indexOf(name):-1;return row}
export function uniform(b,gar={}){
 const top=clamp(gar.topSleeve??0,0,1),bottom=clamp(gar.trouserLength??1,0,1);
 const key=[top,bottom].join('/');
 if(b.topology?.cut===key)return b.topology;
 const slots=[...b.raw.slots,'pants','zip','panelSoft','shoe'];
 const fields=['base','shoe','base','zip','binding','panelSoft','pants','cloth'].map(k=>field(k,slots));
 const [skin,shoes,leg,zipper,bands,sides,pants,shirt]=fields;
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i],arm=b.f.limb[i];
   const x=Math.abs(b.a.base[3*i]),y=b.a.base[3*i+1];
   const scl=Math.hypot(x/.077,(y+.04)/.085);
   const collar=Math.max(r-205,Math.min(r-169,30*(scl-.73)));
   const cuff=250-6*smooth(x,.155,.235)+202*top;
   const ankle=572+365*bottom;
   const hem=422+11*Math.cos(12*x);
   const shoulder=smooth(r,182,214)*smooth(r,336,263);
   skin[i]=Math.min(collar,Math.max(cuff-r,(.48-arm)*60));
   shoes[i]=937-r;
   leg[i]=Math.max(ankle-r,(arm-.45)*60);
   zipper[i]=Math.max(x*650-1.6,(y+.042)*150,166-r,r-327);
   bands[i]=Math.min(collar-3,Math.max(cuff-r-5,(.47-arm)*60),Math.abs(r-hem)-3,Math.abs(ankle-3-r)-3);
   sides[i]=Math.min(
     Math.max(.108+shoulder*.013-x,y+.061,-y-.127,(arm-.38)*.06,.22-r*.001,r*.001-.415),
     Math.max(.083-x,(arm-.45)*.13,Math.abs(y+.041)-.034,.456-r*.001,r*.001-.932));
   pants[i]=hem-r;
   shirt[i]=-1;
 }
 b.topology=panels(b,fields,slots);
 b.topology.cut=key;
 return b.topology;
}
export function jacket(b,gar,{shortenL=0,shortenR=0,hemL=0,hemR=0}={},pose){
 // In a sitting pose the front of the skirt rests against the waist.
 // Lift the outer hem to the waistband without changing the saved cut.
 const seated=pose==='sit'&&gar.skirt?.visible;
 const shift=seated?8:37;
 const hemBase=(seated?405:470)+(gar.pinned?0:clamp(gar.slide,-1,1)*shift),length=245*clamp(gar.sleeve,0,1);
 const side=gar.patch==='left'?1:gar.patch==='right'?-1:0;
 let signature=[hemBase,length,side,shortenL,shortenR].join('/');
 if(!gar.pinned&&(hemL||hemR))signature+='/'+hemL+'/'+hemR;
 if(b.jacket?.signature===signature)return b.jacket;
 const slots=['jacket','trim','badge','zip'];
 const fields=[null,'trim','badge','zip'].map(k=>field(k,slots));
 const [outside,cuff,patch,zip]=fields;
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i],x=b.a.base[3*i],y=b.a.base[3*i+1];
   const arm=b.f.limb[i],sleeve=217+length*(1-(x>0?shortenL:shortenR));
   const across=smooth(x,-.11,.11);
   const hem=hemBase-(gar.pinned?0:shift*(hemL*across+hemR*(1-across)));
   const collar=Math.max(r-205,Math.min(r-167,35*(Math.hypot(x/.072,(y+.034)/.076)-.87)));
   outside[i]=Math.min(collar,Math.max(sleeve-r,(.45-arm)*60),Math.max(hem-r,(arm-.45)*60));
   cuff[i]=Math.min(collar-7,Math.max(sleeve-r-11,(.45-arm)*60),Math.max(hem-r-11,(arm-.45)*60));
   patch[i]=side?Math.max(Math.hypot(x-side*.074,(r-247)*.0017)-.022,y+.069):1;
   zip[i]=Math.max((Math.abs(x)-.005)*400,(y+.03)*100);
 }
 const result=panels(b,fields,slots,true);
 result.signature=signature;
 return b.jacket=result;
}
