/* 仅使用当前标签页中的示例，沿用雾港写作原型。 */
(() => {
Object.assign(paths,{
  people:'M15 20v-2a6 6 0 0 0-12 0v2M13 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0M16 4q6 3 0 7m1 3q4 1 4 6',
  lore:'M3 6l6-3 6 3 6-3v15l-6 3-6-3-6 3zM9 3v15m6-12v15',
  clue:'M9 15l6-6M7 11l-2 2a4 4 0 1 0 6 6l2-2m-2-10 2-2a4 4 0 1 1 6 6l-2 2',
  stats:'M3 3v18h18M8 16v-5m5 5V5m5 11V8',
  creative:'M3 4h7v7H3zM14 14h7v7h-7zM3 14h7v7H3zM14 7h7m-3.5-3.5v7',
  back:'M20 12H4m7-7-7 7 7 7',settings:'M3 6h4m4 0h10M3 18h10m4 0h4M3 12h12m4 0h2M7 4h4v4H7zM15 10h4v4h-4zM13 16h4v4h-4z'
});
const types=['人物','设定','伏笔','写作统计'],icons=['people','lore','clue','stats'];
const groups=['人物档案','设定库','伏笔追踪','写作统计'];
const states=['构思中','已埋设','推进中','已回收','已废弃'];
const ref=(chapter,text,stage='出场')=>({chapter,text,stage});
const seed=[
 {t:0,name:'林澈',tag:'主角',alias:'小澈',note:'离开雾港十七年后，他带着一只旧皮箱回到故乡。父亲留给他的最后一封信，盖着明天的邮戳。',extra:'不愿提起父亲，却还记得每一次塔灯明灭的含义。',links:[1,3,6],refs:[ref(3,'船上除了林澈，再没有别的乘客'),ref(6,'林澈拎着那只旧皮箱，站在甲板的最前端。'),ref(7,'钥匙比林澈想象得沉。')]},
 {t:0,name:'林父',alias:'老林、父亲',tag:'守塔人',note:'北岸灯塔最后一任守塔人。每天傍晚，他都在塔顶等末班渡船。',extra:'把信交给码头老人，只许他在林澈回乡那天送出。',links:[0,3,4],refs:[ref(6,'那是父亲从前给他的暗号。')]},
 {t:0,name:'码头老人',tag:'送信人',note:'褪色的蓝布衫，手里攥着一封泛黄的信。',links:[0,4],refs:[ref(6,'一个穿着褪色蓝布衫的老人站在身后')]},
 {t:1,name:'北岸灯塔',tag:'地点',alias:'白塔',note:'雾港北岸的白色灯塔，建在第三十七级石阶之上。十年前停用，塔门的钥匙却一直留在车站。',extra:'短暂熄灯后再亮起，是父亲给林澈的暗号。',links:[0,1,7],refs:[ref(2,'铜牌背后刻着一行小字，北岸灯塔。','提及'),ref(6,'远处的灯塔忽然亮了一下。','提及')]},
 {t:1,name:'泛黄的信',tag:'物品',note:'四角已经起毛，正面只有收信人的名字。',links:[2,6],refs:[ref(6,'信封已经泛黄，四角磨得起了毛','提及')]},
 {t:1,name:'雾港码头',tag:'地点',note:'末班渡船在天黑前靠岸，旧鱼棚已被拆除。',links:[2,3],refs:[ref(6,'码头比记忆里小了许多。','提及')]},
 {t:2,name:'明天的邮戳',tag:'推进中',plan:7,note:'为什么一封十七年前托人保管的信，会盖着明天的邮戳？让守塔人说出当年的日期。',links:[0,3,4],refs:[ref(6,'邮戳上的日期是明天','埋设'),ref(6,'码头上只剩下几个搬货的工人','推进')]},
 {t:2,name:'熄灭的塔灯',tag:'已埋设',plan:8,note:'是谁重新点亮了停用十年的灯塔？',links:[1,3],refs:[ref(6,'这座灯塔，十年前就已经停用了。','埋设')]},
 {t:2,name:'第三十七级石阶',tag:'构思中',note:'石阶下藏着第二封信。',links:[3],refs:[]}
];
const library=[seed], choices=['暖纸','清白','夜航'];
let items=seed, section=0, current=0, query='', filter='', draft, composing=false;
let bookmark, savedScroll=0, listScroll=0;
const studio=document.createElement('section'),assist=document.createElement('div');
studio.id='studio';assist.id='assist';studio.hidden=assist.hidden=true;
body.append(studio,assist);
const back=document.createElement('button');
back.className='return-link';back.hidden=true;$('#work').append(back);
$('.tools').insertAdjacentHTML('afterbegin',`<button class="creative-entry" title="创作空间">${icon('creative')}<span>创作空间</span></button><em></em>`);
$('.tools [data-act=focus]').insertAdjacentHTML('afterend',`<button data-act="studioSettings" title="设置">${icon('settings')}<span>设置</span></button>`);
actions.studioSettings=()=>{
 dialog('设置',`<form class="record-form"><label>界面主题<select id="paperChoice">${['paper','white','night'].map((v,i)=>option(v,choices[i],v===theme)).join('')}</select></label><label>每日目标字数<input id="targetCount" type="number" min="1" max="999999" required value="${goal}"></label><p class="hint">当前使用示例书架。修改仅在本页暂存，刷新后重置。图表偏好由浏览器保存。</p><div class="actions"><button type="button" data-act="close">取消</button><button class="primary">应用</button></div></form>`);
 modal.querySelector('form').onsubmit=e=>{
  e.preventDefault();body.dataset.theme=theme=$('#paperChoice').value;
  goal=Number($('#targetCount').value);metrics();modal.close();
 };
};
const originalMetrics=metrics;
metrics=()=>{
 originalMetrics();
 const h=$('#progress h3');
 h.innerHTML=`<button class="open-stats" title="查看写作统计">${icon('target')}今日写作${icon('next')}</button>`+h.querySelector('button').outerHTML;
 $('#progress strong').textContent=fmt((activeBook?0:1286)+delta);
 $('#progress .stats small:last-child').textContent=Math.round(((activeBook?0:1286)+delta)/goal*100)+'%';
 $('#progress .meter div').style.width=Math.max(0,Math.min(100,((activeBook?0:1286)+delta)/goal*100))+'%';
};
metrics();
const originalLoad=loadBook;
loadBook=k=>{
 if(k!==activeBook){
   books[activeBook].change=delta; delta=books[k].change||0;
   items=library[k]??=[];section=0;current=0;query=filter='';back.hidden=true;bookmark=null;
 }
 originalLoad(k);
};
const chapterLabel=k=>no(k+1)+'　'+(chapters[k]?.name||'');
const seal=i=>`<span class="seal tone${i%4}">${items[i].t===0?esc(Array.from(items[i].name)[0]):icon(icons[items[i].t])}</span>`;
const option=(v,label,selected)=>`<option value="${esc(v)}" ${selected?'selected':''}>${esc(label)}</option>`;
const chapterOptions=k=>option('','尚未指定',k==null)+chapters.map((c,j)=>option(j,chapterLabel(j),j===k)).join('');
const related=a=>a.links.map(i=>`<button data-record="${i}">${icon(icons[items[i].t])}${esc(items[i].name)}</button>`).join('');
const quote=(r,i)=>`<button class="ref" data-ref="${i}" title="定位原文"><b>${no(r.chapter+1)}</b><span><small>${esc(chapters[r.chapter].name)}</small>${esc(r.text)}</span>${icon('arrow')}</button>`;
function renderList(){
 const matching=items.map((a,i)=>({...a,i})).filter(a=>a.t===section&&(!filter||a.tag===filter)&&
   [a.name,a.alias,a.note,a.tag].join(' ').includes(query.trim()));
 $('#records').innerHTML=matching.map(a=>`<button class="item" data-record="${a.i}" ${a.i===current?'aria-current="true"':''}>${seal(a.i)}<span><b>${esc(a.name)}</b><small>${esc(a.tag)}　·　${a.t===2?(a.plan==null?'未定回收章':'计划 '+no(a.plan+1)):(a.refs.length+' 处原文')}</small></span></button>`).join('')||'<p class="empty">没有匹配的条目</p>';
}
function detail(a){
 const fields=[[a.alias?'别名':'',a.alias],[['人物小传','设定描述','线索说明'][a.t],a.note||'尚未填写'],[a.extra?(a.t===0?'动机与秘密':'补充说明'):'',a.extra]];
 return `<div class="sheet"><button class="back-list" data-list>${icon('back')}返回列表</button>
 <div class="title-block">${seal(current)}<div><small>${esc(a.tag)}</small><h1>${esc(a.name)}</h1></div>
 <button class="outlined" data-edit>${icon('edit')}编辑</button></div>
 <dl>${fields.filter(([k])=>k).map(([k,v])=>`<dt>${k}</dt><dd>${esc(v)}</dd>`).join('')}</dl>
 ${a.links.length?`<h3>${icon('clue')}关联资料</h3><div class="pills">${related(a)}</div>`:''}
 ${a.t===2?`<h3>${icon('beats')}线索进展</h3><div class="steps">${['埋设','推进','计划回收','实际回收'].map(stage=>{
 const refs=a.refs.map((r,i)=>r.stage===stage?quote(r,i):'').join('');
 const plan=stage==='计划回收';
 return `<section class="${refs||plan&&a.plan!=null?'filled':''}"><b>${stage}</b>${plan?`<select id="plan" aria-label="计划回收章">${chapterOptions(a.plan)}</select>`:refs||'　<small>在正文选区右键关联</small>'}</section>`;
 }).join('')}</div>`:`<h3>${icon('book')}${a.t?'正文引用':'出场记录'} <small>${a.refs.length} 处</small></h3>${a.refs.map(quote).join('')||'<small>选中正文后，右键关联到这里。</small>'}`}</div>`;
}
function render(show=true){
 const subset=items.filter(a=>a.t===section);
 if(items[current]?.t!==section)current=items.indexOf(subset[0]);
 studio.innerHTML=`<aside class="rail"><div class="brand">${$('.brand svg').outerHTML}Everleaf</div>
 <div class="book"><span class="cover" ${activeBook?'style="background:var(--active)"':''}></span><span><strong>${esc(books[activeBook].title)}</strong><small>示例书架 · 创作空间</small></span></div>
 <nav>${groups.map((s,i)=>`<button data-section="${i}" ${i===section?'aria-current="page"':''}>${icon(icons[i])}${s}${i<3?`<small>${items.filter(a=>a.t===i).length}</small>`:''}</button>`).join('')}</nav>${activeBook?'':'<div class="coast"></div>'}</aside>
 <header class="studio-bar"><button data-exit>${icon('back')}返回写作</button><em></em><span>${esc(chapterLabel(id))}</span>
 <small>示例数据 · 刷新重置</small><select id="appearance" aria-label="界面主题">${['paper','white','night'].map((k,i)=>option(k,choices[i],theme===k)).join('')}</select></header>
 ${section===3?'<div id="report"></div>':`<div id="desk" class="${show&&current>=0?'show-detail':''}"><aside id="catalog"><div><h2>${groups[section]}<button class="primary" data-new>${icon('plus')}新建</button></h2></div>
 <div class="lineup"><input id="find" type="search" value="${esc(query)}" placeholder="搜索${types[section]}" aria-label="搜索${types[section]}"><select id="filter" aria-label="分类筛选">${option('','全部',!filter)}${[...new Set(subset.map(a=>a.tag))].map(s=>option(s,s,filter===s)).join('')}</select></div><section id="records"></section></aside>
 <main id="detail">${current<0?'<p class="empty">暂无资料，点击「新建」添加第一条。</p>':detail(items[current])}</main></div>`}`;
 $('#appearance').onchange=e=>body.dataset.theme=theme=e.target.value;
 if(section===3){writingStats($('#report'),jump);return}
 renderList();$('#records').scrollTop=listScroll;
 $('#find').oninput=e=>{query=e.target.value;renderList()};
 $('#filter').onchange=e=>{filter=e.target.value;renderList()};
 if($('#plan'))$('#plan').onchange=e=>{items[current].plan=e.target.value===''?null:+e.target.value;renderList()};
}
function capture(){
 if(!studio.hidden)return;
 const s=getSelection();
 if(s.rangeCount&&prose.contains(s.anchorNode)&&prose.contains(s.focusNode)){
  bookmark=[s.anchorNode,s.anchorOffset,s.focusNode,s.focusOffset];
 }
}
function restore(){
 if(bookmark&&prose.contains(bookmark[0])&&prose.contains(bookmark[2])){
  prose.focus({preventScroll:true});getSelection().setBaseAndExtent(...bookmark);
 }
}
function enter(t,i,show=false){
 if(composing){notify('请先完成输入法选字');return}
 if(studio.hidden){
  capture();savedScroll=$('#reader').scrollTop;
  assist.hidden=pop.hidden=annotate.hidden=back.hidden=true;
  $('#app').hidden=true;studio.hidden=false;
 }
 if(t!==section||i!=null){query=filter='';listScroll=0}
 section=t;if(i!=null)current=i;
 render(show);studio.tabIndex=-1;studio.focus({preventScroll:true});
}
function exit(){
 studio.hidden=true;$('#app').hidden=false;
 restore();$('#reader').scrollTop=savedScroll;
}
function jump(r){
 const c=chapters[r.chapter];
 if(!c)return;
 const ix=c.body.indexOf(r.text);
 if(r.text&&(ix<0||ix!==c.body.lastIndexOf(r.text))){
   notify('原文已变更或有多处匹配，需重新关联');return;
 }
 const top=($('#detail')||$('#report')).scrollTop;
 back.innerHTML=icon('back')+'<span>返回'+esc(section===3?'写作统计':items[current].name)+'</span>';
 back.onclick=()=>{enter(section,current,true);($('#detail')||$('#report')).scrollTop=top};
 exit();dismiss();openChapter(r.chapter);bookmark=null;
 prose.focus({preventScroll:true});
 if(r.text){
  const walk=document.createTreeWalker(prose,NodeFilter.SHOW_TEXT);
  let n,all='',nodes=[];
  while(n=walk.nextNode()){nodes.push([n,all.length]);all+=n.data}
  const start=all.indexOf(r.text.replace(/\n/g,''));
  const end=start+r.text.replace(/\n/g,'').length;
  const a=nodes.findLast(([,p])=>p<=start),b=nodes.findLast(([,p])=>p<end);
  if(start>=0&&a&&b&&start===all.lastIndexOf(r.text.replace(/\n/g,''))){
    getSelection().setBaseAndExtent(a[0],start-a[1],b[0],end-b[1]);
    a[0].parentElement.scrollIntoView({block:'center'});
  }else notify('引用待重新关联');
 }
 back.hidden=false;
}
function edit(t,index=-1,r=null){
 const a=items[index]||{t,name:r?.text.slice(0,40)||'',tag:['人物','地点',r?'已埋设':'构思中'][t],links:[],refs:r?[r]:[]};
 const input=(label,key,value)=>`<label>${label}<input name="${key}" maxlength="80" value="${esc(value||'')}" ${key==='name'?'required':''}></label>`;
 dialog((index<0?'新建':'编辑')+types[t],`<form class="record-form">
 ${input(t?'名称':'姓名','name',a.name)}
 ${t===2?`<label>状态<select name="tag">${states.map(s=>option(s,s,s===a.tag)).join('')}</select></label><label>计划回收章<select name="plan">${chapterOptions(a.plan)}</select></label>`:input('别名','alias',a.alias)+input(t?'分类':'身份','tag',a.tag)}
 <label>${['人物小传','设定描述','线索说明'][t]}<textarea name="note">${esc(a.note||'')}</textarea></label>
 ${t===2?'':input(t?'补充说明':'动机与秘密','extra',a.extra)}
 <label>关联资料</label><div class="choices">${items.map((other,j)=>j===index?'':`<label><input type="checkbox" name="links" value="${j}" ${a.links.includes(j)?'checked':''}>${esc(other.name)}</label>`).join('')}</div>
 <div class="actions"><button type="button" data-act="close">取消</button><button class="primary">保存到示例</button></div></form>`);
 const form=modal.querySelector('form');
 form.onsubmit=e=>{
  e.preventDefault();const data=new FormData(form);
  const name=data.get('name').trim();
  if(!name){form.elements.namedItem('name').focus();return}
  const j=index<0?items.length:index;
  items[j]={...a,name,alias:data.get('alias'),extra:data.get('extra'),tag:data.get('tag').trim()||types[t],note:data.get('note'),plan:data.get('plan')?+data.get('plan'):null,links:data.getAll('links').map(Number)};
  items.forEach((o,k)=>{
   if(k===j)return;
   o.links=o.links.filter(x=>x!==j);if(items[j].links.includes(k))o.links.push(j);
  });
  modal.close();enter(t,j,true);
 };
}
function link(stage){
 const matches=items.map((a,i)=>({...a,i})).filter(a=>stage==='关联'?a.t!==2:a.t===2);
 if(!matches.length){notify('请先新建相关资料');return}
 dialog(stage==='关联'?'关联资料':stage+'伏笔',matches.map(a=>`<button class="ref" data-link="${a.i}">${seal(a.i)}${esc(a.name)}<small>${esc(a.tag)}</small></button>`).join(''));
 modal.querySelectorAll('[data-link]').forEach(b=>b.onclick=()=>{
  const i=+b.dataset.link,a=items[i],s=stage==='关联'?(a.t?'提及':'出场'):stage;
  if(!a.refs.some(r=>r.chapter===id&&r.text===draft&&r.stage===s))a.refs.push(ref(id,draft,s));
  if(a.t===2)a.tag=stage==='实际回收'?'已回收':'推进中';
  modal.close();enter(a.t,i,true);
 });
}
studio.onclick=e=>{
 const b=e.target.closest('button');if(!b)return;
 const d=b.dataset;
 if('exit'in d)exit();
 if('section'in d)enter(+d.section);
 if('record'in d){
  const i=+d.record,linked=items[i].t!==section;
  if(linked){query=filter='';listScroll=0}else listScroll=$('#records').scrollTop;
  section=items[i].t;current=i;render();
 }
 if('list'in d)$('#desk').classList.remove('show-detail');
 if('edit'in d)edit(section,current);
 if('new'in d)edit(section);
 if('ref'in d)jump(items[current].refs[+d.ref]);
};
function present(x,y,html){
 annotate.hidden=true;assist.innerHTML=html;assist.hidden=false;
 assist.style.left=Math.max(6,Math.min(innerWidth-assist.offsetWidth-8,x))+'px';
 assist.style.top=Math.max(6,Math.min(innerHeight-assist.offsetHeight-8,y))+'px';
}
prose.oncontextmenu=e=>{
 const s=getSelection();
 if(composing||body.classList.contains('focus')||!prose.contains(s.anchorNode)||!prose.contains(s.focusNode)||!s.toString().trim())return;
 e.preventDefault();capture();draft=s.toString().trim().replace(/\n\n/g,'\n');annotate.hidden=pop.hidden=true;
 const matches=items.flatMap((a,i)=>[a.name,...(a.alias||'').split(/[、，,]/)].includes(draft)?[i]:[]);
 present(e.clientX,e.clientY,`<small>创作辅助　「${esc(draft)}」</small>
 ${matches.map(i=>`<button data-quick="${i}">${icon('search')}速查 · ${esc(items[i].name)}</button>`).join('')}
 ${['新建人物','新建设定','埋设伏笔'].map((label,i)=>`<button data-create="${i}">${icon(icons[i])}${label}</button>`).join('')}
 <button data-stage="关联">${icon('clue')}关联已有资料</button><button data-stage="推进">${icon('beats')}推进伏笔</button><button data-stage="实际回收">${icon('check')}标记回收</button><button data-act="note">${icon('note')}添加批注</button>`);
};
assist.onmousedown=e=>e.preventDefault();
assist.onclick=e=>{
 const d=e.target.closest('button')?.dataset;if(!d)return;
 assist.hidden=true;
 if('quick'in d){
  const i=+d.quick,a=items[i];
  const rect=getSelection().getRangeAt(0).getBoundingClientRect();
  present(rect.left,rect.bottom+8,`<div class="quick"><div class="lineup">${seal(i)}<b>${esc(a.name)}</b><small>${esc(a.tag)}</small><span class="spacer"></span><button title="关闭" data-dismiss>${icon('close')}</button></div><p>${esc(a.note||'暂无说明')}</p><button data-full="${i}">打开完整档案${icon('arrow')}</button></div>`);
 }else if('full'in d)enter(items[+d.full].t,+d.full,true);
 else if('create'in d)edit(+d.create,-1,ref(id,draft,['出场','提及','埋设'][+d.create]));
 else if(d.stage)link(d.stage);
 else restore();
};
prose.addEventListener('compositionstart',()=>composing=true);
prose.addEventListener('compositionend',()=>composing=false);
document.addEventListener('selectionchange',()=>{if(studio.hidden&&!modal.open&&assist.hidden)capture()});
document.addEventListener('mousedown',e=>{
 if(e.target.closest('.creative-entry,.open-stats')){capture();e.preventDefault()}
 if(!assist.hidden&&!assist.contains(e.target))assist.hidden=true;
},true);
document.addEventListener('click',e=>{
 if(e.target.closest('.creative-entry'))enter(section);
 if(e.target.closest('.open-stats'))enter(3);
 if(e.target.closest('[data-id],[data-act=next],[data-act=books]'))back.hidden=true;
});
document.addEventListener('keydown',e=>{
 if(modal.open||e.isComposing)return;
 if(!studio.hidden){
  if(e.key==='Escape'){
   if(innerWidth<840&&$('#desk.show-detail'))$('#desk').classList.remove('show-detail');else exit();
  }
  if(e.key==='Escape'||e.ctrlKey||e.metaKey)e.stopImmediatePropagation();
 }else if(e.key==='Escape'&&!assist.hidden){assist.hidden=true;restore();e.stopImmediatePropagation()}
},true);
})();
