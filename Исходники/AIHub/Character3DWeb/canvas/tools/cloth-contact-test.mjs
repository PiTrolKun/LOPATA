// Run from the web workspace with the pinned Three.js dependency. CPU only.
import {Group,Vector3} from 'three';
import {strict as assert} from 'node:assert';
import {actor,applyTransform,loadBody,disposeObject} from '../actors.mjs';
import {makeObject} from '../schema.mjs';
import {prop} from '../props.mjs';
import {supports,sweep} from '../contactScene.mjs';
const b=await loadBody();
const make=(o,others=[])=>{
 const g=new Group(),groups=new Map([[o.id,g]]),scene={objects:[o,...others]};
 applyTransform(g,o);
 for(const other of others){
   const geo=new Group();
   prop(geo,other);
   applyTransform(geo,other);
   groups.set(other.id,geo);
 }
 actor(b,o,g,undefined,supports(scene,groups));
 const positions=name=>g.getObjectByName(name)?.geometry.attributes.position.array.slice();
 const {result,fabric,imprint}=g.userData;
 return {g,groups,scene,jacket:positions('jacket'),skirt:positions('skirt'),body:result.v.slice(),fabric,imprint,
   close:()=>groups.forEach(disposeObject)};
};
const maxDelta=(a,b)=>a.reduce((m,p,i)=>Math.max(m,Math.abs(p-b[i])),0);

// One pressure source must support hiding independently of its deformation,
// unloading, deletion and exact persistence in a later revision.
for(const site of ['abdomen','seatL','seatR','thighL','thighR']){
 const o=makeObject('female','hero'),base=make(o);
 o.contact=site;
 const pressed=make(o);
 assert(pressed.g.getObjectByName('support'));
 const depth=maxDelta(pressed.body,base.body);
 assert(depth>.002);
 o.hideProbe=true;
 const hidden=make(o);
 assert(!hidden.g.getObjectByName('support'));
 assert.deepEqual(hidden.body,pressed.body);
 o.pressureOff=true;
 const unloaded=make(o);
 assert.deepEqual(unloaded.body,base.body);
 o.contact='none';o.hideProbe=false;
 const removed=make(o);
 assert.deepEqual(removed.body,base.body);
 o.dent=JSON.parse(JSON.stringify(pressed.imprint()));
 const frozen=make(o);
 assert.deepEqual(frozen.body,pressed.body);
 assert(!frozen.g.getObjectByName('support'));
 const old=o.dent.offsets[1];
 o.dent.offsets[1]=Infinity;
 assert.throws(()=>make(o),/Pressure offset/);
 o.dent.offsets[1]=old;
 console.log(JSON.stringify({site,depthMm:depth*1000,frozenVertices:o.dent.offsets.length/2}));
 for(const m of [base,pressed,hidden,unloaded,removed,frozen])m.close();
}

for(const pose of ['stand','sit','hands','lean']){
 const o=makeObject('female','hero');
 o.pose=pose;o.gravity=false;
 const g=o.clothes;
 g.jacket=true;g.skirt={visible:true,layer:'under',fabric:{mode:'off'}};
 g.fabric={mode:'off'};
 const base=make(o),f=g.skirt.fabric;
 f.mode='live';
 const free=make(o);
 assert.deepEqual(free.skirt,base.skirt);
 f.gravity=true;
 const live=make(o);
 assert(live.fabric.skirt.deltaZ<0);
 f.save=await live.fabric.skirt.bake();
 f.mode='fixed';
 const fixed=make(o),copy=make(JSON.parse(JSON.stringify(o)));
 assert(fixed.fabric.skirt.valid);
 assert.deepEqual(fixed.skirt,copy.skirt);
 assert.deepEqual(fixed.body,base.body);
 assert.deepEqual(fixed.jacket,base.jacket);
 assert.deepEqual(fixed.skirt.slice(0,192),base.skirt.slice(0,192));
 assert.notDeepEqual(fixed.skirt,base.skirt);
 const control=new AbortController();
 await assert.rejects(fixed.fabric.skirt.bake(control.signal,()=>control.abort()),{name:'AbortError'});
 f.creaseL=.65;
 const edited=make(o);
 assert(edited.fabric.skirt.valid);
 assert.notDeepEqual(edited.skirt,copy.skirt);
 f.creaseL=0;f.direction='up';
 const stale=make(o);
 assert(stale.fabric.skirt.stale);
 assert.deepEqual(stale.skirt,base.skirt);
 f.save=await stale.fabric.skirt.bake();
 const reverse=make(o);
 assert(reverse.fabric.skirt.deltaZ>0);
 g.skirt.layer='over';
 const changed=make(o);
 assert(changed.fabric.skirt.stale);
 assert.notDeepEqual(base.skirt,changed.skirt);
 console.log(JSON.stringify({pose,skirtVertices:fixed.fabric.skirt.count,deltaMm:1000*fixed.fabric.skirt.deltaZ,
   reverseMm:1000*reverse.fabric.skirt.deltaZ}));
 for(const m of [base,free,live,fixed,copy,edited,stale,reverse,changed])m.close();
}

