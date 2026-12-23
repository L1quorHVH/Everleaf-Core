/* 生成独立评审稿，沿用原有字体授权与灯塔插画。 */
const fs=require('node:fs'),path=require('node:path');
const read=f=>fs.readFileSync(path.resolve(__dirname,f),'utf8');
const data=f=>fs.readFileSync(path.resolve(__dirname,f)).toString('base64');
const fonts=read('../avalonia/serif.css').replace(/url\('([^']+)'\)/g,(_,url)=>
 'url(data:font/woff2;base64,'+data('../avalonia/'+url)+')');
const css=fonts+read('../avalonia/studio.css').replaceAll('url(coast.png)','var(--coast)')+read('creative.css');
const coast=':root{--coast:url(data:image/png;base64,'+data('../avalonia/coast.png')+')}';
const license=read('../legacy-winui/界面方案/fonts/OFL.txt').replaceAll('&','&amp;').replaceAll('<','&lt;');
const html=read('index.html')
 .replace(/<link rel="stylesheet".*?<\/head>/,()=>'<style>'+coast+css+'</style></head>')
 .replace(/<script src="([^"]+)"><\/script>/g,(_,file)=>'<script>'+read(file)+'</script>')
 .replace('</body>',()=>'<template id="NotoSerifSC-license">'+license+'</template></body>');
const target=path.resolve(__dirname,'../../artifacts/Everleaf-0.4-创作空间.html');
fs.mkdirSync(path.dirname(target),{recursive:true});
fs.writeFileSync(target,html);
console.log(target,fs.statSync(target).size);
