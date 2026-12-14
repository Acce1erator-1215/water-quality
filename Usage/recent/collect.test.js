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
const {PlayerHistory,Groups,default:worker} = await import("./worker.js");
const {Population,target,apiQueue} = await import("./population.js");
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

test("Roster timeout rotates the clan without dropping pending candidates",async ()=>{
  const s={queue:[[5,100]],clans:[11,12]};
  const api={get:async()=>{throw new DOMException("timeout","AbortError");}};
  for(const id of [11,12,11,12]){
    assert.equal(s.clans[0],id);
    await assert.rejects(Population.prototype.fillQueue(s,100,api),{name:"AbortError"});
  }
  assert.deepEqual(s.clans,[]);
  assert.deepEqual(s.queue,[[5,100]]);
});

test("A slow clan search retries smaller pages without skipping the cursor",async ()=>{
  const s={queue:[],clans:[],failures:2,offset:3400};
  const api={get:async(url,ms)=>{
    assert.equal(ms,20000);
    assert.match(url,/limit=25.*offset=3400/);
    throw new DOMException("timeout","TimeoutError");
  }};
  await assert.rejects(Population.prototype.fillQueue(s,100,api),{name:"TimeoutError"});
  assert.equal(s.offset,3400);
  assert.equal(s.rosterStage,"search");
});

// SQLite with real transactions and gzip, mocked only at the network/RPC boundary.
function memory(t){
  const db=new DatabaseSync(":memory:");
  t.after(()=>db.close());
  return {db,sql:{exec(query,...args){
    const values=db.prepare(query).all(...args.map(v=>v instanceof ArrayBuffer?new Uint8Array(v):v));
    return {one:()=>values[0],toArray:()=>values};
  }},transactionSync(fn){
    db.exec("BEGIN");
    try{const result=fn();db.exec("COMMIT");return result;}
    catch(e){db.exec("ROLLBACK");throw e;}
  },getAlarm(){return this.alarm??null;},setAlarm(v){this.alarm=v;},deleteAlarm(){this.alarm=null;},
  get(k){return this[k];},put(k,v){this[k]=v;},delete(k){delete this[k];}};
}
function rowsFor(id,n){
  const stat=[n,Math.floor(n/2),id*20+n*23000,n-1,n*1251,n*4];
  return [0,1].flatMap(mode=>[[0,mode,...stat],[id+500,mode,...stat]]);
}
function mockNetwork(t,control){
  t.mock.method(globalThis,"fetch",async url=>{
    if(url.includes("vortex.")){
      if(control.missing) return Response.json({status:"not_found"});
      const id=Number(url.split("/accounts/")[1].split("/")[0]);
      if(control.failId===id) throw new DOMException("timeout","AbortError");
      if(control.rate) return new Response(null,{status:429});
      if(control.hide===id) return Response.json({status:"ok",data:{[id]:{hidden_profile:true}}});
      const [, ,battles_count,wins,damage_dealt,frags,original_exp,planes_killed]=rowsFor(id,control.n)[0];
      const pvp={battles_count,wins,damage_dealt,frags,original_exp,planes_killed};
      const mode=url.split("/ships/")[1]?.split("/")[0];
      const statistics=mode ? {[id+500]:{[mode]:pvp}} : {pvp,pvp_solo:pvp,pvp_div2:{},pvp_div3:{}};
      return Response.json({status:"ok",data:{[id]:{statistics}}});
    }
    return Response.json(url.includes("search") ?
      {clans:[{id:11,is_hidden_by_account:false,table_fields:{average_battles_daily:4}}]} :
      {status:"ok",items:Array.from({length:40},(_,i)=>({id:101+i,is_hidden_statistics:false,battles_count:10,last_battle_time:Date.now()/1000-10}))});
  });
}

