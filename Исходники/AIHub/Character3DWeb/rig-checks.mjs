import {btn,el,row,hint,t,select,modal,img,div} from './ui.mjs';

export function verifyMesh(ctx,id){
 const original=ctx.scene,trial=structuredClone(original);
 trial.objects.find(o=>o.id===id).inspectTopology=true;
 const status=div('stack',hint(t('Проверка…','Checking…'))),m=modal(t('Проверка сетки','Mesh inspection'),status);
 m.onclose=()=>ctx.view.setScene(ctx.scene);
 ctx.action(async()=>{
   await ctx.view.setScene(trial);
   if(!m.open||!status.isConnected)return;
   const data=ctx.view.rigInfo(id);
   status.replaceChildren(hint(t('Геометрия проверяется отдельно для каждой части. Совпадающие координаты возможны на швах материалов.',
     'Each part is checked independently. Material seams can have coincident vertices.')));
   for(const p of data.parts){
     status.append(el('strong','',(p.id+1)+' · '+p.name));
     for(const [label,s] of [[t('Исходная сетка','Rest mesh'),p.audit],[t('После сгиба','After posing'),p.posed]]){
       if(!s)continue;
       const detail=[
         s.closed?t('замкнута','closed'):t('открытых рёбер ','open edges ')+s.open,
         t('дублей вершин ','duplicate vertices ')+s.duplicates,
         t('неверных стыков граней ','winding conflicts ')+s.orientation,
         t('вырожденных граней ','degenerate faces ')+s.degenerate,
         t('особых рёбер ','non-manifold edges ')+s.nonmanifold,
         s.crossings==null?t('пересечения не проверены из-за сложности','too complex to check intersections'):
           t('самопересечений ','self-intersections ')+s.crossings
       ];
       if(s.inverted)detail.push(t('нулевой объём или развёрнутые грани','zero volume or reversed normals'));
       status.append(hint(label+' · '+detail.join(' · ')));
     }
   }
 })
}
export function seamButton(ctx,obj,part,parts){
 const options=parts.filter(p=>p.id!==part.id&&!p.seam);
 if(part.seam||!options.length)return null;
 return btn(t('Стыковать части…','Join parts…'),()=>{
   const mate=select(Object.fromEntries(options.map(p=>[p.id,(p.id+1)+' · '+p.name])),options[0].id,()=>reset(),t('Второй край','Second boundary'));
   const status=hint(''),images=div('compare');
   const original=structuredClone(ctx.scene),revision=ctx.project.revision,label=t('Стыковка частей','Join parts');
   let accepted=false,proposed=null;
   const apply=btn(t('Объединить','Join'),()=>{
     if(!proposed||ctx.pending||ctx.project.revision!==revision)return;
     accepted=true;m.close();ctx.change('edit',label,proposed)
   },'primary');
   const show=btn(t('Проверить и сравнить','Check and compare'),()=>ctx.action(preview));
   const m=modal(label,hint(t('Совместимы совпадающие открытые края, вместе образующие замкнутый объём. Цвета областей сохранятся. Сначала проверьте сгиб.',
     'Matching boundaries must form a closed volume. Region colours are preserved. Test the bend first.')),
     row(part.name,' + ',mate),images,status,row(show,apply));
   m.onclose=()=>{if(!accepted)ctx.view.setScene(ctx.scene)};
   function reset(){
     apply.disabled=true;proposed=null;status.textContent='';images.replaceChildren();
   }
   reset();
   async function preview(){
     show.disabled=mate.disabled=true;reset();
     try{
       const a=part.id,b=+mate.value,scene=structuredClone(original);
       const actor=scene.objects.find(o=>o.id===obj.id),rig=actor.rig;
       if(rig.parts[a]!==rig.parts[b])throw Error(t('Сначала задайте одинаковую привязку обеим частям.','Use matching bindings for both parts first.'));
       if(scene.objects.some(o=>Object.values(o.pins??{}).some(p=>p?.target===actor.id)))
         throw Error(t('Перед изменением сетки снимите крепления к ней.','Release surface pins before changing this mesh.'));
       (rig.joins??=[]).push([a,b]);
       delete rig.parts[b];
       for(const s of rig.strokes)if(s.part===b)s.part=a;
       const view=ctx.view,capture=()=>img(view.capture('threeQuarter',312,318,'color',true));
       const before=capture();
       await view.setScene({...scene,objects:scene.objects.map(o=>o.id===obj.id?{...o,inspectTopology:true}:o)});
       if(!m.open||!images.isConnected)return;
       const result=view.rigInfo(obj.id),detail=result.parts.find(p=>p.id===a),check=detail.posed;
       const after=capture();
       images.append(div('stack',t('До','Before'),before),div('stack',t('После','After'),after));
       if(!check?.closed||check.crossings!==0||check.inverted||check.duplicates||result.diagnostics.unbound||detail.foreign)
         throw Error(t('Не подтверждена целостность после сгиба. Проверьте сетку и веса. Исходные части не изменены.',
            'Could not verify the posed volume. Check the mesh and weights. Original parts are unchanged.'));
       status.textContent=t('Совпавших вершин · ','Matched vertices · ')+detail.seam+t(' · Области сохранены',' · Regions preserved');
       proposed=scene;apply.disabled=false;
     }catch(error){status.textContent=error.message}
     finally{
       if(m.open&&images.isConnected)await ctx.view.setScene(original);
       show.disabled=mate.disabled=false
     }
   }
 })
}