const o=makeObject('female','hero');
o.gravity=false;
o.clothes.cut='sport';o.clothes.jacket=true;o.clothes.fabric={mode:'off'};
const base=make(o);
o.clothes.topSleeve=.8;o.clothes.trouserLength=.2;
const changed=make(o);
assert.deepEqual(changed.body,base.body);
assert.notDeepEqual(changed.g.userData.skin.geometry.index.array,base.g.userData.skin.geometry.index.array);
const mark=changed.fabric.width;
o.clothes.keepWidth=mark;
o.params.tummy=1.6;
const wider=make(o);
assert.notDeepEqual(wider.fabric.width,mark);
o.params.tummy=0;delete o.clothes.keepWidth;
delete o.clothes.topSleeve;delete o.clothes.trouserLength;
o.clothes.fabric.hemL=.8;
const hem=make(o);
assert.deepEqual(hem.body,base.body);
assert.notDeepEqual(hem.jacket,base.jacket);
o.clothes.fabric.hemL=0;
const yFront=Math.min(...Array.from(base.g.getObjectByName('jacket').geometry.index.array,i=>base.jacket[i*3+1]));
const block=makeObject('wall','block');
block.position=[0,yFront-.045+.003,0];
const touch=make(o,[block]);
assert(touch.fabric.contact.corrected>0);
assert.equal(touch.fabric.contact.blocked,0);
assert.deepEqual(touch.body,base.body);
assert.notDeepEqual(touch.jacket,base.jacket);
for(const i of touch.g.getObjectByName('jacket').geometry.index.array)
 assert(touch.jacket[i*3+1]>yFront+.00298);
block.visible=false;block.keepContact=true;
const hidden=make(o,[block]);
assert.deepEqual(hidden.jacket,touch.jacket);
block.solid=false;
const disabled=make(o,[block]);
assert.deepEqual(disabled.jacket,base.jacket);
block.visible=true;block.solid=true;block.position=[0,-.7,0];
const wallScene=make(o,[block]);
const slide=sweep(wallScene.scene,wallScene.groups,o.id)(new Vector3(.35,-1,0));
assert(slide.y>-.6&&slide.y<-.3&&Math.abs(slide.x-.35)<1e-6&&slide.z===0);
const mirror=sweep(wallScene.scene,wallScene.groups,block.id)(new Vector3(.35,1,0));
assert(Math.abs(mirror.y+slide.y)<1e-6);
const farther=makeObject('wall','other');
farther.position=[0,-.96,0];
o.ignoreSupport=block.id;
const pair=make(o,[block,farther]);
const partial=sweep(pair.scene,pair.groups,o.id)(new Vector3(.35,-1,0));
assert(Math.abs(partial.y-slide.y+.26)<1e-5);
console.log(JSON.stringify({clothContacts:touch.fabric.contact.corrected,slide:slide.toArray(),exceptOne:partial.toArray()}));
for(const m of [base,changed,wider,hem,touch,hidden,disabled,wallScene,pair])m.close();
