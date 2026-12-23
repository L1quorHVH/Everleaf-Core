/* 固定演示日，按 UTC 日序生成可重复的示例，不读取机器上的稿库。 */
const writingStats=(()=>{
 const day=86400000,today=Date.UTC(2026,11,23)/day,first=today-364;
 const date=n=>new Date(n*day),iso=n=>date(n).toISOString().slice(0,10);
 const monday=n=>n-(date(n).getUTCDay()+6)%7;
 const signed=v=>v==null?'无记录':(v>0?'+':'')+fmt(v);
 const format=n=>iso(n).slice(5).replace('-','/');
 const label=n=>iso(n)+'　周'+'日一二三四五六'[date(n).getUTCDay()];
 const key='everleaf-creative-demo-view';
 let showLoss=false,mode='heat',scope='book',selected=today,range='365',start=first,end=today;
 try{showLoss=localStorage.getItem(key+'-loss')==='1';if(localStorage.getItem(key)==='bars')mode='bars'}catch{}
 function samples(n,k){
  const ago=today-n;
  if(!ago)return k===0||books[k].change||(k===activeBook&&delta)?(k?0:1286)+(k===activeBook?delta:books[k].change||0):null;
  if(k>1)return null;
  if(!k&&ago<=7)return [null,620,896,null,-200,0,1800,1000][ago];
  const seed=Math.abs(Math.sin(n*17.211+k*105.93)*43758.5453)%1;
  if(seed<(k ? .82 : .32))return null;
  return seed>.965?-Math.round(850*seed-550):seed>.93?0:Math.round(10+Math.pow(seed,4)*4380);
 }
 function record(n){
  const rows=books.flatMap((b,k)=>{
   if(scope==='book'&&k!==activeBook)return [];
   const v=samples(n,k);return v==null?[]:[{k,v}];
  });
  const v=rows.length?rows.reduce((s,r)=>s+r.v,0):null;
  const tone=v==null?'none':v<0?'neg':v===0?'zero':v<500?'l1':v<1000?'l2':v<2000?'l3':'l4';
  return {n,v,tone,rows};
 }
 const opt=(k,name,val)=>`<option value="${k}" ${k===val?'selected':''}>${esc(name)}</option>`;
 function tile(r,style=''){
  const title=label(r.n)+'　'+(r.v==null?'无记录':'净增 '+signed(r.v)+' 字');
  return `<button data-day="${r.n}" class="cell ${r.tone}" style="${style}" title="${title}" aria-label="${title}" aria-pressed="${r.n===selected}" tabindex="${r.n===selected?0:-1}"></button>`;
 }
 function heat(data){
  const from=monday(start),cols=(monday(end)-from)/7+1;
  let html='',prev;
  for(let i=0;i<cols;i++){
   const n=Math.max(start,from+i*7),m=date(n).getUTCMonth()+1;
   if(m!==prev&&(i===0||cols-i>1)&&!(i===0&&cols>1&&date(from+7).getUTCMonth()+1!==m)){
    html+=`<small style="grid-row:1;grid-column:${i+1}">${m}月</small>`;
   }
   prev=m;
  }
  for(let i=from;i<from+cols*7;i++){
   const style=`grid-row:${(i-from)%7+2};grid-column:${Math.floor((i-from)/7)+1}`;
   if(i>=start&&i<=end)html+=tile(data[i-start],style);
   else if(i>today)html+=`<i class="cell future" title="未来日期" style="${style}"></i>`;
  }
  return `<div class="heat-wrap"><div class="weekdays">${[...'一二三四五六日'].map((w,i)=>`<small style="grid-row:${i+2}">周${w}</small>`).join('')}</div><div class="scroller"><div class="heat" style="--cols:${cols}">${html}</div></div></div>`;
 }
 function bars(data){
  const top=Math.ceil(Math.max(1000,...data.map(r=>r.v))/500)*500;
  const low=showLoss?Math.ceil(Math.max(500,...data.map(r=>-r.v))/500)*500:0;
  const y=v=>(top-v)/(top+low)*100;
  return `<div class="chart"><div class="ticks"><small>${fmt(top)}</small><small style="top:${y(0)}%">0</small>${low?`<small>−${fmt(low)}</small>`:''}</div>
  <div class="scroller"><div class="bars" style="--base:${y(0)}%;--count:${data.length}">${data.map((r,i)=>tile(r,`--y:${y(Math.max(0,r.v))}%;--h:${Math.abs(r.v)/(top+low)*100}%`)).join('')}</div>
  <div class="dates" style="--count:${data.length}">${data.map((r,i)=>`<small>${i%5===0?format(r.n):''}</small>`).join('')}</div></div></div>`;
 }
 function display(host,jump){
  const data=Array.from({length:end-start+1},(_,i)=>record(start+i));
  const sum=data.reduce((s,r)=>s+(r.v||0),0);
  const active=data.filter(r=>r.v!=null).length;
  let streak=0;
  for(let i=data.length-1;i>=0&&data[i].v!=null;i--)streak++;
  const metrics=[['区间净增',active?signed(sum):'无记录','字'],['创作天数',active,'天'],['截至期末连续创作',streak,'天'],['日均净增',active?signed(Math.round(sum/active)):'—','字']];
  host.innerHTML=`<main class="stats-page"><div class="lineup report-heading"><h1>写作统计</h1><span class="spacer"></span>
   <select id="scope" aria-label="作品范围">${opt('book',books[activeBook].title,scope)}${opt('all','示例书架 · 全部作品',scope)}</select>
   <select id="range" aria-label="日期范围">${[['1','今日'],['week','本周'],['30','近 30 天'],['365','近一年'],['custom','自选日期']].map(([v,s])=>opt(v,s,range)).join('')}</select></div>
   <div class="lineup period">${range==='custom'?`<input aria-label="开始日期" id="from" type="date" value="${iso(start)}" min="${iso(first)}" max="${iso(end)}"> 至 <input aria-label="结束日期" id="to" type="date" min="${iso(start)}" max="${iso(today)}" value="${iso(end)}">`:iso(start)+'　至　'+iso(end)}　·　示例数据</div>
   <div class="metric-strip">${metrics.map(([name,v,u])=>`<div><small>${name}</small><div><b>${v}</b> <small>${v==='无记录'||v==='—'?'':u}</small></div></div>`).join('')}</div>
   <section class="daily ${showLoss?'':'hide-loss'}"><div class="lineup plot-tools"><h3>${icon('stats')}每日净增</h3><span class="spacer"></span><label class="loss-toggle" title="只影响图表，合计和每日明细保留真实净增"><input type="checkbox" role="switch" id="show-loss" ${showLoss?'checked':''}>显示净减</label><div class="seg">${[['heat','热力图'],['bars','柱状图']].map(([v,s])=>`<button data-mode="${v}" aria-pressed="${mode===v}">${s}</button>`).join('')}</div></div>
   ${mode==='heat'?heat(data):bars(data)}
   <div class="legend">${[['none','无记录'],['zero','修订 0'],['neg','净减'],['l1','1–499'],['l2','500–999'],['l3','1,000–1,999'],['l4','≥2,000'],['future','未来']].filter(([k])=>(mode==='heat'||k!=='future')&&(showLoss||k!=='neg')).map(([k,v])=>`<span><i class="cell ${k}"></i>${v}</span>`).join('')}</div></section>
   <div id="day-detail" aria-live="polite"></div>
   <details><summary>${scope==='all'?'作品概览':'分章概览'} · 当前示例正文</summary>${(scope==='all'?books:chapters).map((a,i)=>`<div class="lineup">${esc(a.title||no(i+1)+'　'+a.name)}<span class="spacer"></span>${fmt(a.chapters?a.chapters.reduce((s,c)=>s+count(c.body),0):count(a.body))} 字</div>`).join('')}</details>
   <small class="explain">日均按有编辑记录的天数计算。历史统计为演示数据，与节选正文的字数分别展示。</small></main>`;
  function select(n,focus=false){
   selected=n;
   const r=data[n-start],known=n===today-6&&scope==='book'&&!activeBook;
   const box=$('#day-detail');
   box.innerHTML=`<div class="lineup"><h3>${label(n)}</h3><span class="spacer"></span><button data-step="-1" title="前一天" ${n===start?'disabled':''}>${icon('back')}</button><button data-step="1" title="后一天" ${n===end?'disabled':''}>${icon('arrow')}</button></div>
   ${r.v==null?'<p class="muted">当天没有创作记录。</p>':`<div class="meta"><b>净增 ${signed(r.v)} 字</b><span>输入　${known?'3,000 字':'未记录'}</span><span>粘贴　${known?'0 字':'未记录'}</span><span>时长　未记录</span></div>
   ${r.rows.map(({k,v})=>{
    const ch=k===0&&n===today?6:null;
    const canJump=ch!=null&&k===activeBook;
    const tag=canJump?'button':'div';
    return `<${tag} class="ref" ${canJump?'data-chapter="6"':''}><b>${esc(books[k].title)}</b><span>${ch==null?'章节明细未记录':'第七章　潮水带回的信'}</span><i class="spacer"></i>${signed(v)} 字${canJump?icon('arrow'):''}</${tag}>`;
   }).join('')}`}`;
   host.querySelectorAll('[data-day]').forEach(b=>{const on=+b.dataset.day===n;b.setAttribute('aria-pressed',on);b.tabIndex=on?0:-1});
   const el=host.querySelector(`[data-day="${n}"]`);
   if(focus)el.focus({preventScroll:true});
   const sc=el.closest('.scroller'),rect=el.getBoundingClientRect(),area=sc.getBoundingClientRect();
   if(rect.left<area.left+4||rect.right>area.right-4)sc.scrollLeft+=rect.left-area.left-area.width/2;
  }
  select(selected);
  host.onclick=e=>{
   const b=e.target.closest('button');if(!b)return;
   const d=b.dataset;
   if(d.mode){
    mode=d.mode;try{localStorage.setItem(key,mode)}catch{}
    display(host,jump);host.querySelector(`[data-mode="${mode}"]`).focus({preventScroll:true});
   }
   if(d.day)select(+d.day);
   if(d.step)select(selected+Number(d.step));
   if(d.chapter)jump({chapter:+d.chapter,text:''});
  };
  host.onkeydown=e=>{
   if(!e.target.dataset.day)return;
   const stride=mode==='heat'?7:1;
   const change={ArrowLeft:-stride,ArrowRight:stride,ArrowDown:1,ArrowUp:-1}[e.key];
   if(change){e.preventDefault();select(Math.max(start,Math.min(end,selected+change)),true)}
  };
  host.onchange=e=>{
   const v=e.target.value;
   if(e.target.id==='show-loss'){
    showLoss=e.target.checked;
    try{localStorage.setItem(key+'-loss',showLoss?'1':'0')}catch{}
    display(host,jump);$('#show-loss').focus({preventScroll:true});return;
   }
   if(e.target.id==='scope')scope=v;
   if(e.target.id==='range'){
    range=v;if(v!=='custom'){end=today;start=v==='week'?monday(today):today-Number(v)+1}
   }
   if(['from','to'].includes(e.target.id)&&v&&e.target.validity.valid){
    if(e.target.id==='from')start=Date.parse(v)/day;else end=Date.parse(v)/day;
   }
   selected=Math.min(end,Math.max(start,selected));display(host,jump);
  };
 }
 window.addEventListener('resize',()=>{
  const cell=document.querySelector('#report [data-day][aria-pressed=true]');
  if(cell&&cell.offsetWidth)cell.scrollIntoView({block:'nearest',inline:'nearest'});
 });
 return display;
})();
