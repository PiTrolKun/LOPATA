export const $=id=>document.getElementById(id);
export let english=false;
export function language(isEn){english=!!isEn;document.documentElement.lang=isEn?'en':'ru'}
export const t=(ru,en)=>english?en:ru;
export function el(tag,cls='',...children){
 const node=document.createElement(tag);node.className=cls;
 node.append(...children.filter(c=>c!=null));return node
}
export const div=(cls,...kids)=>el('div',cls,...kids);
export const space=()=>div('space');
export const row=(...kids)=>div('row',...kids);
export const hint=text=>el('small','muted',text);
export const heading=(name,...buttons)=>div('heading',el('span','clip',name),space(),...buttons);
export function img(src){const i=el('img','pic');i.src=src;i.draggable=false;return i}
const paths={
 body:'M4 21v-4a8 7 0 0 1 16 0v4M16 5a4 4 0 1 1-8 0 4 4 0 1 1 8 0',
 face:'M3 11C3-2 21-2 21 11Q20 21 12 22Q4 21 3 11M8 10h1m6 0h1m-7 5q3 3 6 0',
 pose:'M10 4a2 2 0 1 0 4 0 2 2 0 1 0-4 0M3 12l4-5 5 2 5 1 4-4M12 9l-2 6-5 7m5-7 7 1-1 6',
 clothes:'M8 3Q12 9 16 3L23 7 20 12 17 10 17 21 7 21 7 10 4 12 1 7Z',
 camera:'M2 7h5l2-3h6l2 3h5v13H2ZM16 13a4 4 0 1 1-8 0 4 4 0 1 1 8 0',
 light:'M17 12a5 5 0 1 1-10 0 5 5 0 1 1 10 0M12 1v3m0 16v3M1 12h3m16 0h3M4 4l2 2m12 12 2 2M4 20l2-2M18 6l2-2',
 select:'M3 2l16 10-7 1 4 7-3 2-4-8-5 5Z',move:'M2 12h20m-4-4 4 4-4 4M6 8l-4 4 4 4M12 2v20M8 6l4-4 4 4M8 18l4 4 4-4',
 rotate:'M4 8a9 9 0 1 1 1 10M4 2v7h7',scale:'M3 3h18v18H3zM7 17 17 7m-6 0h6v6',
 sculpt:'M8 15C13 6 19 1 21 3S18 12 11 17ZM8 15Q4 14 2 22Q12 22 11 17',
 pan:'M7 12V5a1.5 1.5 0 0 1 3 0v6-8a1.5 1.5 0 0 1 3 0v8-6a1.5 1.5 0 0 1 3 0v7-4a1.5 1.5 0 0 1 3 0v9q-3 9-11 3L2 12q0-3 5 0',
 undo:'M9 4 3 10l6 6M4 10h11a5 5 0 0 1 0 10h-3',redo:'M15 4l6 6-6 6M20 10H9a5 5 0 0 0 0 10h3',
 plus:'M3 12h18M12 3v18',close:'M5 5l14 14M19 5 5 19',eye:'M1 12Q12-4 23 12 12 28 1 12ZM15 12a3 3 0 1 1-6 0 3 3 0 1 1 6 0',hide:'M2 2l20 20M3 10l-2 2q6 8 13 6M8 6q8-2 15 6l-3 3',
 star:'m12 2 3 7 7 1-5 5 1 7-6-4-6 4 1-7-5-5 7-1Z',lock:'M5 10h14v11H5zM8 10V6a4 4 0 0 1 8 0v4M12 14v3',unlock:'M5 10h14v11H5zM8 10V6a4 4 0 0 1 8 0',
 scene:'m12 2 10 5v10l-10 5-10-5V7ZM2 7l10 5 10-5M12 12v10',photo:'M2 3h20v18H2zM2 17l6-6 4 4 4-5 6 7M15 7h1',
 folder:'M2 6h8l2 2h10l-2 12H3ZM2 8V4h7l2 2',down:'m6 9 6 6 6-6',grid:'M3 3h18v18H3ZM9 3v18M15 3v18M3 9h18M3 15h18',
 boxSelect:'M3 9V3h6m6 0h6v6M3 15v6h6m6 0h6v-6',compare:'M3 4h18v16H3ZM12 1v22',orbit:'M22 12a10 5 0 1 1-20 0 10 5 0 1 1 20 0M12 2a5 10 0 1 1 0 20 5 10 0 1 1 0-20'
};
export function icon(name){
 const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');
 svg.setAttribute('viewBox','0 0 24 24');p.setAttribute('d',paths[name]||paths.scene);svg.append(p);return svg
}
export function btn(label,run,cls='',symbol){
 const b=el('button',cls,symbol?icon(symbol):null,label);b.type='button';b.onclick=run;return b
}
export function tool(symbol,title,run,on=false){
 const b=btn('',run,'icon'+(on?' active':''),symbol);b.title=title;b.setAttribute('aria-label',title);return b
}
export function select(options,value,action,label=''){
 const s=el('select');s.setAttribute('aria-label',label);
 for(const [k,v] of Object.entries(options))s.add(new Option(v,k));
 s.value=value;s.onchange=()=>action(s.value);return s
}
export function check(name,value,fn){
 const input=el('input');input.type='checkbox';input.checked=value;input.onchange=()=>fn(input.checked);
 return el('label','row',name,space(),input)
}
export function note(text,error=false){$('message').textContent=text;$('message').title=text;$('message').className=error?'err':''}
export function modal(name,...children){
 const m=$('modal');m.onclose=null;m.oncancel=null;
 m.replaceChildren(heading(name,tool('close',t('Закрыть','Close'),()=>m.close())),div('stack',...children));
 if(!m.open)m.showModal();return m
}
export function ask(label,initial,action){
 const input=el('input');input.maxLength=90;input.value=initial;
 const ok=()=>{if(input.value.trim()){m.close();action(input.value.trim())}};
 const m=modal(label,input,btn('OK',ok,'primary'));input.onkeydown=e=>{if(e.key==='Enter')ok()};input.select()
}
export const assetURL=key=>/^[a-f0-9]{64}\.(png|jpg|webp)$/.test(key)?'/asset/'+key:'';
export const tr=(obj)=>Object.fromEntries(Object.entries(obj).map(([k,v])=>[k,t(...v)]));
export const views=()=>tr({front:['Анфас','Front'],side:['Профиль','Profile'],back:['Спина','Back'],left:['Слева','Left'],right:['Справа','Right'],top:['Сверху','Top'],bottom:['Снизу','Bottom'],threeQuarter:['Под углом','Three-quarter'],camera:['Камера','Camera']});
export const kinds=()=>tr({female:['Женская фигура','Woman'],male:['Мужская фигура','Man'],cat:['Кот','Cat'],glb:['Модель GLB','GLB model'],box:['Куб','Box'],sphere:['Шар','Sphere'],chair:['Стул','Chair'],shelf:['Полка','Shelf'],floor:['Пол','Floor'],wall:['Стена','Wall'],table:['Стол','Table']});
