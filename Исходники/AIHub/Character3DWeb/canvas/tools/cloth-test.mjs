// With the pinned web dependencies installed, run node canvas/tools/cloth-test.mjs.
import {actor,loadBody,applyTransform,disposeObject} from '../actors.mjs';
import {makeObject} from '../schema.mjs';
import {strict as assert} from 'node:assert';
import {Group} from 'three';
import {skirt} from '../skirt.mjs';
import {shape} from '../posture.mjs';
const b=await loadBody();
for(const kind of ['female','male'])for(const pose of ['stand','sit','hands','raised','lean','reach','step']){
 const o=makeObject(kind,'skirt');o.pose=pose;
 const result=shape(b,o),base=result.v.slice();
 const settings={skirt:{visible:true,length:0}};
 const short=skirt(b,result,o,settings);
 settings.skirt.length=1;
 const long=skirt(b,result,o,settings);
 assert.deepEqual(result.v,base);
 assert.deepEqual(long.positions,skirt(b,result,o,settings).positions);
 assert(long.positions.every(Number.isFinite));
 const mean=(v,start,q)=>{let sum=0;for(let i=0;i<64;i++)sum+=v[start+i*3+q];return sum/64};
 const q=pose==='sit'?1:2;
 const delta=mean(short.positions,short.positions.length-192,q)-mean(long.positions,long.positions.length-192,q);
 assert(pose==='hands'?delta<-.10:delta>.10);
 assert.deepEqual(short.positions.slice(0,192),long.positions.slice(0,192));
 console.log(JSON.stringify({kind,pose,hemChangeMm:Math.round(delta*1000)}));
}
function model(o){
 const g=new Group();
 actor(b,o,g);applyTransform(g,o);
 const mesh=g.getObjectByName('jacket');
 const positions=mesh.geometry.attributes.position.array.slice(),body=g.userData.result.v.slice();
 const fabric=g.userData.fabric, ids=Array.from(new Set(mesh.geometry.index.array));
 disposeObject(g);
 return {fabric,positions,body,ids};
}
function delta(a,z){
 let d=0,x=0,y=0,h=0;
 for(const i of a.ids) {
   const k=i*3;
   const [u,v,w]=a.positions.slice(k,k+3).map((q,j)=>z.positions[j+k]-q);
   d+=Math.hypot(u,v,w);
   x+=u;y+=v;h+=w;
 }
 return [d,x,y,h].map(n=>Math.round(n*1e6/a.ids.length)/1000);
}
for (const pose of ['stand','reach','hands','raised','sit','lean','step']) {
 const o=makeObject('female','sample');o.clothes.jacket=true;o.pose=pose;
 const f=o.clothes.fabric={mode:'off',shortenL:.5};
 const orig=model(o);
 f.mode='live';
 const live=model(o);
 const start=performance.now();
 f.save=await live.fabric.bake();
 const elapsedMs=Math.round(performance.now()-start);
 f.mode='fixed';
 const fixed=model(o);
 const again=model(JSON.parse(JSON.stringify(o)));
 assert.equal(fixed.fabric.valid,true);
 assert.deepEqual(again.positions,fixed.positions);
 assert.deepEqual(orig.body,again.body);
 assert.notDeepEqual(orig.positions,again.positions);
 const metrics=delta(orig,fixed);
 assert(metrics[3]<-.01);
 console.log(JSON.stringify({pose,verts:live.fabric.count,bytes:JSON.stringify(f.save).length,elapsedMs,live:delta(orig,live),fixed:metrics}));
 f.direction='up';
 const stale=model(o);
 assert(stale.fabric.stale);
 assert.deepEqual(stale.positions,orig.positions);
 f.save=await stale.fabric.bake();
 const reverse=model(o);
 assert(delta(orig,reverse)[3]>.01);
 f.creaseL=.55;
 const manual=model(o);
 assert.notDeepEqual(reverse.positions,manual.positions);
 assert.equal(manual.fabric.valid,true);
 const stop=new AbortController();
 await assert.rejects(manual.fabric.bake(stop.signal,()=>stop.abort()),{name:'AbortError'});
 f.creaseL=0;
 f.direction='down';
 f.mode='live';
 o.gravity=false;
 const free=model(o);
 f.mode='off';
 const base=model(o);
 assert.deepEqual(base.positions,free.positions);
}
for(const pose of ['stand','reach','hands','raised','sit','lean','step']) {
 const o=makeObject('male','extra');o.clothes.jacket=true;o.pose=pose;
 o.rotation=[0,180,0];
 o.clothes.drape=1;o.clothes.fit=0;
 o.params.tummy=2.1;o.params.arm=1.2;
 const f=o.clothes.fabric={mode:'off',friction:.2,shortenR:.75};
 const base=model(o);
 f.save=await base.fabric.bake();
 f.mode='fixed';
 const fixed=model(o);
 assert(delta(base,fixed)[3]>0);
 const again=await fixed.fabric.bake();
 assert.deepEqual(again,f.save);
 o.clothes.jacketColor='#881122';
 assert(model(o).fabric.valid);
 o.params.arm=1.5;
 assert(model(o).fabric.stale);
 o.params.arm=1.2;
 f.friction=.98;
 f.save=await fixed.fabric.bake();
 const sticky=model(o);
 assert(sticky.fabric.stale);
 f.save=await sticky.fabric.bake();
 const draped=model(o);
 assert(delta(base,draped)[3]<delta(base,fixed)[3]);
 f.save.chunks[0]='Corrupt!';
 assert(model(o).fabric.stale);
 console.log(JSON.stringify({pose,extra:true,delta:delta(base,fixed),sticky:delta(base,draped)}));
}
