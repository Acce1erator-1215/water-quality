import test from "node:test";
import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import { DatabaseSync } from "node:sqlite";
import { parseRequest, boundary, day } from "./collect.js";

// Run the same fetch/alarm methods against an in-memory SQLite store and a controlled clock.
const hooks = registerHooks({resolve(specifier,context,next) {
  return specifier === "cloudflare:workers"
    ? {shortCircuit:true,url:"data:text/javascript,export class DurableObject {}"}
    : next(specifier,context);
}});
const {PlayerHistory} = await import("./worker.js");
hooks.deregister();

const request = (path = "asia/123?days=1") => new Request("https://example.org/v1/"+path,{method:"POST"});

test("Accept only supported regions, numeric IDs and windows", () => {
  for (const invalid of ["asia/0?days=1","asia/123?days=31","asia/123","test/123?days=7","na/1234a?days=1"])
    assert.equal(parseRequest(request(invalid)),null);
  assert.equal(parseRequest(request("eu/123?days=0")).days,30);
  for (const [realm,hour] of [["asia",21],["na",10],["eu",5]]) {
    assert.equal(boundary(realm,day + hour*3600-1),hour*3600);
    assert.equal(boundary(realm,day + hour*3600),day + hour*3600);
  }
});

test("Shared counters, nightly capture, retries, privacy and expiry", async t => {
  const db = new DatabaseSync(":memory:");
  t.after(()=>db.close());
  const storage = {
    sql:{exec(query,...params) {
      const rows = db.prepare(query).all(...params);
      return {toArray:()=>rows,one:()=>rows[0]};
    }},
    put(key,value) {this[key]=value;}, get(key) {return this[key];}, delete(key) {delete this[key];},
    setAlarm(value) {this.next=value;}, getAlarm() {return this.next;}, deleteAlarm() {this.next=null;}
  };
  const instance = new PlayerHistory({storage},{});
  let now = 400*day, battles = 2, hidden = false, skew = 0, calls = 0;
  t.mock.method(Date,"now",()=>now*1000);
  t.mock.method(globalThis,"fetch",async url=>{
    calls++;
    assert.ok(url.startsWith("https://vortex.worldofwarships.asia/api/accounts/123/"));
    const stats = {battles_count:battles,wins:1,damage_dealt:1000,original_exp:1200*battles,planes_killed:3*battles,frags:1};
    const mode = url.split("/ships/")[1]?.split("/")[0];
    const statistics = mode ? {555:{[mode]:{...stats,battles_count:battles+skew,frags:2}}}
      : {pvp:stats,pvp_solo:stats,pvp_div2:{},pvp_div3:{}};
    return Response.json({status:"ok",data:{123:{statistics,hidden_profile:hidden}}});
  });
  const read = async path => (await instance.fetch(request(path))).json();
  const [first,same] = await Promise.all([read(),read()]);
  assert.deepEqual(first,same);
  assert.equal(calls,3);
  assert.deepEqual(first.rows[0],[0,0,2,1,1000,1,2400,6]);
  assert.equal((await read()).captured,first.captured);
  assert.equal(calls,4);
  battles++; now = first.next; skew = 1;
  await instance.alarm();
  assert.equal(storage.next,(now+3600)*1000);
  now+=3600; skew=0;
  await instance.alarm();
  assert.equal(storage.profile.requested,first.captured);
  now=first.captured+day+1;
  assert.equal((await read()).rows[0][6],3600);
  assert.equal((await read("asia/123?days=7")).rows[0][7],6);
  hidden = true;
  assert.equal((await instance.fetch(request())).status,404);
  assert.equal(storage.next,null);
  hidden = false;
  assert.equal((await read("asia/123?days=7")).captured,now);
  now+=31*day;
  await instance.alarm();
  assert.equal(storage.profile,undefined);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM history").get().n,0);
});
