// Rank the silhouettes by several full-body spans. Shoulder width alone
// cannot distinguish a profile in a bulky coat from a frontal stance.
function evidence({w,h,mask},box){
 const lo=Math.round(box.x*w),hi=Math.min(w,Math.round((box.x+box.w)*w));
 const top=Math.round(box.points.head.y*h),height=Math.round((box.points.feet.y-box.points.head.y)*h);
 if(height<30||box.points.head.origin==='template')return null;
 const row=f=>{
   const y=top+Math.round(height*f);
   let a=hi,b=lo;
   for(let x=lo;x<hi;x++)if(mask[y*w+x]===1){a=Math.min(a,x);b=Math.max(b,x)}
   return {span:Math.max(0,b-a)/height,mid:(b+a)/2/height};
 };
 const widths=[.205,.23,.265,.37,.45,.52,.65,.71,.78].map(f=>row(f).span);
 if(widths.filter(x=>x>.04).length<7||widths.filter(x=>x>.52).length>3)return null;
 const width=widths.reduce((sum,n)=>sum+n,0)/widths.length;
 const foot=[.968,.977,.986].map(f=>row(f)),ankle=row(.911);
 const offset=foot.reduce((s,n)=>s+n.mid-ankle.mid,0)/3;
 const side=offset<-.012?'left':'right';
 return {width,side};
}

// Only called for new frames, never to reinterpret a user-confirmed side.
// The front/back order is a suggestion which the user must review.
export function proposeSides(entries){
 if(entries.length>3)return entries.map(()=>'unknown');
 const evidenceByFrame=entries.map(({data,view})=>evidence(data,view));
 const guesses=evidenceByFrame.map((e,i)=>e&&i===0?'front':'unknown');
 if(entries.length<2||evidenceByFrame.some(v=>!v))return guesses;
 const ranked=evidenceByFrame.map((e,i)=>({...e,i})).sort((a,b)=>a.width-b.width);
 if(ranked[0].width>.85*ranked[1].width){
   // Three near-frontal views (a turned head is common) contain no
   // reliable depth. Keep the middle view only as a visual check.
   return entries.length===3?['front','angle','back']:guesses;
 }
 const side=ranked[0];
 let front=true;
 return guesses.map((_,i)=>{
   if(i===side.i)return side.side;
   if(front){front=false;return 'front'}
   return 'back';
 });
}

export const depthRows=[['shoulderDepth','ribDepth',.215],['hipDepth','pelvisDepth',.504],['waistDepth','waistDepth',.355]];
export const depthPoint=k=>/^(depth|chestDepth|shoulderDepth|hipDepth|waistDepth)/.test(k);
export const segments=[
 ['upperArmSpan','upperArmLength','shoulder','elbow','shoulders','elbow'],
 ['forearmSpan','forearmLength','elbow','hand','elbow','wrist'],
 ['thighSpan','thighLength','hip','knee','hips','knee'],
 ['calfSpan','calfLength','knee','foot','knee','ankle']
];

// Never infer limb lengths from the default guessed joint heights. Only
// manually placed landmarks on a straight limb can supply vertical spans.
export function jointRatios(points,full){
 const values={};
 for(const [key,,,,a,b] of segments){
   const samples=[];
   for(const side of ['A','B']){
     const from=points[a+side],to=points[b+side];
     if(!from||!to||from.hidden||to.hidden||to.origin!=='manual')continue;
     if(from.origin!=='manual'&&!['shoulders','hips'].includes(a))continue;
     const span=(to.y-from.y)/full;
     if(span>.05&&span<.42)samples.push(span);
   }
   if(samples.length)values[key]=samples.reduce((s,n)=>s+n)/samples.length;
 }
 return values;
}

export function fitMeasures(view,actor){
 const m={...view.measure(actor.id)},points=view.jointPositions?.(actor.id);
 for(const [key] of depthRows){
   const value=view.tape?.(key,actor.id);
   if(Number.isFinite(value))m[key]=value;
 }
 if(points)for(const [key,,a,b] of segments){
   const spans=['L','R'].map(s=>points[a+s]?.[2]-points[b+s]?.[2]);
   if(spans.every(Number.isFinite))m[key]=(spans[0]+spans[1])*.5*actor.scale[2];
 }
 return m;
}
