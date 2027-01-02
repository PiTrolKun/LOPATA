import {$,el,div,row,btn,space,select,t,hint,modal,note,img,assetURL} from './ui.mjs';
import {poseFacts} from './pose-facts.mjs';

export const currentVersion=(project,result)=>result.branch===project.branch&&result.revision===project.revision;

// Resolve the selected image on click. Regeneration can replace the active thumbnail in this same dialog.
export function stillTargets(ctx,container,selected,dialog){
 for(const [target,title] of [
   ['editor',t('Открыть в 2D-редакторе','Open in 2D editor')],
   ['simple',t('В простую генерацию','Simple generation')],
   ['assets',t('В мастерскую ассетов','Asset workshop')],
   ['illustrations',t('Иллюстрации для книг и игр…','Book and game illustrations…')]
 ]){
   container.append(btn(title,async()=>{
     const {asset,revision,branch}=selected();
     if(await ctx.request('reference',{asset,revision,branch,target})&&target!=='illustrations')dialog.close()
   }))
 }
}
export function openVersion(ctx,result,openGallery){
 const p=ctx.project;
 const known=result.branch===p.branch?p.history.some(r=>r.id===result.revision):p.branches.some(b=>b.id===result.branch);
 if(!known)return null;
 return btn(t('Открыть версию кадра','Open frame revision'),async()=>{
   if(result.branch!==ctx.project.branch)await ctx.change('switch',result.branch);
   if(result.branch!==ctx.project.branch)return;
   if(result.revision!==ctx.project.revision)await ctx.change('jump',result.revision);
   if(currentVersion(ctx.project,result))openGallery(ctx,result);
 });
}

export function variations(results,one){
 return results.filter(r=>r.revision===one.revision&&r.role===one.role&&r.branch===one.branch&&
   (one.role==='drawing'?
     r.inputs?.contour===one.inputs?.contour&&r.inputs?.portrait===one.inputs?.portrait:
     r.inputs?.source===one.inputs?.source));
}

async function retryPose(ctx,result,first,url){
 if(result.role!=='stylized'||!result.inputs?.contour||!result.inputs.source)return;
 try{
   // The comparison pane may show another variant, whose output size can differ.
   const path=url(result.inputs.source);
   const source=first.getAttribute('src')===path?first:img(path);
   if(!source.complete||!source.naturalWidth)await source.decode();
   return poseFacts(ctx,result,source.naturalWidth,source.naturalHeight);
 }catch{return undefined}
}

