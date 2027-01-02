import {$,el,div,btn,t,tr,modal,hint,note} from './ui.mjs';

export function keys(ctx){
 const {config,view,ui,prefs,configure}=ctx;
 const labels=tr({save:['Сохранить','Save'],undo:['Отменить','Undo'],redo:['Повторить','Redo'],pan:['Рука','Hand'],brush:['Кисть','Brush'],down:['Уменьшить','Smaller'],up:['Увеличить','Larger'],radius:['Радиус','Radius'],strength:['Сила','Strength'],moveTool:['Перемещение','Move tool'],box:['Рамка','Box selection'],move:['Переместить','Move'],rotate:['Повернуть','Rotate'],scale:['Масштаб','Scale'],front:['Спереди','Front'],right:['Справа','Right'],top:['Сверху','Top'],back:['Сзади','Back'],left:['Слева','Left'],bottom:['Снизу','Bottom']});
 const standard={save:'Ctrl+KeyS',undo:'Ctrl+KeyZ',redo:'Ctrl+Shift+KeyZ',pan:'Space',brush:'KeyB',down:'BracketLeft',up:'BracketRight',radius:'KeyF',strength:'Shift+KeyF',moveTool:'KeyV',box:'KeyB',move:'KeyG',rotate:'KeyR',scale:'KeyS',front:'Numpad1',right:'Numpad3',top:'Numpad7',back:'Ctrl+Numpad1',left:'Ctrl+Numpad3',bottom:'Ctrl+Numpad7'};
 const mode=k=>['brush','down','up','radius','strength'].includes(k)?'brush':['moveTool','box','move','rotate','scale'].includes(k)?'object':'global';
 const combo=e=>(e.ctrlKey?'Ctrl+':'')+(e.shiftKey?'Shift+':'')+e.code;
 const mapping=k=>prefs.keys[k]||standard[k];
 const display=s=>s.replace('Key','').replace('BracketLeft','[').replace('BracketRight',']').replace('Space',t('Пробел','Space'));
 ctx.shortcut=(k)=>display(mapping(k));
 let capture=null,hand=null,begun=false;
 function help(){
   const list=div('stack');
   for(const k in standard){
     const key=btn(display(mapping(k)),()=>{capture=k;key.textContent='…'});
     list.append(div('row',labels[k],div('space'),key))
   }
   const m=modal(t('Горячие клавиши','Keyboard shortcuts'),hint(t('Нажмите сочетание для замены. Enter подтверждает, Esc отменяет. Оси X, Y, Z.','Click a shortcut to change it. Enter confirms, Esc cancels. Axes X, Y, Z.')),
     btn(t('Сбросить сочетания','Reset shortcuts'),()=>{prefs.keys={};configure();ctx.refresh();help()}),list);
   m.onclose=()=>capture=null
 }
 $('keys').onclick=help;
 const release=()=>{if(hand){config.tool=hand;hand=null;configure()}};
 const stop=()=>{release();view.cancel();config.axis=null;begun=false;configure()};
 window.addEventListener('blur',stop);
 window.addEventListener('keyup',e=>{if(mapping('pan').split('+').at(-1)===e.code)release()});
 window.addEventListener('pointerup',()=>{if(begun){begun=false;config.axis=null;configure()}});
 window.addEventListener('keydown',e=>{
   if(e.altKey||e.metaKey||e.repeat||e.isComposing||e.target.matches('input:not([type=range]),textarea,select,[contenteditable=true]'))return;
   const code=combo(e);
   if(capture&&$('modal').open){
     if(e.code==='Escape'){capture=null;return}
     if(!/^(Key[A-Z]|BracketLeft|BracketRight|Numpad[0-9]|Space)$/.test(e.code))return;
     e.preventDefault();
     const conflict=Object.keys(standard).find(k=>k!==capture&&mapping(k)===code&&(mode(k)===mode(capture)||[mode(k),mode(capture)].includes('global')));
     if(conflict){
       $('modal').querySelector('small').textContent=labels[capture]+' / '+labels[conflict]+' · '+t('Занято в этом режиме. Выберите другую клавишу.','Already used in this mode. Try another key.');return
     }
     prefs.keys[capture]=code;capture=null;configure();ctx.refresh();help();return
   }
   if(!ctx.project||$('modal').open||!$('busy').hidden)return;
   if(e.code==='Escape'){stop();return}
   if(begun&&e.code==='Enter'){e.preventDefault();view.confirm();begun=false;config.axis=null;configure();return}
   if(begun&&/^Key[XYZ]$/.test(code)){config.axis=code.at(-1).toLowerCase();configure();return}
   const group=config.tool==='sculpt'?'brush':'object';
   const k=Object.keys(standard).find(k=>mapping(k)===code&&[group,'global'].includes(mode(k)));if(!k)return;
   e.preventDefault();
   if(k==='save')return ctx.save();
   if(k==='undo'||k==='redo')return ctx.jump(k==='undo'?1:-1);
   if(k==='pan'){hand=config.tool;config.tool='pan';configure();return}
   if(k==='brush'||k==='moveTool'||k==='box')return ctx.chooseTool({brush:'sculpt',moveTool:'move',box:'boxSelect'}[k]);
   if(k==='down'||k==='up'){config.radius=Math.max(.01,Math.min(.5,config.radius*(k==='up'?1.2:1/1.2)));configure();ctx.refresh();return}
   if(['radius','strength','move','rotate','scale'].includes(k)){config.axis=null;configure();view.begin(k);begun=true;return}
   const a=prefs.views.slice();a[Math.min(ui.active,a.length-1)]=k;ctx.setViews(a)
 })
}