test("Same-group writers merge different players, reject stale writers and fail closed on corruption",async t=>{
  const storage=memory(t), g=new Groups({storage},{});
  const patch=(id,n)=>({id,ts:n*day,base:n===1?null:(n-1)*day,rows:rowsFor(id,n)});
  await g.apply(1,[patch(1,1),patch(2,1)]);
  // Both readers must see rev 1 before either writer commits.
  const read=g.read.bind(g);
  let release,arrived=0;
  const barrier=new Promise(r=>{release=r;});
  g.read=async slot=>{const a=await read(slot);if(++arrived===2)release();await barrier;return a;};
  await Promise.all([g.apply(1,[patch(1,2)]),g.apply(1,[patch(2,2)])]);
  const saved=await read(1);
  assert.equal(saved.rev,3);
  for(const id of [1,2])assert.deepEqual(saved.players[id].rows,rowsFor(id,2));
  assert.equal((await g.apply(1,[patch(1,2)]))[1],"retry");
  assert.equal((await g.apply(1,[{...patch(1,3),rows:rowsFor(1,1)}]))[1],"retry");
  await assert.rejects(g.apply(1,[{...patch(1,3),same:true,headers:[]}]));
  await assert.rejects(g.apply(1,[patch(3,1),patch(3,1)]));
  await assert.rejects(g.apply(1,[{...patch(4,1),seed:saved.players[1]}]));
  assert.deepEqual(await read(1),saved);
  storage.db.exec("UPDATE bundles SET data=x'01'");
  await assert.rejects(g.apply(1,[patch(2,3)]));
  assert.equal(storage.db.prepare("SELECT rev FROM bundles").get().rev,3);
});

test("Eight players, 40 days, all 1–30 day lookbacks exactly match independent source rows",async t=>{
  const {select}=await import("./archive.js");
  const g=new Groups({storage:memory(t)},{});
  const ids=Array.from({length:8},(_,i)=>i+1);
  for(let d=1;d<=40;d++){
    const patches=ids.map(id=>({id,ts:d*day,base:d===1?null:(d-1)*day,rows:rowsFor(id,d)}));
    await g.apply(1,patches);
  }
  const {players}=await g.read(1);
  for(const id of ids){
    for(let back=1;back<=30;back++){
      const d=40-back;
      assert.deepEqual(select(players[id],d*day),{captured:d*day,rows:rowsFor(id,d)});
    }
  }
});

