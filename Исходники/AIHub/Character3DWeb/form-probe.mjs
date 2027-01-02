import {defaultScene,controls} from './canvas/schema.mjs';
import {inspect} from './inspector.mjs';
import {sideValue} from './canvas/shape-controls.mjs';

// Operate the real inspector in the isolated diagnostic WebView. No library,
// personal settings, local storage or bridge calls are needed for this fixture.
export async function probeForm(view,fixture){
 const scene=defaultScene(),obj=scene.objects[0],ui={mode:'basic',region:'tummy',tab:'body'},prefs={favs:[]};
 const root=document.getElementById('inspector');
 let drawn=Promise.resolve();
 const draw=()=>drawn=view.setScene(scene);
 const ctx={view,scene,ui,prefs,config:{},object:()=>obj,startValue:()=>0,configure(){},refresh(){inspect(ctx)},preview:draw,
   edit(){draw();inspect(ctx)}};
 await draw();inspect(ctx);
 const query=selector=>root.querySelector(selector);
 const set=(element,n)=>{element.value=n;element.dispatchEvent(new Event('input'));element.dispatchEvent(new Event('change'))};
 const preset=view.capture('front',180,270);
 const open=obj.clothes.cut==='open';
 obj.clothes.cut='sport';await draw();
 let clothing=open&&preset!==view.capture('front',180,270);
 obj.clothes.cut='open';await draw();
 view.configure({id:obj.id,sculptBare:true});
 // A hidden diagnostic window can suspend animation frames.
 await new Promise(resolve=>{setTimeout(resolve,300);requestAnimationFrame(()=>requestAnimationFrame(resolve))});
 clothing=clothing&&preset===view.capture('front',180,270);
 view.configure({sculptBare:false});
 const initial=view.tape('bellyLoop');
 const scale=()=>query('[type=range][data-param=tummy]');
 set(scale(),fixture.edge);await drawn;
 const extend=+scale().max>fixture.edge&&+scale().min< -fixture.edge;
 const increase=view.tape('bellyLoop')-initial;
 set(scale(),0);await drawn;
 const restore=Math.abs(initial-view.tape('bellyLoop'))<.000001;
 query('[data-section=limbs]').click();
 set(query('[data-side]'),'L');
 const hand=query('[type=number][data-param=handSize]');
 const neutral=view.capture('front',240,360);
 set(hand,fixture.hand);await drawn;
 const sides=sideValue(obj.params,'handSize','L')===fixture.hand&&sideValue(obj.params,'handSize','R')===0&&neutral!==view.capture('front',240,360);
 query('[data-section=soft]').click();
 const softness=!!query('[data-param=transfer]')&&!!query('[data-param=bellyFlex]');
 const total=new Set(controls.map(c=>c.id)).size;
 const passed=total>=fixture.minimum&&extend&&increase>.001&&restore&&sides&&softness&&clothing;
 return {total,extend,increase,restore,sides,softness,clothing,passed};
}
