/* 从仓库根执行 node docs/creative/check.cjs。需可解析的 playwright。 */
const assert=require('node:assert/strict');
const {chromium}=require('playwright');
const path=require('node:path');
const {pathToFileURL}=require('node:url');
(async()=>{
 const browser=await chromium.launch({headless:true,channel:process.env.BROWSER_CHANNEL||'msedge'});
 const errors=[];
 try{
  const p=await browser.newPage({viewport:{width:1440,height:940},deviceScaleFactor:1.5});
  p.on('pageerror',err=>errors.push(err.message));
  p.setDefaultTimeout(4000);
  await p.goto(pathToFileURL(path.resolve(__dirname,process.argv[2]||'index.html')).href);
  const click=s=>p.locator(s).first().click();
  const select=async text=>{
   const point=await p.evaluate(text=>{
    const w=document.createTreeWalker(document.querySelector('#prose'),NodeFilter.SHOW_TEXT);
    let n;while(n=w.nextNode()){
     const ix=n.data.indexOf(text);if(ix<0)continue;
     n.parentElement.scrollIntoView({block:'center'});
     getSelection().setBaseAndExtent(n,ix+text.length,n,ix);
     const r=getSelection().getRangeAt(0).getBoundingClientRect();
     return [r.x+5,r.y+8];
    }
   },text);
   assert.ok(point,text);return point;
  };
  const selection=()=>p.evaluate(()=>[getSelection().toString(),getSelection().anchorOffset,getSelection().focusOffset,document.querySelector('#reader').scrollTop]);
  const menu=async text=>p.mouse.click(...await select(text),{button:'right'});
  await select('邮戳上的日期是明天');
  const pos=await selection();
  await click('.creative-entry');
  await click('.pills [data-record="3"]');
  assert.equal(await p.innerText('#detail h1'),'北岸灯塔');
  await click('[data-exit]');assert.deepEqual(await selection(),pos);
  await menu('林澈');await click('[data-quick]');await click('[data-dismiss]');
  assert.equal((await selection())[0],'林澈');
  await menu('邮戳上的日期是明天');await click('[data-create="2"]');
  await p.fill('input[name=name]','信的日期');
  await p.selectOption('[name=plan]','7');
  await click('.record-form .primary');
  assert.equal(await p.innerText('#detail h1'),'信的日期');
  await click('[data-ref]');assert.equal((await selection())[0],'邮戳上的日期是明天');
  await click('.return-link');assert.equal(await p.inputValue('#plan'),'7');
  await click('[data-exit]');await click('[data-id="7"]');
  await menu('松脂和旧书');await click('[data-stage="实际回收"]');await click('[data-link="9"]');
  assert.equal(await p.innerText('.title-block small'),'已回收');
  assert.equal(await p.inputValue('#plan'),'7');
  await click('[data-exit]');await click('[data-act=focus]');
  assert.ok(await p.isHidden('.creative-entry'));
  await p.keyboard.press('Escape');await click('.open-stats');
  assert.equal(await p.locator('.heat [data-day]').count(),365);
  const alignment=await p.evaluate(()=>[...document.querySelectorAll('.weekdays small')].map((el,i)=>{
   const r=el.getBoundingClientRect(),b=document.querySelector('.heat button[style^="grid-row:'+(i+2)+';"]').getBoundingClientRect();
   return Math.abs(r.y+r.height/2-b.y-b.height/2);
  }));
  assert.ok(Math.max(...alignment)<1);
  await p.selectOption('#range','custom');await p.fill('#from','2026-12-16');await p.fill('#to','2026-12-20');
  assert.equal(await p.innerText('.metric-strip b:first-of-type').catch(()=>''),'+2,600');
  const allDays=()=>p.locator('[data-day]').evaluateAll(els=>els.map(el=>el.title));
  const daily=await allDays();assert.deepEqual(daily.map(v=>v.split('　').pop()),['净增 +1,000 字','净增 +1,800 字','净增 0 字','净增 -200 字','无记录']);
  assert.equal(await p.isChecked('#show-loss'),false);
  assert.equal(await p.locator('.legend .neg').count(),0);
  await click('.cell.neg');await click('#show-loss');
  assert.equal(await p.locator('.legend .neg').count(),1);
  assert.equal(await p.innerText('.metric-strip b:first-of-type'),'+2,600');
  await click('[data-mode=bars]');
  assert.ok(await p.isChecked('#show-loss'));
  await click('#show-loss');
  assert.equal(await p.locator('.bars .neg').evaluate(b=>getComputedStyle(b,'::before').display),'none');
  await click('#show-loss');
  assert.deepEqual(await allDays(),daily);
  assert.match(await p.innerText('#day-detail'),/-200/);
  await p.selectOption('#scope','all');await click('[data-mode=heat]');
  assert.equal(await p.inputValue('#scope'),'all');
  assert.match(await p.innerText('#day-detail'),/12-19/);
  await p.locator('[data-day][aria-pressed=true]').press('ArrowUp');
  assert.match(await p.innerText('#day-detail'),/12-18/);
  await p.selectOption('#range','365');await p.selectOption('#appearance','night');
  for(const width of [1280,1024,840,780,480,375]){
   await p.setViewportSize({width,height:800});
   await p.waitForTimeout(80);
   assert.ok(await p.evaluate(()=>document.body.scrollWidth<=innerWidth&&document.querySelector('#report').scrollWidth<=document.querySelector('#report').clientWidth+1),String(width));
  }
  await click('[data-mode=bars]');await click('[data-section="0"]');await click('[data-record="0"]');
  assert.ok(await p.isVisible('.back-list'));await click('.back-list');
  assert.ok(await p.isVisible('#catalog'));
  await p.reload();await click('.creative-entry');await click('[data-section="3"]');
  assert.ok(await p.isVisible('.bars'));assert.ok(await p.isChecked('#show-loss'));
  assert.deepEqual(errors,[]);
  console.log('PASS　选区与返回、速查、伏笔跨章回收、统计双视图、日期排列、窄窗及视图偏好');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
