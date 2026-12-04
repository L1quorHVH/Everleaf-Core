import {readFile, writeFile} from 'node:fs/promises';
// 数据夹具生成器，仅开发时运行。固定种子，直接调用未修改的上游源码。
const source = await readFile(new URL('./upstream.js', import.meta.url), 'utf8');
const {generateKeyBetween} = await import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);
let state = 20261201;
const random = max => { state = (Math.imul(state, 1664525) + 1013904223) >>> 0; return state % max; };
const vectors = [];
const keys = [];
const add = (a, b) => {
  const key = generateKeyBetween(a, b);
  vectors.push({a, b, key});
  return key;
};
for (let i = 0; i < 1000; i++) {
  const at = random(keys.length + 1);
  keys.splice(at, 0, add(keys[at - 1] ?? null, keys[at] ?? null));
}
let before = null;
let after = null;
for (let i = 0; i < 200; i++) { before = add(null, before); after = add(after, null); }
let right = 'a1';
for (let i = 0; i < 200; i++) right = add('a0', right);
for (const [a, b] of [['Zz', 'a0'], ['az', 'b00'], ['Zz', null], [null, 'a0V'], ['a0', 'a0V'], ['a0V', 'a1']]) add(a, b);
await writeFile(new URL('./vectors.json', import.meta.url), JSON.stringify(vectors, null, 2) + '\n');
console.log(`Generated ${vectors.length} upstream vectors`);