test("Legacy migration, verified routing, recovery after a lost acknowledgement, limit and daily retries",async t=>{
  const store=memory(t), old=memory(t), grouped=memory(t);
  let now=day*400;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:3};
  mockNetwork(t,net);
  const legacy=new PlayerHistory({storage:old},{});
  now-=day;
  await legacy.commitDaily("1",rowsFor(1,2),now,true);
  now+=day;
  const original=await legacy.exportLegacy("1");
  const g=new Groups({storage:grouped},{HISTORY:{getByName:()=>legacy}});
  const env={QUERIES:{limit:()=>({success:true})},GROUPS:{getByName:()=>g},
    HISTORY:{getByName:key=>key==="v1/asia/1"?legacy:{exportLegacy:async()=>null}}};
  store.db.exec("CREATE TABLE members(id INTEGER PRIMARY KEY);INSERT INTO members VALUES (1)");
  let runner=new Population({storage:store},env);
  env.POPULATION={getByName:()=>runner};
  store.db.exec("UPDATE progress SET size=1");
  await runner.ensureScheduled();
  assert.equal(store.alarm,now*1000+1000);
  const apply=g.apply.bind(g);
  g.apply=async(...args)=>{await apply(...args);throw Error("lost acknowledgement");};
  await runner.alarm();
  assert.equal(runner.route(1),-1);
  const pending=await worker.fetch(request("asia/1?days=7"),env);
  assert.deepEqual((await pending.json()).rows,original.rows);
  now+=360;
  g.apply=apply;
  runner=new Population({storage:store},env);
  await runner.alarm();
  assert.equal(runner.route(1),1);
  assert.equal(runner.status().grouped,1);
  assert.deepEqual(await legacy.exportLegacy("1"),original);
  const lookup=async(days)=>worker.fetch(request("asia/1?days="+days),env);
  assert.deepEqual((await (await lookup(7)).json()).rows,original.rows);
  assert.deepEqual((await (await lookup(1)).json()).rows,rowsFor(1,3));
  now+=60;
  await runner.alarm();
  assert.equal(runner.status().enrolled,8);
  now+=60;
  await runner.alarm();
  assert.equal(runner.status().enrolled,16);
  assert.equal(runner.route(108),2);
  net.rate=true;now+=60;await runner.alarm();
  assert.ok(runner.status().pausedUntil>now);
  assert.equal(runner.status().enrolled,16);
  net.rate=false;
  now+=day;net.n++;
  await runner.alarm();
  assert.equal(runner.status().refreshed,8);
  assert.deepEqual((await g.read(1)).players[1].rows,rowsFor(1,4));
  now+=60;await runner.alarm();
  assert.equal(runner.status().refreshed,16);
  store.db.exec("UPDATE progress SET size=100000");
  now+=60;await runner.alarm();
  assert.equal(runner.status().enrolled,target);
  assert.equal(runner.status().pausedUntil,(Math.floor(now/day)+1)*day);
  now+=day;await runner.alarm();
  assert.equal(runner.status().refreshed,8);
  assert.deepEqual(runner.status().limits,{writes:90000,requests:90000,gbSeconds:11700});
  for(const [key,value] of Object.entries(runner.status().limits)){
    store.db.prepare("UPDATE progress SET cursor=json_set(cursor,'$.pausedUntil',null,'$.budget.writes',0,'$.budget.requests',0,'$.budget.gbSeconds',0,?,?)").run("$.budget."+key,value-1);
    now+=60;await runner.alarm();
    assert.equal(runner.status().refreshed,8);
    assert.ok(runner.status().pausedUntil>now);
  }
  net.missing=true;
  assert.equal((await lookup(7)).status,503);
  assert.ok((await g.read(1)).players[1]);
  net.missing=false;
  net.hide=1;
  assert.equal((await lookup(7)).status,404);
  assert.equal((await g.read(1)).players[1],undefined);
  assert.equal(await legacy.exportLegacy("1"),null);
  assert.ok((await g.read(1)).players[101]);
});


test("100,000 accounts: two complete snapshot cycles, with a daily quota reset",{
  skip:process.env.FULL_COHORT!=="1",timeout:600000
},async t=>{
  const store=memory(t), storage=memory(t), g=new Groups({storage},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:2};
  mockNetwork(t,net);
  const runner=new Population({storage:store},{HISTORY:{getByName:()=>null},GROUPS:{getByName:()=>g}});
  // Establish the directory as a full cohort. Exercise the real scheduler,
  // SQLite writes, gzip, digests, daily rollover and all account lookups.
  const add=store.db.prepare("INSERT INTO members VALUES(?,?)");
  store.db.prepare("UPDATE progress SET size=?,cursor=?").run(target,JSON.stringify({grouped:true,nextSlot:12501,interval:5}));
  for(let slot=1;slot<=12500;slot++){
    const patches=Array.from({length:8},(_,i)=>{
      const id=(slot-1)*8+i+1;
      add.run(id,slot);
      return {id,base:null,ts:now-day,rows:rowsFor(id,1)};
    });
    await g.apply(slot,patches);
  }
  const start=now;
  const budgets=new Map();
  for(let cycle=0;cycle<2;cycle++){
    now=start+cycle*day;
    net.n=cycle+2;
    for(let i=1;i<=12500;i++){
      await runner.alarm();
      // Release mock Response bodies and captured stacks, retaining the entire SQLite cohort.
      if(i%50===0){globalThis.fetch.mock.resetCalls();Date.now.mock.resetCalls();}
      const status=i%250===0 ? runner.status() : JSON.parse(store.db.prepare("SELECT cursor FROM progress").get().cursor);
      if(i%250===0)assert.equal(status.daily.done,i*8);
      if(status.pausedUntil){
        assert.equal(status.pausedUntil%day,0);
        assert.ok(status.pausedUntil-now<=45);
        now=status.pausedUntil;
        i--;continue;
      }
      assert.equal(status.refreshed,i*8);
      assert.equal(status.failures,0);
      const b=status.budget;
      budgets.set(b.date,b);
      now=Math.max(now+5,Math.floor(store.alarm/1000));
    }
    assert.equal(runner.status().interval,3);
    assert.ok(now<start+cycle*day+18*3600);
    console.log("Simulated cycle seconds",now-start-cycle*day);
  }
  const {select}=await import("./archive.js");
  for(let slot=1;slot<=12500;slot++){
    const {players}=await g.read(slot);
    for(let i=1;i<=8;i++){
      const id=(slot-1)*8+i;
      assert.deepEqual(players[id].rows,rowsFor(id,3));
      assert.deepEqual(select(players[id],start).rows,rowsFor(id,2));
      assert.deepEqual(select(players[id],start-day).rows,rowsFor(id,1));
    }
  }
  assert.equal(Array.from(budgets.values()).reduce((a,b)=>a+b.writes,0),125000);
  console.log("Simulated UTC budgets (mock network, no real duration):",Array.from(budgets.values()));
});

