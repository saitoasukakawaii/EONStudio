const fs=require('fs'),vm=require('vm'),assert=require('assert');
const html=fs.readFileSync(process.argv[2],'utf8');
const s=html.split('<script>')[1].split('</script>')[0];
class Node{
 constructor(){this.els={};this.children=[];this.classList={toggle(){}}}
 setAttribute(k,v){this[k]=String(v)}
 appendChild(n){this.children.push(n)}
 set innerHTML(v){this._h=v;this.els={}}
 get innerHTML(){return this._h}
 getBoundingClientRect(){return {left:0,width:524}}
 querySelector(k){return this.els[k]||(this.els[k]=new Node())}
}
const ids=Object.fromEntries([...html.matchAll(/ id="(\w+)"/g)].map(m=>[m[1],new Node()]));
const document={getElementById:id=>ids[id],createElement:()=>new Node()};
vm.runInNewContext(s,{document});
const b=ids.choose.children;assert.equal(b.length,6);
let count=0;
for(let i=0;i<6;i++){
 b[i].onclick();assert(ids.desc.textContent.startsWith('刚度 '+i+' '));
 for(const fig of Object.values(ids)){
   if(!fig.els.svg)continue;
   const a=fig.els.svg,m=fig.els['.legend'].children;
   assert(!/NaN|undefined|Infinity/.test(a.innerHTML));assert(a.innerHTML.includes('<path'));
   a.onpointermove({clientX:200});assert.match(fig.els.output.textContent,/\d\.\d+/);
   a.onpointerleave();const x=a.innerHTML;m[0].onclick();assert.notEqual(a.innerHTML,x);m[0].onclick();assert.equal(a.innerHTML,x);count++;
 }
}
assert.equal(count,108);console.log(count,'chart and selector checks passed');

