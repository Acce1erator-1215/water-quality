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
const {Population,target} = await import("./population.js");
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
      const rows = db.prepare(query).all(...params.map(v=>v instanceof ArrayBuffer ? new Uint8Array(v) : v));
      return {toArray:()=>rows,one:()=>rows[0]};
    }},
    put(key,value) {this[key]=value;}, get(key) {return this[key];}, delete(key) {delete this[key];},
    setAlarm(value) {this.next=value;}, getAlarm() {return this.next;}, deleteAlarm() {this.next=null;}
  };
  const removed=[];
  const instance = new PlayerHistory({storage},{POPULATION:{getByName:()=>({remove:id=>removed.push(id)})}});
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
  const watched = await instance.fetch(request("asia/123?days=30&watch=1"));
  assert.equal(watched.status,204);
  assert.equal(await watched.text(),"");
  assert.equal(calls,4);
  // Migrate a real v1 table on the next successful alarm.
  db.exec("DELETE FROM history");
  db.prepare("INSERT INTO history VALUES(?,?)").run(first.captured,JSON.stringify(first.rows));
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
  const enrollment = await instance.fetch(request("asia/123?days=30&watch=1"));
  assert.equal(enrollment.status,204);
  const before = calls;
  now = storage.next/1000;
  await instance.alarm();
  assert.equal(calls,before+1);
  assert.equal((await read()).rows[0][6],3600);
  const commit=async()=>instance.commitDaily("123",await (await import("./collect.js")).collect("asia","123",true),now,false);
  assert.equal(await commit(),"ok");
  assert.equal(storage.next,null);
  now+=day;battles++;
  assert.equal(await commit(),"ok");
  const {readArchive}=await import("./archive.js");
  const headers=(await readArchive(storage.sql)).rows.filter(r=>r[0]===0);
  assert.equal(headers[0][2],battles);
  now+=day;
  assert.equal(await instance.commitDaily("123","same",now,false,headers),"ok");
  assert.equal((await read()).rows[0][2],battles);
  now+=day;hidden=true;
  assert.equal(await commit(),"skip");
  assert.equal(await readArchive(storage.sql),undefined);
});


test("Rolling history restores additions, removals and unchanged days without duplicating counters",async () => {
  const {append,select,pack} = await import("./archive.js");
  let archive;
  const days = [];
  for (let n=1;n<=40;n++) {
    const rows = [[0,0,100+n],[55,0,1],...(n%2 ? [[56,1,20+n]] : [[57,2,2]])];
    days[n] = rows;
    archive = append(archive,n*day,rows);
  }
  assert.equal(archive.previous.length,31);
  for (let n=9;n<=40;n++) {
    const old = select(archive,n*day);
    assert.equal(old.captured,n*day);
    assert.deepEqual(old.rows,days[n]);
  }
  assert.equal(select(archive,41*day).captured,null);
  archive = append(archive,41*day,archive.rows);
  assert.deepEqual(archive.previous[0][1],[]);
  assert.ok((await pack(archive)).byteLength < JSON.stringify(archive).length);
});

test("Clan seeding only accepts recent public accounts with real PvP battles", async () => {
  const {candidates} = await import("./candidates.js");
  const now = day * 400;
  const row = {id:17,last_battle_time:now-day,is_hidden_statistics:false,battles_count:1};
  assert.deepEqual(candidates([
    row, {...row,id:18,last_battle_time:now},
    {...row,is_hidden_statistics:true}, {...row,is_hidden_statistics:undefined},
    {...row,last_battle_time:now-31*day}, {...row,last_battle_time:now+1},
    {...row,id:0}, {...row,is_press:true}, {...row,is_banned:true}, {...row,battles_count:0}
  ],now),[18,17]);
});

test("Asia coordinator counts successful unique baselines, stops at target and replaces removals",async t=>{
  const db=new DatabaseSync(":memory:");
  t.after(()=>db.close());
  const sql={exec(query,...args) {
    const values=db.prepare(query).all(...args);
    return {one:()=>values[0],toArray:()=>values};
  }};
  let now=400*day, throttle=false;
  t.mock.method(Date,"now",()=>now*1000);
  t.mock.method(globalThis,"fetch",async url=>{
    if(url.includes("vortex.")){
      const id=url.split("/accounts/")[1].split("/")[0];
      const pvp={battles_count:1,wins:1,damage_dealt:500,frags:0,original_exp:200,planes_killed:2};
      const statistics=url.includes("/ships/") ? {555:{pvp}} : {pvp,pvp_solo:{},pvp_div2:{},pvp_div3:{}};
      return Response.json({status:"ok",data:{[id]:{statistics}}});
    }
    return Response.json(url.includes("search") ?
    {clans:[{id:11,is_hidden_by_account:false,table_fields:{average_battles_daily:4}}]} :
    {status:"ok",items:Array.from({length:40},(_,i)=>({id:101+i,is_hidden_statistics:false,battles_count:10,last_battle_time:now-10}))});});
  const stub={async commitDaily(id){return throttle?"throttle":id==="102"?"skip":"ok";}};
  const env={HISTORY:{getByName(key){assert.match(key,/^v1\/asia\//);return stub;}}};
  let alarm=null;
  const storage={sql,getAlarm:()=>alarm,setAlarm:at=>{alarm=at;}};
  const cohort=new Population({storage},env);
  await cohort.ensureScheduled();
  assert.equal(alarm,now*1000+1000);
  await Promise.all([cohort.alarm(),cohort.tick()]);
  assert.equal(alarm,now*1000+15000);
  assert.equal(cohort.status().enrolled,5);
  now+=60;
  const restarted=new Population({storage},env);
  await restarted.tick();
  assert.equal(restarted.status().enrolled,11);
  await restarted.remove(101);await restarted.remove(101);
  assert.equal(restarted.status().enrolled,10);
  now+=60;throttle=true;await restarted.tick();
  assert.ok(restarted.status().pausedUntil>now);
  throttle=false;now+=60;await restarted.tick();
  assert.equal(restarted.status().enrolled,10);
  db.prepare("UPDATE progress SET size=?").run(target-1);
  now+=360;await restarted.tick();
  assert.equal(restarted.status().enrolled,40000);
  const last=restarted.status().checked;
  alarm=null;
  now+=60;await restarted.alarm();
  assert.ok(alarm>now*1000);
  assert.equal(restarted.status().checked,last);
  now=Math.floor(alarm/1000);
  await restarted.alarm();
  assert.equal(restarted.status().refreshed,6);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM blocks").get().n,1);
  now+=day;
  await restarted.alarm();
  assert.equal(restarted.status().refreshed,6);
  assert.deepEqual(restarted.status().limits,{writes:90000,requests:90000,gbSeconds:11700});
  for (const [key,value] of Object.entries(restarted.status().limits)) {
    db.prepare("UPDATE progress SET cursor=json_set(cursor,'$.pausedUntil',null,'$.budget.writes',0,'$.budget.requests',0,'$.budget.gbSeconds',0,?,?)").run("$.budget."+key,value-1);
    now+=60;
    await restarted.alarm();
    assert.equal(restarted.status().refreshed,6);
    assert.ok(restarted.status().pausedUntil>now);
  }
  now+=60;
  await restarted.alarm();
  assert.equal(restarted.status().refreshed,6);
  assert.ok(restarted.status().pausedUntil>now);
});