test("Adaptive pacing yields to foreground traffic, ramps back and charges only committed directory entries",async t=>{
  const store=memory(t), g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:2,hide:103};
  mockNetwork(t,net);
  const runner=new Population({storage:store},{HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}});
  const tick=async()=>{await runner.alarm();now=store.alarm/1000;};
  await tick();
  assert.equal(runner.status().enrolled,7);
  assert.equal(runner.status().budget.writes,10020);
  await tick();
  assert.equal(runner.status().enrolled,8);
  assert.equal(runner.status().budget.writes,10028);
  for(let i=0;i<10;i++)await tick();
  assert.equal(runner.status().interval,4);
  for(let i=0;i<4;i++)assert.equal(runner.route(101),1);
  await tick();
  assert.ok(runner.status().interval>=8);
  assert.deepEqual((await g.read(1)).players[101].rows,rowsFor(101,2));
  now+=60;
  for(let i=0;i<24;i++)await tick();
  assert.equal(runner.status().interval,4);
});

test("Interrupted final transaction rolls back directory edits and recovers all verified accounts",async t=>{
  const store=memory(t), g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  const runner=new Population({storage:store},env);
  store.db.exec("CREATE TRIGGER interrupt BEFORE INSERT ON members WHEN NEW.id=105 BEGIN SELECT RAISE(ABORT,'interrupted'); END");
  await assert.rejects(runner.alarm(),/interrupted/);
  assert.equal(runner.status().enrolled,0);
  assert.equal(store.db.prepare("SELECT count(*) n FROM members").get().n,0);
  assert.equal(runner.route(101),-1);
  store.db.exec("DROP TRIGGER interrupt");
  now+=10;
  const restart=new Population({storage:store},env);
  await restart.alarm();
  assert.equal(restart.status().enrolled,8);
  const saved=await g.read(1);
  assert.equal(saved.rev,1);
  for(let id=101;id<=108;id++){
    assert.equal(restart.route(id),1);
    assert.deepEqual(saved.players[id].rows,rowsFor(id,2));
  }
});

