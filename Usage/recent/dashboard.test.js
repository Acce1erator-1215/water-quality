import test from "node:test";
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {runInNewContext} from "node:vm";
import {protection,recordReport,background} from "./quota.js";
const code=readFileSync(new URL("../public/dashboard.js",import.meta.url),"utf8");
const html=readFileSync(new URL("../public/index.html",import.meta.url),"utf8");
function harness(){
  const create=()=>({dataset:{},setAttribute(){},style:{setProperty(){}},children:[],
    append(...nodes){this.children.push(...nodes);},replaceChildren(...nodes){this.children=nodes;}});
  const elements=Object.fromEntries(Array.from(html.matchAll(/id="([^"]+)"/g),m=>[m[1],create()]));
  let service;
  const app={countFormat:new Intl.NumberFormat("zh-TW"),document:{getElementById:id=>elements[id],
    querySelector:()=>create(),createElement:create},fetch:async()=>({ok:true,json:async()=>service}),AbortSignal};
  runInNewContext(code.slice(code.indexOf("function completion(d)")).replace("} catch {","} catch (e) {throw e;"),app);
  return async d=>{service=d;await app.refreshCloud(new AbortController().signal);return elements;};
}

test("Actual account and estimated background totals share units but retain separate meters and status",async()=>{
  const render=harness();
  const at=400*86400+2000;
  const budget={date:400,reads:345,writes:1250,requests:200,gbSeconds:40};
  const data={at,target:100000,enrolled:70000,batch:8,updated:at,scanning:true,refreshed:99,checked:500,
    speed:520,lastAdded:at,budget,limits:background,elapsed:300,dailyWrites:5,
    daily:{done:1000,remaining:69000,overdue:[5,4,1],unknown:0,speed:7600,start:at-2000,deadline:at+62800}};
  for(const [writes,expect] of [[12000,"正常排程"],[70000,"降低建檔"],[80000,"暫停建檔"],[85000,"逾期"],[90000,"背景暫停"]]){
    const report=recordReport(null,{at,through:at,usage:{...budget,writes}},at);
    const quota=protection({budget},report,at);
    const ui=await render({...data,quota});
    assert.ok(ui["quota-mode"].textContent.includes(expect));
    const rows=ui.quotas.children;
    assert.equal(rows.length,4);
    const [,actual,estimated,corrected]=rows[1].children;
    assert.equal(corrected.children[3].value,quota.effective.writes);
    assert.equal(corrected.children[3].max,100000);
    assert.match(corrected.children[0].textContent,/校正後用量/);
    assert.equal(actual.children[3].value,writes);
    assert.equal(estimated.children[3].value,1250);
    assert.equal(actual.children[3].max,100000);
    assert.equal(estimated.children[2].textContent,"1.25%");
    if(writes>=80000)assert.equal(ui["cloud-eta"].textContent,"建檔暫停");
    if(writes===90000)assert.equal(ui["daily-speed"].textContent,"—");
  }
  const ui=await render({...data,quota:protection({budget},null,at)});
  assert.equal(ui.quotas.children[0].children[1].children[1].textContent,"等待資料");
  assert.equal(ui.quotas.children[0].children[1].children[3].hidden,true);
  assert.match(ui["quota-mode"].textContent,/等待當日用量/);
  assert.equal(ui.quotas.children[0].children[3].children[3].hidden,true);
  const last=recordReport(null,{at,through:at,usage:budget},at);
  const delayed=await render({...data,quota:protection({budget},last,at+601)});
  assert.match(delayed.quotas.children[0].children[3].children[0].textContent,/保守估算/);
});
