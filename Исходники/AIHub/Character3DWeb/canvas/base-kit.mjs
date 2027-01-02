import {panels,field} from './tailor.mjs';
import {smooth} from './posture.mjs';

// Cut the two pieces on the neutral template. All inserted seam vertices
// follow the same interpolation as the skin, including asymmetric edits.
export function openKit(b,kind){
 const key=kind==='male'?'briefs':'twoPiece';
 if(b[key])return b[key];
 const slots=[...b.raw.slots,'pants','zip','panelSoft','shoe'];
 const layers=['binding','cloth','pants','base'].map(name=>field(name,slots));
 const [edge,top,bottom,skin]=layers;
 for(let i=0;i<b.n;i++){
   const r=b.f.r[i],x=Math.abs(b.a.base[3*i]),y=b.a.base[3*i+1];
   const front=smooth(-y,-.015,.05),limb=(b.f.limb[i]-.43)*100;
   const neck=286-53*front+front*(16*Math.cos(35*x)+19*smooth(x,.085,.134));
   const strap=Math.max(175-r,r-296,Math.abs(x-.086)*600-5);
   const upper=Math.min(strap,Math.max(neck-r,r-319));
   top[i]=kind==='male'?100:Math.max(limb,upper);
   const waist=(kind==='male'?446:466)+10*front-27*smooth(x,.025,.166);
   const hem=kind==='male'?563-17*smooth(x,.07,.17):
     548-((front*66+12)*smooth(x,.02,.169)+10*smooth(x,.115,.19));
   bottom[i]=Math.max(waist-r,r-hem,limb);
   edge[i]=Math.max(limb,Math.min(Math.max(Math.abs(r-waist)-2.4,r-hem),
      kind==='male'?100:Math.abs(r-319)-2.4));
   skin[i]=-1;
 }
 return b[key]=panels(b,layers,slots)
}