test("Queue limits parallel requests and stops dispatch on 429",async t=>{
  t.mock.method(globalThis,"fetch",async()=>new Response(null,{status:429}));
  for(const busy of [true,false]){
    const q=apiQueue(()=>busy);
    const done=await Promise.allSettled(Array.from({length:16},()=>q.get("https://test.invalid",500)));
    assert.ok(done.every(x=>x.status==="rejected"));
    assert.equal(q.stats.requests,busy?4:6);
    assert.equal(q.stats.peak,q.stats.requests);
    assert.equal(q.stats.limited,q.stats.requests);
  }
});
test("Timeout retries independently, preserving peers and expiring metrics",async t=>{
  const store=memory(t), g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:2,failId:102};
  mockNetwork(t,net);
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  const runner=new Population({storage:store},env);
  await runner.alarm();
  assert.equal(runner.status().api.timeouts,1);
  assert.equal(runner.status().api.failed,1);
  assert.equal(runner.status().enrolled,7);
  assert.equal(runner.status().interval,6);
  assert.equal(runner.route(102),0);
  now+=35;net.failId=null;
  await runner.alarm();
  assert.equal(runner.route(102),1);
  assert.equal(runner.status().api.retries,1);
  const saved=await g.read(1);
  for(let id=101;id<=108;id++)assert.deepEqual(saved.players[id].rows,rowsFor(id,2));
  now+=301;
  assert.equal(runner.status().api.requests,0);
  assert.equal(runner.status().api.avgMs,null);
});

