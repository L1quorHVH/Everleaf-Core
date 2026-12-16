const $=s=>document.querySelector(s), $$=s=>[...document.querySelectorAll(s)];
const paths={
left:'M5 4H19Q22 4 22 7V17Q22 20 19 20H5Q2 20 2 17V7Q2 4 5 4ZM9 4V20',right:'M5 4H19Q22 4 22 7V17Q22 20 19 20H5Q2 20 2 17V7Q2 4 5 4ZM15 4V20',switch:'M7 9L12 4L17 9M7 15L12 20L17 15',search:'M17 10A7 7 0 1 1 3 10A7 7 0 1 1 17 10M15 15L21 21',plus:'M5 12H19M12 5V19',minus:'M5 12H19',fold:'M7 3L12 8L17 3M7 21L12 16L17 21',down:'M5 9L12 16L19 9',next:'M9 5L16 12L9 19',folder:'M2 7Q2 5 4 5H10L12 8H20Q22 8 22 10V18Q22 20 20 20H4Q2 20 2 18ZM2 10H22',library:'M4 4V20M9 4V20M14 5L20 19',focus:'M9 4H5Q4 4 4 5V9M15 4H19Q20 4 20 5V9M4 15V19Q4 20 5 20H9M20 15V19Q20 20 19 20H15',more:'M5 12h.1M12 12h.1M19 12h.1',done:'M5 12L10 17L19 7',check:'M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12M7.5 12L10.5 15L16.5 9',edit:'M4 16L16 4Q17 3 18 4L20 6Q21 7 20 8L8 20L3 21ZM14 6L18 10',summary:'M4 5H20M4 10H17M4 15H20M4 20H13',beats:'M7 6A2 2 0 1 1 3 6A2 2 0 1 1 7 6M5 8V16M7 18A2 2 0 1 1 3 18A2 2 0 1 1 7 18M11 6H21M11 12H18M11 18H21',target:'M21 12A9 9 0 1 1 12 3M17 12A5 5 0 1 1 12 7M12 12L21 3M17 7V3L20 1V4H23L21 7Z',close:'M6 6L18 18M6 18L18 6',history:'M3 11A9 9 0 1 1 5 18M3 5V11H9M12 7V12L16 14',note:'M4 4H20Q22 4 22 6V16Q22 18 20 18H10L4 22V18Q2 18 2 16V6Q2 4 4 4ZM7 9H17M7 13H13',save:'M5 3H16L21 8V20H3V3ZM8 3V9H16V3M7 20V14H17V20',export:'M12 15V3M7 8L12 3L17 8M4 14V20H20V14',arrow:'M4 12H20M14 6L20 12L14 18',book:'M3 5Q8 3 12 6Q16 3 21 5V20Q16 18 12 21Q8 18 3 20ZM12 6V21'};
const icon=k=>'<svg aria-hidden="true" class="icon icon-'+k+'" viewBox="0 0 24 24"><path '+(k==='more'?'style="stroke-width:3.6"':'')+' d="'+paths[k]+'"/></svg>';
const esc=s=>String(s).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const btn=(a,k,t)=>'<button data-act="'+a+'" title="'+t+'" aria-label="'+t+'" data-icon="'+k+'">'+icon(k)+'</button>';
$$('[data-icon]').forEach(el=>{el.innerHTML=icon(el.dataset.icon);if(el.title)el.setAttribute('aria-label',el.title)});
const full=`渡船靠岸的时候，雾还没有散。
林澈拎着那只旧皮箱，站在甲板的最前端。十七年了，他以为自己早已忘记这座小城的气味，直到一阵带着海盐和松脂的风迎面吹来。
码头比记忆里小了许多。卖鱼的棚子拆了，等船的人也少了。只有那座白色的灯塔，依旧立在海岬尽头，像一枚忘了从地图上拔掉的图钉。
“林家的孩子？”
他转过身。一个穿着褪色蓝布衫的老人站在身后，手里攥着一封信。信封已经泛黄，四角磨得起了毛，正面却干干净净，只写了他的名字。
“你父亲走的时候交代过，等你回来，就把这个给你。”
林澈接过信，翻到背面。邮戳上的日期是明天。
他抬起头，想问老人是不是弄错了。码头上只剩下几个搬货的工人，拖着生锈的平板车，从雾里走来，又走进雾里。
远处的灯塔忽然亮了一下。
那是父亲从前给他的暗号。小时候，每逢他放学赶不上末班船，父亲就把塔灯熄灭片刻，再重新点亮。那意思是，别怕，我看得见你。
他把信收进大衣内袋，沿着湿漉漉的石阶往上走。走到第三十七级的时候，身后的渡船鸣了一声长笛。直到那声音被群山彻底吞没，他才想起自己忘记问一件事。
这座灯塔，十年前就已经停用了。`;
let chapters=['离岸','旧照里的夏天','失物招领','末班渡船','北岸以北','十七年以后','潮水带回的信','守塔人','回声','逆流而上','无风之夜','天光'].map((name,i)=>({name,vol:i<4?0:i<9?1:2,done:i<6,body:[ '海上的风停了整整一夜。清晨，父亲把最后一只木箱搬上船，叫我记得回头看看。','相纸背面写着一串铅笔字。那年夏天，所有人都以为还有时间。','车站的失物招领处放着一串钥匙。铜牌背后刻着一行小字，北岸灯塔。','最后一班渡船从南岸出发，船上除了林澈，再没有别的乘客。','海图上的北岸是一条细细的蓝线。父亲常说，那条线的尽头才是家。','电话是星期三傍晚打来的。十七年以后，他又一次听见了故乡的潮声。',full,'钥匙比林澈想象得沉。门开的一刻，松脂和旧书的气味一起涌了出来。','回声比他慢了两拍。','','',''][i],beats:[],summary:'',notes:[],history:[]}));
let volumes=['第一卷　离岸','第二卷　归航','第三卷　潮汐'], closed=new Set([0,2]);
const focusChapter=chapters[6];
Object.assign(focusChapter,{summary:'林澈阔别十七年后重返雾港。码头上，一位陌生老人交给他一封父亲留下的信，信上的日期却是明天。',beats:['渡船靠岸，熟悉的气味唤起旧日记忆。','码头偶遇老人，收到父亲留下的信。','发现邮戳上的日期异常，老人消失在雾里。','废弃多年的灯塔再次亮起。'],notes:[{quote:'像一枚忘了从地图上拔掉的图钉',text:'保留这个比喻，和第九章那张旧海图呼应。'},{quote:'邮戳上的日期是明天',text:'这里先不交代原因。下一章让守塔人说出当年的日期。'}],history:[{name:'第二稿 · 调整结尾',date:'今天  10:24',body:full.split('\n').slice(0,-1).join('\n')},{name:'第一稿 · 回到雾港',date:'昨天  21:16',body:full.split('\n').slice(0,6).join('\n')}]});
let id=6,tab='plan',zoom=100,goal=2000,delta=0,theme='paper',font='serif',line=2.02,saveTimer,toastTimer;
const body=document.body, modal=$('#modal'), pop=$('#popup'),prose=$('#prose'),cur=()=>chapters[id],count=t=>Array.from(t.replace(/\s/g,'')).length,fmt=n=>n.toLocaleString('en-US'),no=i=>'第'+(i<10?'一二三四五六七八九'[i-1]:i<20?'十'+('一二三四五六七八九'[i-11]||''):i)+'章';
function nav(){
$('#chapters').innerHTML=volumes.map((v,i)=>'<button class="volume" data-vol="'+i+'" aria-expanded="'+!closed.has(i)+'">'+icon(closed.has(i)?'next':'down')+icon('folder')+'<span>'+v+'</span></button>'+(closed.has(i)?'':chapters.map((c,j)=>c.vol!==i?'':'<button data-id="'+j+'" class="entry '+(id===j?'active':'')+'" '+(id===j?'aria-current="page"':'')+'><i class="num">'+String(j+1).padStart(2,'0')+'</i><span>'+esc(c.name)+'</span>'+(id===j?icon('edit'):c.done?icon('done'):!c.body?'<i class="dot"></i>':'')+'</button>').join(''))).join('');
}
function metrics(){
const n=count(cur().body),today=Math.max(0,1286+delta),ratio=Math.round(today/goal*100);
$('#words').textContent='本章 '+fmt(n)+' 字';$('#readTime').textContent='约 '+Math.max(1,Math.ceil(n/350))+' 分钟';
$('#bookStat').textContent=chapters.length+' 章 · '+(chapters.length===1?'单章草稿':'分卷手稿');
$('#progress').innerHTML='<h3>'+icon('target')+'今日写作'+btn('goal','edit','调整每日目标')+'</h3><div class="stats"><strong>'+fmt(today)+'</strong><small> / '+fmt(goal)+' 字</small><small>'+ratio+'%</small></div><div class="meter"><div style="width:'+Math.min(100,ratio)+'%"></div></div>';
}
function updateState(){ $('#state').innerHTML=icon(cur().done?'done':'edit')+(cur().done?'已完成':'写作中');$('#state').title='切换章节状态'}
function saved(changed=false){clearTimeout(saveTimer);$('#saved').innerHTML=icon(changed?'save':'check')+(changed?'暂存中…':'已暂存');if(changed)saveTimer=setTimeout(()=>saved(),450)}
function openChapter(j){
id=j;const c=cur();closed.delete(c.vol);nav();metrics();updateState();saved();
$('#chapterNo').textContent=no(j+1);$('#location').textContent=volumes[c.vol].replace('　',' · ');$('#title').textContent=c.name;
prose.innerHTML=c.body?c.body.split('\n').map(t=>{let s=esc(t);c.notes.forEach((a,k)=>{if(a.quote)s=s.replace(esc(a.quote),'<mark data-note="'+k+'">'+esc(a.quote)+'</mark>')});return '<p>'+(s||'<br>')+'</p>'}).join(''):'';
$('#reader').scrollTop=0;$('#continue').innerHTML=j+1<chapters.length?'下一章　'+esc(chapters[j+1].name)+icon('arrow'):'新建章节 '+icon('plus');details();
if(innerWidth<860)body.classList.add('noLeft');$('.entry.active')?.scrollIntoView({block:'nearest'});
}
function details(){
const c=cur();$$('[data-tab]').forEach(el=>{el.classList.toggle('selected',el.dataset.tab===tab);el.setAttribute('role','tab');el.setAttribute('aria-selected',el.dataset.tab===tab)});$('#nNotes').textContent=c.notes.length;
$('#details').innerHTML=tab==='plan'?'<h3>'+icon('summary')+'本章摘要'+btn('summary','edit','编辑摘要')+'</h3><p class="summary">'+(esc(c.summary)||'<button data-act="summary">添加摘要</button>')+'</p><div class="hr"></div><h3>'+icon('beats')+'情节点'+btn('beat','plus','添加情节点')+'</h3><ol class="beats">'+c.beats.map((s,k)=>'<li><button data-beat="'+k+'" title="编辑情节点">'+esc(s)+'</button></li>').join('')+'</ol>':tab==='notes'?'<h3>'+icon('note')+'本章批注'+btn('note','plus','新建批注')+'</h3>'+c.notes.map((n,k)=>'<button class="note" data-jump="'+k+'">'+(n.quote?'<blockquote>'+esc(n.quote)+'</blockquote>':'')+esc(n.text)+'</button>').join('')+'<p class="hint">点选批注可回到原文。选中正文后，按 Ctrl + M 添加批注。</p>':'<h3>'+icon('history')+'章节版本'+btn('version','plus','保存新版本')+'</h3>'+c.history.map((v,k)=>'<button data-version="'+k+'" class="note">'+esc(v.name)+'<small>'+esc(v.date)+'　·　'+count(v.body)+' 字</small></button>').join('')+'<p class="hint">版本仅供本页预览，刷新后重置。</p>';
}
function notify(s){clearTimeout(toastTimer);$('#toast').textContent=s;$('#toast').style.display='block';toastTimer=setTimeout(()=>$('#toast').style.display='none',2200)}
function dialog(title,html){modal.innerHTML='<h2>'+esc(title)+btn('close','close','关闭')+'</h2>'+html;if(!modal.open)modal.showModal();modal.querySelector('input,textarea')?.focus()}
function field(title,value,go,multi=false){
dialog(title,'<form>'+(multi?'<textarea required maxlength="1200" aria-label="'+title+'">'+esc(value)+'</textarea>':'<input required maxlength="80" aria-label="'+title+'" value="'+esc(value)+'">')+'<div class="actions"><button type="button" data-act="close">取消</button><button class="primary">确定</button></div></form>');
modal.querySelector('form').onsubmit=e=>{e.preventDefault();const v=modal.querySelector('input,textarea').value.trim();if(!v)return;if(title==='每日目标字数'&&(!/^\d{1,6}$/.test(v)||+v<1)){modal.querySelector('input').setCustomValidity('请输入 1 至 999999 的整数');modal.querySelector('input').reportValidity();return}modal.close();go(v);saved(true)};modal.querySelector('input,textarea').oninput=e=>e.target.setCustomValidity('');
}
function popup(anchor,html){pop.innerHTML=html;pop.hidden=false;const b=anchor.getBoundingClientRect();pop.style.top=(b.bottom+6)+'px';pop.style.right=Math.max(10,Math.min(innerWidth-pop.offsetWidth-10,innerWidth-b.right))+'px'}
function prefs(anchor){
popup(anchor,'<div class="prefs"><label>外观</label><div class="pal">'+[['paper','暖纸','#f6f3e8','#3b473e'],['white','清白','#fff','#232c34'],['night','夜航','#20312e','#e4e9e0']].map(([k,n,b,f])=>'<button data-theme-choice="'+k+'" aria-pressed="'+(theme===k)+'" style="background:'+b+';color:'+f+'">'+n+'</button>').join('')+'</div><label for="font">正文字体</label><select id="font"><option value="serif">思源宋体风格</option><option value="ui">系统黑体</option></select><div class="row"><span>字号</span><input aria-label="字号" type="range" min="80" max="140" step="5" value="'+zoom+'" id="zoom"><small id="zLabel">'+zoom+'%</small></div><div class="row"><span>行距</span><input aria-label="行距" id="line" type="range" min="150" max="240" step="2" value="'+Math.round(line*100)+'"><small id="lLabel">'+line+'</small></div></div>');
$('#font').value=font;$('#font').onchange=e=>{font=e.target.value;body.style.setProperty('--reading','var(--'+font+')')};$('#zoom').oninput=e=>setZoom(+e.target.value);$('#line').oninput=e=>{line=e.target.value/100;body.style.setProperty('--lh',line);$('#lLabel').textContent=line};
}
function setZoom(v){zoom=Math.max(80,Math.min(140,v));$('#scale').textContent=zoom+'%';if($('#zLabel'))$('#zLabel').textContent=zoom+'%';body.style.setProperty('--size',19*zoom/100+'px')}
function search(){
dialog('搜索全书','<input type="search" id="q" aria-label="搜索全书" placeholder="输入章节名或正文…"><div id="hits"></div>');
$('#q').oninput=()=>{let q=$('#q').value.trim();$('#hits').innerHTML=chapters.map((c,k)=>{let a=c.body.indexOf(q);if(a<0&&!c.name.includes(q))return '';return '<button class="note" data-hit="'+k+'">'+no(k+1)+'　'+esc(c.name)+'<span class="result">'+(a<0||!q?esc(c.body.slice(0,42)):esc(c.body.slice(Math.max(0,a-12),a))+'<mark>'+esc(q)+'</mark>'+esc(c.body.slice(a+q.length,a+q.length+23)))+'</span></button>'}).join('')||'<p class="hint">没有找到匹配的章节或正文。</p>'};$('#q').oninput()
}
function locate(text){if(!text)return;const tw=document.createTreeWalker(prose,NodeFilter.SHOW_TEXT);let n;while(n=tw.nextNode()){const i=n.data.indexOf(text);if(i<0)continue;const r=new Range();r.setStart(n,i);r.setEnd(n,i+text.length);getSelection().removeAllRanges();getSelection().addRange(r);n.parentElement.scrollIntoView({block:'center'});return}notify('原文已修改，未找到这段文字')}
function panel(t){tab=t;body.classList.remove('noRight');if(innerWidth<860)body.classList.add('noLeft');details()}
function dismiss(){if(innerWidth<1180)body.classList.add('noRight');if(innerWidth<860)body.classList.add('noLeft')}
function focusMode(){const f=body.classList.toggle('focus');$('#focusLabel').textContent=f?'退出专注':'专注';if(f){prose.focus({preventScroll:true});highlight()}else dismiss()}
function highlight(){const p=getSelection()?.anchorNode;const el=(p?.nodeType===3?p.parentElement:p)?.closest?.('#prose p');if(!el)return;$$('#prose p.current').forEach(n=>n.classList.remove('current'));el.classList.add('current')}
document.addEventListener('selectionchange',highlight);
prose.oninput=()=>{const c=cur(),v=prose.innerText.replace(/\n\n/g,'\n');delta+=count(v)-count(c.body);c.body=v;metrics();saved(true)};
function addNote(){const s=getSelection(),q=prose.contains(s.anchorNode)?s.toString().trim():'';if(q.includes('\n')){notify('请在同一个段落内选择批注范围');return}field('新建批注','',v=>{cur().notes.push({quote:q,text:v});const top=$('#reader').scrollTop;openChapter(id);$('#reader').scrollTop=top;body.classList.remove('focus');$('#focusLabel').textContent='专注';panel('notes')},true)}
const annotate=document.createElement('button');annotate.id='annotate';annotate.innerHTML=icon('note')+'添加批注 <kbd>Ctrl M</kbd>';annotate.hidden=true;body.append(annotate);
annotate.onmousedown=e=>e.preventDefault();annotate.onclick=()=>{annotate.hidden=true;addNote()};
function refreshSelection(){
 const s=getSelection();annotate.hidden=true;
 if(modal.open||!pop.hidden||body.classList.contains('focus')||!s.rangeCount||s.isCollapsed||!prose.contains(s.anchorNode)||!prose.contains(s.focusNode)||!s.toString().trim()||s.toString().includes('\n'))return;
 const r=s.getRangeAt(0).getBoundingClientRect();if(r.bottom<60||r.top>innerHeight-46)return;
 annotate.style.top=(r.top>106?r.top-46:r.bottom+6)+'px';annotate.style.left=Math.max(8,Math.min(innerWidth-175,r.left+r.width/2-78))+'px';annotate.hidden=false
}
document.addEventListener('selectionchange',()=>{annotate.hidden=true});
prose.addEventListener('pointerup',()=>requestAnimationFrame(refreshSelection));
prose.addEventListener('keyup',e=>{if(e.shiftKey)refreshSelection()});
$('#reader').addEventListener('scroll',()=>annotate.hidden=true);
window.addEventListener('resize',()=>annotate.hidden=true);
const actions={
left:()=>{body.classList.toggle('noLeft');if(innerWidth<1180)body.classList.add('noRight')},
right:()=>body.classList.toggle('noRight'),dismiss,search,focus:focusMode,type:prefs,
fold:()=>{if(closed.size===volumes.length)closed.clear();else volumes.forEach((_,i)=>closed.add(i));nav()},
books:()=>showShelf(),
new:()=>field('在'+volumes.at(-1).split('　')[0]+'末尾新建章节','',v=>{chapters.push({vol:volumes.length-1,name:v,done:false,body:'',summary:'',notes:[],beats:[],history:[]});openChapter(chapters.length-1);prose.focus()}),
next:()=>id+1<chapters.length?openChapter(id+1):actions.new(),close:()=>modal.close(),
status:()=>{cur().done=!cur().done;updateState();nav();saved(true)},summary:()=>field('编辑本章摘要',cur().summary,v=>{cur().summary=v;details()},true),
beat:()=>field('添加情节点','',v=>{cur().beats.push(v);details()},true),goal:()=>field('每日目标字数',goal,v=>{goal=+v;metrics()}),
version:()=>field('保存章节版本','',v=>{cur().history.unshift({name:v,body:cur().body,date:'刚刚'});panel('history')}),
note:addNote,zoomin:()=>setZoom(zoom+5),zoomout:()=>setZoom(zoom-5),resetFont:()=>setZoom(100),
more:el=>popup(el,[['rename','edit','重命名章节'],['version','history','保存章节版本'],['note','note','添加批注'],['export','export','导出本章 TXT'],['about','book','关于原型与快捷键']].map(([a,k,t])=>'<button class="row" data-act="'+a+'">'+icon(k)+t+'</button>').join('')),
rename:()=>field('重命名章节',cur().name,v=>{cur().name=v;$('#title').textContent=v;nav()}),
export:()=>{const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([cur().name+'\n\n'+cur().body],{type:'text/plain;charset=utf-8'}));a.download=cur().name+'.txt';a.click();setTimeout(()=>URL.revokeObjectURL(a.href),3000)},
about:()=>dialog('Everleaf · 雾港','<p class="hint">这是 Avalonia 桌面写作界面的交互设计稿。修改仅在当前页面保留，刷新后重置。如需保留文字，请导出本章 TXT。</p><p class="hint">Ctrl K　搜索全书<br>Ctrl M　批注选中文字<br>Ctrl Shift F　进入或退出专注<br>Esc　收起浮层或退出专注</p>')};
document.addEventListener('click',e=>{
const t=e.target.closest('button,mark');if(!pop.contains(e.target)){const same=!pop.hidden&&t?.dataset.act===pop.dataset.trigger;pop.hidden=true;if(same)return}
if(!t)return;const d=t.dataset;if(d.act){if(d.act==='type'||d.act==='more')pop.dataset.trigger=d.act;actions[d.act]?.(t)}
else if('id'in d)openChapter(+d.id);
else if('vol'in d){const k=+d.vol;closed.has(k)?closed.delete(k):closed.add(k);nav()}
else if(d.tab)panel(d.tab);
else if('note'in d){panel('notes');const n=$('[data-jump="'+d.note+'"]');if(n){n.scrollIntoView({block:'nearest'});n.focus({preventScroll:true});n.classList.add('on')}}
else if('jump'in d){dismiss();locate(cur().notes[+d.jump].quote)}
else if('beat'in d)field('编辑情节点',cur().beats[+d.beat],v=>{cur().beats[+d.beat]=v;details()},true);
else if('version'in d){const v=cur().history[+d.version];dialog(v.name,'<p class="snippet">'+esc(v.body)+'</p><p class="hint">只读版本 · '+esc(v.date)+'</p>')}
else if(d.themeChoice){theme=d.themeChoice;body.dataset.theme=theme;$$('[data-theme-choice]').forEach(b=>b.setAttribute('aria-pressed',b===t))}
else if('hit'in d){let q=$('#q').value.trim();modal.close();dismiss();openChapter(+d.hit);if(cur().body.includes(q))locate(q)}
});
document.addEventListener('keydown',e=>{
if(e.isComposing||modal.open)return;
if(!shelf.hidden){if(e.key==='Escape')loadBook(activeBook);return}
if(e.key==='Escape'){if(!annotate.hidden)annotate.hidden=true;else if(!pop.hidden)pop.hidden=true;else if(body.classList.contains('focus'))focusMode();else dismiss();return}
if(!e.ctrlKey&&!e.metaKey)return;
const k=e.key.toLowerCase();if(k==='k'||(k==='f'&&e.shiftKey)||k==='m'){e.preventDefault();pop.hidden=true;if(k==='k')search();else if(k==='m')addNote();else focusMode()}
});
let lastTier=-1;
function resize(){const tier=innerWidth>=1180?2:innerWidth>=860?1:0;if(tier===lastTier)return;lastTier=tier;body.classList.toggle('noLeft',tier===0);body.classList.toggle('noRight',tier<2);pop.hidden=true}
window.addEventListener('resize',resize);resize();openChapter(id);
const shelf=document.createElement('section');shelf.id='shelf';shelf.hidden=true;body.prepend(shelf);
let activeBook=0;
const books=[{title:'雾港来信',chapters,volumes,closed,id:6,tag:'长篇小说'}];
function sampleBook(title,name,bodyText,tag){return {title,chapters:[{name,body:bodyText,vol:0,summary:'',beats:[],notes:[],history:[]}],volumes:['第一卷　正文'],closed:new Set(),id:0,tag}}
books.push(sampleBook('山的背面','山路','翻过最后一道山梁，才看见外婆说的那片白桦林。','散文集'),sampleBook('沿途的房间','窗台','旅馆临着一条旧电车道。每逢下午三点，房间里的玻璃杯就开始唱歌。','短篇小说'),sampleBook('长夜星图','回望','观测站的最后一盏灯熄灭时，北方的天空多了一颗星。','科幻小说'),sampleBook('春日手记','惊蛰','早晨的第一场雨下来，院角那棵青梅开始落花。','随笔'));
function jacket(book,k){
const art=['<path fill="#879a88" d="M0 154 63 87 97 137 143 70 200 140V260H0"/><path fill="#405f57" d="M0 116 73 151 112 127 200 177V260H0"/><path fill="#213f3b" d="M0 204 119 159 200 211V260H0"/>','<path fill="#b65635" d="M53 260V143a51 51 0 0 1 102 0V260"/><path fill="#f5d8a2" d="M78 260V150a30 37 0 0 1 60 0V260"/><path fill="#883f2d" d="M38 245H170V260H38ZM52 231H156V245H52ZM67 217H142V231H67Z"/>','<circle cx="104" cy="159" r="45" fill="#e8cb83"/><circle cx="126" cy="142" r="46" fill="#243950"/><g stroke="#b4bcca" fill="none"><ellipse cx="100" cy="158" rx="118" ry="31" transform="rotate(-38 100 158)"/><path d="M45 126H57M51 120V132M140 179H152M146 173V185"/></g>','<path d="M70 253Q127 171 85 92M89 218L159 133M100 179L44 143" stroke="#355645" fill="none" stroke-width="3"/><g fill="#688367"><ellipse cx="66" cy="158" rx="33" ry="13" transform="rotate(35 66 158)"/><ellipse cx="140" cy="165" rx="33" ry="13" transform="rotate(-38 140 165)"/><ellipse cx="122" cy="208" rx="32" ry="16" transform="rotate(-25 122 208)"/></g><circle cx="84" cy="100" r="18" fill="#d88062"/>'];
const j=(k-1)%4,colors=['#dee3d5','#edb287','#243950','#e8dfbe'];
return '<span class="binding '+(k?'':'original')+'">'+(k?'<svg viewBox="0 0 200 252" preserveAspectRatio="xMidYMid slice"><rect width="200" height="252" fill="'+colors[j]+'"/>'+art[j]+'</svg>':'')+'<b style="color:'+(j===2?'#f5e8c8':'#253b34')+'">'+esc(book.title)+'</b></span>'
}
function showShelf(){
books[activeBook].id=id;const b=books[activeBook];$('#app').hidden=true;shelf.hidden=false;
shelf.innerHTML='<header><div class="brand">'+$('.brand').querySelector('svg').outerHTML+'Everleaf</div><span class="spacer"></span><button data-act="back">'+icon('book')+'返回写作</button></header><main><div class="shelfHead"><h1>我的书架</h1><button data-act="createBook" class="primary">'+icon('plus')+'新建作品</button></div><section class="hero"><small>上次写到</small><h1>'+esc(b.title)+'</h1><p>'+no(id+1)+'　'+esc(cur().name)+'</p><button class="primary" data-act="back">继续写作 '+icon('arrow')+'</button></section><div class="shelfTools"><h3>全部作品</h3><small>'+books.length+' 本</small><input placeholder="搜索书名" aria-label="搜索书名" id="filterBook"></div><div id="tiles"></div></main>';
if(activeBook!==0){shelf.querySelector('.hero').classList.add('plainHero')}
function tiles(){const q=$('#filterBook').value.trim();$('#tiles').innerHTML=books.map((v,k)=>v.title.includes(q)?'<button class="tile" data-book="'+k+'">'+jacket(v,k)+'<strong>'+esc(v.title)+'</strong><small>'+v.tag+'　·　'+v.chapters.length+' 章</small></button>':'').join('')||'<p class="empty">未找到作品</p>'}
$('#filterBook').oninput=tiles;tiles()
}
function loadBook(k){
shelf.hidden=true;$('#app').hidden=false;dismiss();body.classList.remove('focus');$('#focusLabel').textContent='专注';
if(k===activeBook)return;
activeBook=k;const b=books[k];chapters=b.chapters;volumes=b.volumes;closed=b.closed;$('.book strong').textContent=b.title;$('.crumb [data-act=left]').textContent=b.title;document.title=b.title+' · Everleaf 青笺';
$('.book .cover').style.background=k?'var(--active)':'';$('.book .cover').innerHTML=k?icon('book'):'';$('.coast').hidden=k!==0;tab='plan';openChapter(b.id)
}
actions.books=showShelf;actions.back=()=>loadBook(activeBook);actions.createBook=()=>field('新建作品','',title=>{books.push(sampleBook(title,'起笔','','新作'));loadBook(books.length-1);prose.focus()});
shelf.addEventListener('click',e=>{const b=e.target.closest('[data-book]');if(b)loadBook(+b.dataset.book)});


