import {drawingResults,currentVersion,openVersion,stillTargets} from './drawing-results.mjs';
import {poseFacts} from './pose-facts.mjs';
import {sketchFrame,framePrompt,artistInputs,angleSketches,angleBoard,defaultAppearance} from './frame-sketch.mjs';
import {$,el,div,row,heading,btn,space,select,check,english,t,tr,hint,modal,note,img,assetURL} from './ui.mjs';

const load=async path=>{const i=img(path);await i.decode();return i};
function canvas(w,h){
 const c=el('canvas');c.width=w;c.height=h;return c
}
async function sheet(images,w,h){
 const c=canvas(w*images.length,h),g=c.getContext('2d');
 for(const [i,src] of images.entries())g.drawImage(await load(src),w*i,0,w,h);
 return c.toDataURL()
}
async function selectedPortrait(scene){
 const ref=scene.refs?.find(r=>r.portrait);
 if(!ref)return;
 const src=await load(assetURL(ref.asset)),{x,y,w:width,h:height}=ref.portrait;
 const c=canvas(Math.max(1,Math.round(src.naturalWidth*width)),Math.max(1,Math.round(src.naturalHeight*height)));
 c.getContext('2d').drawImage(src,-src.naturalWidth*x,-src.naturalHeight*y);
 return c.toDataURL()
}
async function materials(ctx){
 const {scene,view,ui}=ctx,copy=structuredClone(scene);
 const o=copy.objects.find(o=>o.id===ui.id);
 if(!o?.params)throw Error(t('Сначала выберите фигуру.','Select a figure first.'));
 copy.objects=[o];o.pose='stand';o.contact='none';o.joints={};o.pins={};o.rotation=[0,0,0];o.position=[0,0,0];o.visible=true;
 const w=544,h=944,three=['front','side','back'],out={};
 try{
   await view.setScene(copy);
   for(const v of three)out[v]=view.capture(v,w,h);
   out.sheet=await sheet(three.map(k=>out[k]),w,h);
   out.contour=await sheet(three.map(k=>view.capture(k,w,h,'outline')),w,h);
   out.portrait=await selectedPortrait(scene)??view.thumbnail('head',512,512);
   return out
 }finally{await view.setScene(scene);ctx.configure()}
}
export async function compare(ctx,revision=ctx.project.history.at(-1).id){
 const {view,scene,project:p}=ctx;
 const previous=await ctx.getScene(revision);
 const camera=view.getCamera(Math.min(1,ctx.prefs.views.length-1));
 const previews=div('compare');
 const draw=async own=>{
   previews.replaceChildren();
   try{
     for(const [label,s] of [[t('Было','Before'),previous],[t('Стало','After'),scene]]){
       await view.setScene(s);
       previews.append(div('stack',label,img(view.capture(own?'camera':camera,500,680))))
     }
   }finally{await view.setScene(scene);ctx.configure()}
 };
 await draw(false);
 modal(p.name,previews,check(t('Своя камера каждого варианта','Use each saved camera'),false,draw))
}
function selected(p){return p.branches.find(b=>b.id===p.branch).name+' · '+p.revision.slice(0,6)}
async function run(ctx,op,args){
 const {revision,branch}=ctx.project;
 $('modal').close();$('work').textContent=t('Подготовка…','Preparing…');$('busy').hidden=false;
 for(const id of ['file','gallery','output'])$(id).disabled=true;
 try{
   const next=await ctx.request(op,{revision,...args});
   const result=next.results.findLast(r=>r.revision===revision&&r.branch===branch&&r.role===op);
   if(!ctx.pending&&next.sequence===ctx.project.sequence)await ctx.replace(next);
   else ctx.project.results=next.results;
   if(result&&currentVersion(ctx.project,result)&&!ctx.pending&&!$('modal').open)gallery(ctx,result);
   else note(t('Готово. Кадр доступен в галерее исходной версии.','Ready. Frame saved in its original revision.'))
 }catch(e){modal(t('Задача остановлена','Task stopped'),el('p','',e.message),btn(t('Вернуться к кадру','Back to frame'),()=>output(ctx)))}
 finally{$('busy').hidden=true;for(const id of ['file','gallery','output'])$(id).disabled=false}
}
function resultLabel(r){
 return tr({render:['Blender','Blender'],drawing:['Карточка','Character sheet'],hybrid:['Правка области','Retouched area'],
   stylized:r.inputs?.contour?['Рисунок по эскизу','From sketch']:['Стилизация','Restyled frame']})[r.role]
}
export function gallery(ctx,one){
 const p=ctx.project;
 if(!one){
   const list=div('wrap');
   for(const r of [...p.results].reverse()){
     const i=img(assetURL(r.asset));i.style.maxWidth='180px';
     list.append(btn(div('stack',i,resultLabel(r),hint((p.branches.find(b=>b.id===r.branch)?.name||'')+' · '+r.revision.slice(0,6))),()=>gallery(ctx,r)))
   }
   modal(t('Кадры и рисунки','Frames and drawings'),list,p.results.length?null:hint(t('Сохранённых кадров пока нет.','No saved frames yet.')));return
 }
 if(one.role!=='render')return drawingResults(ctx,one,gallery,resultLabel(one),retouch);
 const same=currentVersion(p,one);
 const pictures=div('compare',img(assetURL(one.asset)));
 const actions=div('wrap',btn(t('Сохранить PNG…','Save PNG…'),()=>ctx.request('export',{revision:one.revision,asset:one.asset})));
 const handoff=target=>async()=>{
   if(await ctx.request('reference',{asset:one.asset,revision:one.revision,target}))$('modal').close()
 };
 actions.append(btn(t('В профессиональный генератор','Professional generator'),handoff('professional')),btn(t('В шортсы','Shorts'),handoff('shorts')),
   btn(t('Песня → клип','Song to clip'),handoff('song_clip')),btn('lightPRO',handoff('lightpro')));
 if(!same){const jump=openVersion(ctx,one,gallery);if(jump)actions.append(jump)}
 if(same&&one.role==='render'){
   ctx.request('artist').then(ready=>{
     if(ready)actions.append(btn(t('Дорисовать область','Retouch area'),()=>retouch(ctx,one,true)),btn(t('Перерисовать по эскизу','Redraw from sketch'),()=>retouch(ctx,one,false),'primary'))
   })
 }
 const other=div('wrap');
 const dialog=modal(resultLabel(one)+' · '+one.revision.slice(0,6),pictures,actions,other);
 stillTargets(ctx,other,()=>one,dialog)
}
async function card(ctx){
 const p=ctx.project;
 const set=await materials(ctx);
 const ready=await ctx.request('artist');
 const prompt=el('textarea');
 const style=select(tr({photo:['Фотография','Photograph'],anime:['Аниме','Anime'],paint:['Живопись','Painting']}),'photo',build);
 const outfit=el('input');outfit.placeholder=t('Одежда, если нужно','Optional outfit');
 function build(){
   prompt.value='Use the first image as the face and hair reference and the second as a loose shape sketch. Create one adult character sheet with three equally sized columns: full body front, strict side profile and back. The same person, proportions, hair and outfit in every view. Preserve unusual body contours. Include the hands and feet. '+
    ({photo:'Natural studio photograph, relaxed face, neutral daylight, even skin tone with subtle real skin texture, natural joints and fabric. No polygon facets, sculpted ridges or red patches.',anime:'Hand-drawn anime illustration with clean lines.',paint:'Fine art portrait painting with natural colours.'})[style.value]+
    ' Plain neutral background. No text. Outfit: '+(outfit.value.trim()||'simple opaque athletic top and shorts.')
 }
 outfit.oninput=build;build();
 const draw=btn(t('Нарисовать пробу','Draw a sample'),()=>run(ctx,'drawing',{portrait:set.portrait,contour:set.contour,prompt:prompt.value}),'primary');draw.disabled=!ready;
 const refs=div('compare',div('stack',t('Внешность','Identity'),img(set.portrait)),div('stack',t('Контур','Outline'),img(set.contour)));
 refs.querySelectorAll('img').forEach(i=>i.style.maxHeight='30vh');
 modal(selected(p),refs,row(style,outfit),prompt,
  hint(ready?t('Realism Engine использует два изображения — портрет и три контура на одном листе. Наряд можно описать в поле выше.','Realism Engine uses two images — the portrait and one sheet of three outlines. Describe the outfit above.'):t('Для рисунка нужен установленный Realism Engine. Вы можете сохранить виды.','Install Realism Engine to draw. The views can still be saved.')),
  ready?hint(t('Для примерки по образцу сначала утвердите нейтральную карточку. В «Гардеробе» она станет основой, а вторым изображением можно выбрать образец одежды.','To try on a sample, first approve a neutral sheet. Wardrobe uses it as the basis and takes the outfit sample as the second image.')):null,
  row(btn(t('Сохранить комплект','Export set'),()=>ctx.request('export',{revision:p.revision,images:set})),draw))
}
export function output(ctx){
 const p=ctx.project;
 const preview=img('');preview.style.maxHeight='46vh';
 const formats={'768x1024':'768 × 1024','1024x1024':'1024 × 1024','1920x1080':'1920 × 1080','1080x1920':'1080 × 1920','3840x2160':'3840 × 2160'};
 const format=Object.hasOwn(formats,ctx.scene.camera?.format)?ctx.scene.camera.format:'768x1024';
 let [w,h]=format.split('x').map(Number),transparent=false;
 function shot(){preview.src=ctx.view.capture('camera',Math.round(448*w/h),448,'color',transparent)}
 shot();
 const resolution=select(formats,format,v=>{[w,h]=v.split('x').map(Number);shot()});
 const quality=select(tr({4:['Быстро · 4','Draft · 4'],12:['Обычно · 12','Normal · 12'],48:['Детально · 48','Detail · 48']}),'12',()=>{});
 const alpha=check(t('Прозрачный фон','Transparency'),false,x=>{transparent=x;shot()});
 const maps=async()=>{
   const images={};
   for(const k of ['geometry','mask','normals','depth','id','parts'])images[k]=ctx.view.capture('camera',w,h,k==='geometry'?'clay':k,false);
   const pose=ctx.view.pose(w,h);
   await ctx.request('export',{revision:p.revision,images,pose})
 };
 modal(selected(p),preview,hint(t('Предпросмотр из камеры. Свет и материалы в Blender могут отличаться.','Camera preview. Lighting and materials may differ in Blender.')),
 row(resolution,quality,alpha),
 div('wrap',btn(t('Три вида и карточка','Views and card'),()=>card(ctx),'','body'),btn(t('Карты и поза','Maps and pose'),maps),
 btn(t('Статичный GLB','Static GLB'),()=>ctx.request('export',{revision:p.revision,glb:ctx.view.glb({program:'LOPATA',programVersion:ctx.version,scenario:'character_3d/static',exportedUtc:new Date().toISOString(),project:p.id,revision:p.revision})})),
 btn(t('Сохранить просмотр','Save preview'),()=>ctx.request('export',{revision:p.revision,png:ctx.view.capture('camera',w,h,'color',transparent)})),
 btn(t('Сохранить из Blender','Render with Blender'),()=>run(ctx,'render',{frame:{...ctx.view.renderData(w,h,transparent),samples:+quality.value}}),'primary')))
}
async function retouch(ctx,one,masked){
 const source=await load(assetURL(one.asset));
 if(!masked)return redraw(ctx,one,source);
 const original=canvas(source.naturalWidth,source.naturalHeight);
 const paint=canvas(original.width,original.height),area=paint.getContext('2d',{willReadFrequently:true});
 const size=el('input');size.type='range';size.min=4;size.max=200;size.value=40;
 const text=el('textarea');
 text.value=t('Уточнить фактуру ткани и складки одежды, сохранив человека и позу.','Refine fabric texture and folds while preserving the subject and their pose.');
 const preview=original.getContext('2d');
 function show(){
   preview.drawImage(source,0,0);preview.globalAlpha=.6;preview.drawImage(paint,0,0);preview.globalAlpha=1
 }
 show();
 original.className='pic';original.style.touchAction='none';original.style.maxHeight='48vh';original.style.alignSelf='center';
 let last;
 function mark(e){
   const b=original.getBoundingClientRect();
   const x=(e.clientX-b.left)*original.width/b.width,y=(e.clientY-b.top)*original.height/b.height;
   area.globalCompositeOperation=e.shiftKey?'destination-out':'source-over';
   area.lineWidth=+size.value;area.lineCap='round';area.strokeStyle='#00ddff';
   area.beginPath();area.moveTo(...(last||[x-.01,y]));area.lineTo(x,y);area.stroke();last=[x,y];show()
 }
 original.style.cursor='crosshair';
 original.onpointerdown=e=>{original.setPointerCapture(e.pointerId);last=null;mark(e)};
 original.onpointermove=e=>{if(original.hasPointerCapture(e.pointerId)&&e.buttons)mark(e)}
 const action=btn(t('Нарисовать копию','Draw a copy'),()=>{
   if(!area.getImageData(0,0,paint.width,paint.height).data.some((n,i)=>i%4===3&&n>0)){
     $('modal').append(hint(t('Выделите участок кистью.','Paint an area first.')));return
   }
   run(ctx,'hybrid',{asset:one.asset,mask:paint.toDataURL(),prompt:text.value})
 },'primary');
 modal(t('Обработка кадра','Frame processing'),original,
   row(t('Размер кисти','Brush size'),size,btn(t('Очистить','Clear'),()=>{area.clearRect(0,0,paint.width,paint.height);show()})),
   hint(t('Кистью отметьте область. Shift стирает. Модель видит целый кадр. В копию попадает только выделение.','Paint the region, Shift erases. The model sees the full frame. Only painted pixels are applied.')),
   text,hint('Realism Engine · '+original.width+' × '+original.height),action)
}
async function redraw(ctx,one,source){
 const scene=ctx.project.scene;
 const guide=sketchFrame(source).toDataURL();
 const board=angleBoard(await angleSketches(ctx.view,scene));
 if(!currentVersion(ctx.project,one)||!$('modal').open)return;
 const style=el('textarea'),refs=div('compare'),tips=hint(''),drafts=new Map();
 const originals=scene.refs??[];
 let mode,draftKey,withAngles=true;
 const useAngles=check(t('Другие ракурсы для пропорций','Other views for proportions'),withAngles,v=>{withAngles=v;update(mode)});
 const options={'':t('Без исходника','No original')};
 originals.forEach((r,i)=>options[r.asset]=(i+1)+' · '+(r.name||t('Референс','Reference')));
 const picker=select(options,defaultAppearance(scene),()=>update(mode),t('Образ','Appearance'));
 picker.style.maxWidth='min(40vw,25rem)';
 useAngles.style.width='fit-content';
 style.rows=6;
 const appearance=row(t('Образ','Appearance'),picker);
 function update(next){
   if(draftKey)drafts.set(draftKey,style.value);
   const fromSketch=next==='sketch',original=picker.value;
   mode=next;draftKey=fromSketch?mode+original+withAngles:mode;
   useAngles.hidden=!fromSketch;appearance.hidden=!fromSketch||!originals.length;
   refs.replaceChildren();
   const add=(name,url)=>refs.append(div('stack',(refs.childElementCount+1)+' · '+name,img(url)));
   if(fromSketch){
     if(original)add(t('Исходный образ целиком','Full original'),assetURL(original));
     add(t('Нужный кадр','Target view'),guide);
     if(withAngles)add(t('Только пропорции','Proportions only'),board);
   }else add(t('Рендер Blender','Blender render'),source.src);
   refs.querySelectorAll('img').forEach(i=>i.style.maxHeight='33vh');
   tips.textContent=fromSketch?
     (original?t('Образ берём с исходника, позу и пропорции — с эскиза. Мелкие детали могут измениться.','Use the original look with the sketched pose and proportions. Small details can change.'):
       t('Рисуем один кадр по эскизу. Для сохранения образа выберите исходник из референсов.','Draw one frame from the sketch. Choose an original reference to preserve the look.')):
       t('Видны исходные цвета, свет и поверхность манекена.','The original colours, shading and mannequin surface are visible.');
   if(fromSketch)tips.textContent+=' '+t('Если установлена Gemma, она автоматически уточнит ракурс по эскизу.','If installed, Gemma will automatically check the viewpoint in the sketch.');
   style.value=drafts.get(draftKey)??(fromSketch?framePrompt(scene,original,withAngles):
       t('Реалистичная студийная фотография, естественные материалы. Сохранить силуэт, позу, композицию и пропорции.','A natural studio photograph with real materials. Preserve silhouette, pose, proportions and composition.'));
 }
 const method=select(tr({sketch:['По эскизу позы','From pose sketch'],render:['По цветному рендеру','From colour render']}),'sketch',update,t('Основа','Reference'));
 update('sketch');
 const action=btn(t('Нарисовать копию','Draw a copy'),()=>{
   if(!currentVersion(ctx.project,one))return note(t('Откройте версию исходного кадра.','Open the original frame revision.'),true);
   const inputs=mode==='sketch'?artistInputs(false,null,guide,picker.value,withAngles?board:null):{};
   if(inputs.contour)inputs.poseFacts=poseFacts(ctx,one,source.naturalWidth,source.naturalHeight);
   run(ctx,'stylized',{asset:one.asset,prompt:style.value,...inputs})
 },'primary');
 modal(t('Перерисовка кадра','Redraw frame'),div('wrap',method,appearance),useAngles,refs,tips,style,hint('Realism Engine · '+source.naturalWidth+' × '+source.naturalHeight),action)
}