test("Oldest snapshot first, interrupted cycle resumes after rollover and restart",async t=>{
  const store=memory(t), g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:2};mockNetwork(t,net);
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  let runner=new Population({storage:store},env);
  for(const [slot,age] of [[1,36],[2,80],[3,60]]){
    const ts=now-age*3600;
    await g.apply(slot,[{id:slot,base:null,ts,rows:rowsFor(slot,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(slot,slot);
    runner.stamp(slot,now-day,[ts]);
  }
  store.db.prepare("UPDATE progress SET size=3,cursor=?").run(JSON.stringify({grouped:true,nextSlot:4,indexReady:true}));
  assert.deepEqual(runner.status().daily.overdue,[3,2,1]);
  await runner.alarm();
  assert.equal((await g.read(2)).players[2].captured,now);
  assert.equal(runner.status().daily.done,1);
  now+=day;
  runner=new Population({storage:store},env);
  await runner.alarm();
  assert.equal((await g.read(3)).players[3].captured,now);
  assert.equal(runner.status().daily.carried,2);
  assert.equal(runner.status().daily.done,1);
  now+=10;
  runner=new Population({storage:store},env);
  await runner.alarm();
  assert.equal((await g.read(1)).players[1].captured,now);
  assert.equal(runner.status().daily.done,2);
  now+=10;await runner.alarm();
  assert.equal(runner.status().daily.remaining,0);
  assert.deepEqual(runner.status().daily.overdue,[0,0,0]);
  now+=10;
  store.db.exec("UPDATE progress SET cursor=json_set(cursor,'$.capacity',3)");
  await runner.alarm();
  assert.equal(runner.status().reason,null);
  assert.ok(runner.status().enrolled>3);
});

test("Old reserve pause wakes immediately without resetting quota or touching a real backoff",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  const now=400*day+5*3600;
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  const runner=new Population({storage:store},env);
  const old={grouped:true,indexReady:true,cycle:boundary("asia",now),scanning:false,legacyAfter:1,retrySlots:[],
    pausedUntil:now+16*3600,reason:"daily reserve",budget:{date:400,writes:71942,requests:44532,gbSeconds:2342}};
  const save=()=>store.db.prepare("UPDATE progress SET cursor=?").run(JSON.stringify(old));
  save();store.alarm=old.pausedUntil*1000;
  await runner.ensureScheduled();
  assert.equal(store.alarm,now*1000+1000);
  assert.equal(runner.status().pausedUntil,null);
  await runner.alarm();
  assert.equal(runner.status().enrolled,8);
  assert.equal(runner.status().budget.writes,71964);
  for(const reason of ["storage","upstream","budget or day boundary"]){
    old.reason=reason;save();store.alarm=old.pausedUntil*1000;
    await runner.ensureScheduled();
    assert.equal(store.alarm,old.pausedUntil*1000);
    assert.equal(runner.status().reason,reason);
  }
});

test("05:00 Asia queries and new enrollments precede 08:00 refresh without duplicate snapshots",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  const start=400*day;
  let now=start;
  t.mock.method(Date,"now",()=>now*1000);
  const net={n:1};mockNetwork(t,net);
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  const runner=new Population({storage:store},env);
  await runner.alarm();
  const before=await g.read(1);
  now=start+21*3600-10;
  await runner.alarm();
  assert.equal(store.alarm,(start+21*3600)*1000);
  now+=10;net.n=2;
  await runner.alarm();
  assert.equal(runner.status().enrolled,16);
  assert.deepEqual(await g.read(1),before);
  assert.equal(runner.status().daily.start,start);
  assert.equal(runner.status().budget.date,400);
  now+=3600;
  await g.lookup(1,"101",7,false);
  const early=(await g.read(1)).players[101];
  assert.equal(early.captured,now);
  assert.equal(early.previous.length,1);
  now=start+day-10;
  await runner.alarm();
  assert.equal(store.alarm,(start+day)*1000);
  now+=10;net.n=3;
  await runner.alarm();
  assert.equal(runner.status().daily.start,now);
  assert.equal(runner.status().daily.deadline,now+64800);
  assert.equal(runner.status().daily.cycle,now-10800);
  assert.equal(runner.status().budget.date,401);
  assert.equal(runner.status().budget.writes,5);
  const after=await g.read(1);
  assert.deepEqual(after.players[101],early);
  assert.deepEqual(after.players[102].rows,rowsFor(102,3));
  assert.equal(after.players[102].previous.length,1);
  now+=10;await runner.alarm();
  assert.equal(runner.status().daily.done,16);
  assert.equal((await g.read(2)).players[109].previous.length,0);
});

test("Mixed sweep preserves pending vacancies across restart and separates both rates",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const env={HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  let runner=new Population({storage:store},env);
  for(let id=1;id<=4;id++){
    const ts=now-36000+id;
    await g.apply(id,[{id,base:null,ts,rows:rowsFor(id,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(id,id);
    runner.stamp(id,now-day,[ts]);
  }
  store.db.prepare("UPDATE progress SET size=4,cursor=?").run(JSON.stringify({grouped:true,nextSlot:5,indexReady:true,free:[2]}));
  await runner.alarm();
  now+=15;await runner.alarm();
  assert.equal(runner.status().enrolled,12);
  assert.equal(runner.status().daily.remaining,3);
  runner=new Population({storage:store},env);
  now+=15;await runner.alarm();
  assert.equal(runner.status().speed,960);
  assert.equal(runner.status().daily.speed,120);
  assert.equal(runner.status().daily.remaining,2);
  for(let i=0;i<3;i++){now+=10;await runner.alarm();}
  assert.equal(runner.status().daily.remaining,0);
  for(let id=1;id<=4;id++){
    const player=(await g.read(id)).players[id];
    assert.deepEqual(player.rows,rowsFor(id,2));
    assert.equal(player.previous.length,1);
  }
});

test("Tight write budget permits refresh but no interleaved enrollment",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  let now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const runner=new Population({storage:store},{HISTORY:{getByName:()=>({})},GROUPS:{getByName:()=>g}});
  for(let id=1;id<=3;id++){
    await g.apply(id,[{id,base:null,ts:now-36000,rows:rowsFor(id,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(id,id);
    runner.stamp(id,now-day,[now-36000]);
  }
  store.db.prepare("UPDATE progress SET size=3,cursor=?").run(JSON.stringify({grouped:true,nextSlot:4,indexReady:true,
    budget:{date:400,writes:89935,requests:0,gbSeconds:0}}));
  for(let i=0;i<4;i++){await runner.alarm();now+=10;}
  const status=runner.status();
  assert.equal(status.daily.done,3);
  assert.equal(status.enrolled,3);
  assert.equal(status.budget.writes,89950);
  assert.equal(status.pausedUntil,401*day);
});