export function drawingResults(ctx,one,openGallery,label,editSource,url=assetURL){
 const p=ctx.project,same=currentVersion(p,one),items=variations(p.results,one);
 let index=items.findIndex(i=>i.asset===one.asset);
 const current=()=>items[index];
 const original=one.inputs?.source??one.inputs?.contour;
 const name=i=>t('Вариант ','Variant ')+(i+1);
 const choices={};
 if(original)choices[original]=one.inputs.source?t('Исходный кадр','Original frame'):t('Контур','Outline');
 items.forEach((v,i)=>{choices[v.asset]=name(i)});
 let left=original??items.find(v=>v.asset!==one.asset)?.asset;
 const first=img(''),right=img(''),caption=el('strong'),strip=div('result-strip'),status=hint('');
 status.setAttribute('role','status');
 for(const image of [first,right]){
   image.tabIndex=0;
   image.setAttribute('role','button');
   image.title=t('Увеличить изображение','Enlarge image');
   image.onclick=()=>{
     const large=img(image.src),viewer=el('dialog','result-full',large);
     large.alt=image.alt;
     viewer.onclick=()=>viewer.close();
     viewer.onclose=()=>viewer.remove();
     viewer.setAttribute('aria-label',image.alt);
     document.body.append(viewer);viewer.showModal();
   };
   image.onkeydown=e=>{if(e.code==='Enter'||e.code==='Space'){e.preventDefault();image.click()}};
 }
 const compare=select(choices,left??'',v=>{left=v;draw()},t('Сравнить с','Compare with'));
 const before=div('stack',row(t('Сравнить с','Compare with'),compare),first);
 const preview=div('compare result-images',before,div('stack',row(caption),right));
 const save=btn(t('Сохранить выбранный PNG…','Save selected PNG…'),async()=>{
   const r=current(),number=index;
   if(await ctx.request('export',{revision:r.revision,asset:r.asset}))
     status.textContent=name(number)+t(' сохранён в выбранный файл.',' saved to the chosen file.');
 },'primary');
 const prompt=el('textarea'),drafts=new Map();
 prompt.maxLength=4000;prompt.rows=5;
 prompt.oninput=()=>{drafts.set(current().asset,prompt.value);refreshRetry()};
 const title=t('Запрос для нового варианта','Prompt for the next variant');
 const summary=el('summary'),advice=hint('');
 const details=el('details','',summary,prompt,advice);
 const controls=div('wrap result-actions'),pending=div('result-progress'),secondary=div('wrap');
 const retry=btn(t('Перегенерировать','Regenerate'),regenerate);
 retry.dataset.action='regenerate';save.dataset.action='save';
 const back=btn(t('Все кадры','All frames'),()=>openGallery(ctx));
 const main=div('stack',controls,preview,strip,status,details,secondary);
 const m=modal(label+t(' · Выберите, что сохранить',' · Choose what to save'),main,pending);

 controls.append(back,space());
 if(same)controls.append(retry);
 else {const jump=openVersion(ctx,one,()=>openGallery(ctx,current()));if(jump)controls.append(jump)}
 controls.append(save);
 const source=p.results.find(r=>r.role==='render'&&currentVersion(p,r)&&r.asset===one.inputs?.source);
 if(same&&source&&one.role==='stylized')
   secondary.append(btn(t('Изменить исходники','Change references'),()=>editSource(ctx,source,false)));
 for(const [target,title] of [['professional',t('В профессиональный генератор','Professional generator')],
   ['shorts',t('В шортсы','Shorts')],['song_clip',t('Песня → клип','Song to clip')],['lightpro','lightPRO']]){
   secondary.append(btn(title,async()=>{
     const r=current();
     if(await ctx.request('reference',{asset:r.asset,revision:r.revision,target}))m.close()
   }));
 }
 if(same&&one.role==='drawing')secondary.append(btn(t('Утвердить для гардероба','Approve for wardrobe'),async()=>{
   const {asset,revision,branch}=current();
   if(await ctx.request('wardrobe',{asset,revision,branch})){m.close();note(t('Основа сохранена в 2D','Base saved in 2D'))}
 }));
 stillTargets(ctx,secondary,current,m);
 let available=false;
 function refreshRetry(){
   retry.disabled=!available||!current().inputs||!Object.keys(current().inputs).length||prompt.value.trim().length<4;
 }
 function draw(){
   const r=current();
   before.hidden=!left;
   if(left){
     if(left===r.asset)left=original??items.find(v=>v.asset!==r.asset)?.asset;
     compare.value=left;first.src=url(left);first.alt=choices[left];
     for(const option of compare.options)option.disabled=option.value===r.asset;
   }
   right.src=url(r.asset);right.alt=name(index);
   caption.textContent=name(index)+' / '+items.length;
   prompt.value=drafts.get(r.asset)??r.prompt??'';
   const info=r.poseAdvice;
   const tag=info?.status==='gemma'?t('Ракурс уточнила Gemma','View checked by Gemma'):
     info?.status==='geometry'?t('Ракурс из 3D','View from 3D'):
     info?.status==='unavailable'?t('Gemma недоступна','Gemma unavailable'):
     info?.status==='uncertain'?t('Ракурс не определён','View uncertain'):'';
   summary.textContent=tag?title+' · '+tag:title;
   advice.hidden=!info?.hint;
   advice.textContent=info?.hint?t('К запросу выбранного варианта автоматически добавлено «','Automatically added to the selected variant’s prompt “')+
     info.hint+t('».','”.'):'';
   details.hidden=!same||!r.prompt;
   status.textContent=t('Варианты остаются в черновике. Для отдельного файла выберите, куда сохранить PNG.',
     'Variants stay in the draft. Choose a destination to save a separate PNG.');
   for(const [i,tile] of [...strip.children].entries())tile.setAttribute('aria-pressed',String(i===index));
   refreshRetry();
 }
 function rebuild(){
   strip.replaceChildren();
   items.forEach((r,i)=>{
     const thumb=img(url(r.asset));thumb.loading='lazy';
     const tile=btn(div('stack',thumb,name(i)),()=>{index=i;draw()});
     tile.title=name(i);strip.append(tile)
   });
   draw();
   const tile=strip.children[index];
   strip.scrollLeft=tile.offsetLeft-strip.offsetLeft-strip.clientWidth/2+tile.offsetWidth/2;
 }
 rebuild();
 if(same)ctx.request('artist').then(ready=>{
   available=ready;refreshRetry();
   if(!ready)status.textContent=t('Для повторной отрисовки нужен Realism Engine.','Regeneration requires Realism Engine.');
 });
 function appendResults(results){
   const fresh=variations(results,one).filter(v=>!items.some(prev=>prev.asset===v.asset));
   if(!fresh.length)return false;
   left=current().asset;
   for(const added of fresh){
     items.push(added);choices[added.asset]=name(items.length-1);
     compare.add(new Option(choices[added.asset],added.asset));
   }
   index=items.length-1;details.open=false;rebuild();
   return true;
 }
 strip.addEventListener('restored',()=>appendResults(ctx.project.results));
 async function regenerate(){
   if(retry.disabled||main.inert||!$('busy').hidden)return;
   const r=current(),busy=$('busy'),close=m.querySelector('.heading button');
   main.inert=true;close.disabled=true;m.oncancel=e=>e.preventDefault();
   $('work').textContent=t('Рисуем новый вариант…','Drawing a new variant…');
   pending.append(busy);busy.hidden=false;
   try{
     const facts=await retryPose(ctx,r,first,url);
     if(!currentVersion(ctx.project,r))throw Error(t('Откройте версию исходного кадра.','Open the original frame revision.'));
     const args={revision:r.revision,retry:r.asset,prompt:prompt.value};
     if(facts)args.poseFacts=facts;
     const next=await ctx.request(r.role,args);
     if(!ctx.pending&&ctx.project.sequence===next.sequence)await ctx.replace(next,false);
     else ctx.project.results=next.results;
     if(!appendResults(next.results))status.textContent=t('Получился тот же кадр. Прежние варианты на месте.',
       'Identical frame. Previous variants are still here.');
   }catch(e){status.textContent=e.message+t(' Прежние варианты доступны.',' Previous variants are available.')}
   finally{
     busy.hidden=true;document.body.append(busy);main.inert=false;close.disabled=false;m.oncancel=null;
     retry.focus({preventScroll:true})
   }
 }
}
