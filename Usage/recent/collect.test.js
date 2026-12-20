import test from "node:test";
import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { parseRequest, boundary, day } from "./collect.js";

// Run the same fetch/alarm methods against an in-memory SQLite store and a controlled clock.
const hooks = registerHooks({
  resolve(specifier,context,next) {
    return specifier === "cloudflare:workers"
      ? {shortCircuit:true,url:"data:text/javascript,export class DurableObject {}"}
      : next(specifier,context);
  },
  load(url, context, next) {
    if (url !== new URL("../metrics/peaks.wasm", import.meta.url).href) return next(url, context);
    const payload = readFileSync(new URL(url)).toString("base64");
    return { shortCircuit: true, format: "module",
      source: `export default new WebAssembly.Module(Buffer.from(${JSON.stringify(payload)}, "base64"))` };
  },
});
const {PlayerHistory,Groups,default:worker} = await import("./worker.js");
const {Usage,default:dashboard}=await import("../worker.js");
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
  const s={queue:[],clans:[],rosterFailures:2,offset:3400};
  const api={get:async(url,ms)=>{
    assert.equal(ms,12000);
    assert.match(url,/limit=2.*offset=3400/);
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
    if(query.trim().startsWith("CREATE") && !args.length)return db.exec(query);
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
    if(control.roster)await control.roster(url);
    if(control.rosterLimit)return new Response(null,{status:429});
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
  assert.deepEqual(runner.status().limits,{reads:4500000,writes:90000,requests:90000,gbSeconds:11700});
  for(const [key,value] of Object.entries(runner.status().limits)){
    store.db.prepare("UPDATE progress SET cursor=json_set(cursor,'$.pausedUntil',null,'$.budget.reads',0,'$.budget.writes',0,'$.budget.requests',0,'$.budget.gbSeconds',0,?,?)").run("$.budget."+key,value-1);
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
  runner.envRef.QUOTA_PROTECTION="on";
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
      if((i-1)%36===0){
        const prev=budgets.get(400+cycle);
        // The two days exercise over- and underestimation respectively.
        const usage=Object.fromEntries(Object.keys(free).map(k=>[k,Math.ceil((prev?.[k]??0)*(cycle?1.15:0.65))]));
        await runner.receiveReport({at:now,through:now,usage});
      }
      await runner.alarm();
      // Release mock Response bodies and captured stacks, retaining the entire SQLite cohort.
      if(i%50===0){globalThis.fetch.mock.resetCalls();Date.now.mock.resetCalls();}
      const status=i%250===0 ? runner.status() : JSON.parse(store.db.prepare("SELECT cursor FROM progress").get().cursor);
      if(i%250===0){
        assert.equal(status.daily.done,i*8);
        for(const key in free)assert.ok(status.quota.effective[key]<=free[key]*.9);
        if(i===12500)assert.ok(cycle?status.quota.effective.writes>status.budget.writes:
          status.quota.effective.writes<status.budget.writes);
      }
      if(status.pausedUntil){
        assert.equal(status.pausedUntil%day,0);
        assert.ok(status.pausedUntil-now<=45);
        now=status.pausedUntil;
        i--;continue;
      }
      assert.equal(status.refreshed,i*8);
      assert.equal(status.failures,0);
      const b=status.budget;
      assert.ok(b.reads<=4500000);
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
  assert.equal(Array.from(budgets.values()).reduce((a,b)=>a+b.writes,0),125002);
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
  assert.equal(runner.status().budget.writes,6); // Includes the durable daily order.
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
  // The old raw guard would halt both operations for the rest of the day.
  now+=7200;
  env.QUOTA_PROTECTION="on";
  store.db.prepare("UPDATE progress SET size=4,cursor=?").run(JSON.stringify({grouped:true,nextSlot:5,indexReady:true,free:[2],clans:[11],
    budget:{date:400,reads:4700000,writes:92000,requests:0,gbSeconds:0},
    quotaTrail:[[now-240,{reads:4699000,writes:91950,requests:0,gbSeconds:0}]]}));
  await runner.receiveReport(sampleAt(now,{reads:1800000,writes:64000}));
  await runner.alarm();
  now+=15;await runner.alarm();
  assert.equal(runner.status().enrolled,12);
  assert.equal(runner.status().daily.remaining,3);
  const run=store.sql.exec.bind(store.sql);
  store.sql.exec=(q,...args)=>{
    assert.ok(!q.includes("SELECT DISTINCT slot"),"cold alarm rescanned the directory");
    return run(q,...args);
  };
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
  assert.equal(status.budget.writes,89951);
  assert.equal(status.pausedUntil,401*day);
});

test("Dashboard reuses history, updates live peaks and rolls over across ranges",async t=>{
  const store=memory(t);
  let now=400*day*1000;
  t.mock.method(Date,"now",()=>now);
  const usage=new Usage({storage:store},{});
  assert.equal(usage.summary("24h").points.at(-1),null);
  await usage.record("one");
  assert.equal(usage.summary("24h").points.at(-1),1);
  await usage.record("two");
  assert.equal(usage.summary("24h").points.at(-1),2);
  now+=300000;
  await usage.record("one");
  assert.deepEqual(usage.summary("24h").points.slice(-2),[2,1]);
  for(const range of ["7d","30d"])assert.equal(usage.summary(range).points.at(-1),2);
  const result=await dashboard.fetch(new Request("https://example.org/api/stats"),{
    USAGE:{getByName:()=>({summary:async()=>{throw Error("unavailable");}})}
  });
  assert.equal(result.status,503);
  assert.equal(result.headers.get("Cache-Control"),"no-store");
});

test("Read reserve stops a cold scheduler before it scans members or touches a bundle",async t=>{
  const store=memory(t);
  const now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const runner=new Population({storage:store},{});
  store.db.prepare("UPDATE progress SET size=100000,cursor=?").run(JSON.stringify({
    grouped:true,budget:{date:400,reads:4300000,writes:0,requests:0,gbSeconds:0}
  }));
  await runner.alarm();
  assert.equal(runner.status().pausedUntil,401*day);
  assert.equal(runner.status().budget.requests,0);
  assert.equal(store.db.prepare("SELECT count(*) AS n FROM sweep").get().n,0);
  assert.equal(runner.status().enrolled,100000);
});

test("Roster timeouts, cold restart and a roster 429 do not stop or miscount the daily sweep",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{}),start=400*day;
  let now=start;
  t.mock.method(Date,"now",()=>now*1000);
  const attempts=[];
  const net={n:2,roster:async url=>{
    attempts.push(new URL(url).searchParams);
    if(attempts.length<=2)throw new DOMException("slow search","TimeoutError");
  }};
  mockNetwork(t,net);
  const env={GROUPS:{getByName:()=>g},HISTORY:{getByName:()=>({exportLegacy:async()=>null})}};
  let runner=new Population({storage:store},env);
  for(let id=1;id<=12;id++){
    await g.apply(id,[{id,base:null,ts:now-day,rows:rowsFor(id,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(id,id);
    runner.stamp(id,now-day,[now-day]);
  }
  store.db.prepare("UPDATE progress SET size=12,cursor=?").run(JSON.stringify({grouped:true,nextSlot:13,indexReady:true,offset:3400}));
  const tick=async()=>{await runner.alarm();now=store.alarm/1000;return runner.status();};
  const first=await tick();
  assert.equal(first.daily.done,1);
  assert.equal(first.rosterReason,"roster timeout");
  assert.equal(first.pausedUntil,null);
  assert.equal(first.interval,3);
  runner=new Population({storage:store},env);
  assert.equal((await tick()).daily.done,2);
  assert.equal(attempts.length,1);
  assert.equal((await tick()).rosterFailures,2);
  assert.deepEqual(attempts.map(q=>q.get("limit")),["10","5"]);
  assert.ok(attempts.every(q=>q.get("offset")==="3400"));
  now+=11;
  net.rosterLimit=true;
  const limited=await tick();
  assert.equal(limited.daily.done,4);
  assert.equal(limited.rosterReason,"roster HTTP 429");
  assert.equal(limited.api.limited,1);
  assert.equal(limited.pausedUntil,null);
  assert.equal((await tick()).daily.done,5);
  net.rosterLimit=false;
  now=limited.rosterRetry;
  assert.equal((await tick()).daily.done,6);
  assert.equal((await tick()).queued,40);
  const mixed=await tick();
  assert.equal(mixed.daily.done,15);
  assert.equal(mixed.enrolled,20);
  assert.equal(mixed.refreshed,7);
  assert.equal(mixed.rosterFailures,0);
  assert.equal(runner.route(101),13);
  for(let id=1;id<=7;id++){
    const player=(await g.read(id)).players[id];
    assert.deepEqual(player.rows,rowsFor(id,2));
    assert.deepEqual((await import("./archive.js")).select(player,start-day).rows,rowsFor(id,1));
  }
});

test("Foreground query completes while public clan search is waiting, then same account commits once",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{}),now=400*day;
  t.mock.method(Date,"now",()=>now*1000);
  const started=Promise.withResolvers(),release=Promise.withResolvers();
  mockNetwork(t,{n:2,roster:()=>{started.resolve();return release.promise;}});
  const env={QUERIES:{limit:()=>({success:true})},GROUPS:{getByName:()=>g},HISTORY:{getByName:()=>null}};
  const runner=new Population({storage:store},env);
  env.POPULATION={getByName:()=>runner};
  await g.apply(1,[{id:1,base:null,ts:now-day,rows:rowsFor(1,1)}]);
  store.db.exec("INSERT INTO members VALUES(1,1)");
  store.db.prepare("UPDATE progress SET size=1,cursor=?").run(JSON.stringify({grouped:true,nextSlot:2,indexReady:true}));
  runner.stamp(1,now-day,[now-day]);
  const background=runner.alarm();
  await started.promise;
  const response=await worker.fetch(request("asia/1?days=7"),env);
  assert.equal(response.status,200);
  assert.deepEqual((await response.json()).rows,rowsFor(1,1));
  release.resolve();
  await background;
  const player=(await g.read(1)).players[1];
  assert.equal(player.previous.length,1);
  assert.deepEqual(player.rows,rowsFor(1,2));
});

test("Mixed imports fill an empty slot then a partial one without stamping the oldest pending vacancy",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{}),start=400*day;
  let now=start;
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const env={GROUPS:{getByName:()=>g},HISTORY:{getByName:()=>({exportLegacy:async()=>null})}};
  let runner=new Population({storage:store},env);
  for(let id=1;id<=6;id++){
    await g.apply(id,[{id,base:null,ts:start-36000+id,rows:rowsFor(id,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(id,id);
    runner.stamp(id,start-day,[start-36000+id]);
  }
  const save=store.db.prepare("UPDATE progress SET size=6,cursor=?");
  const state={grouped:true,nextSlot:8,indexReady:true,free:[6,7],queue:[[201,start]],rosterRetry:start+600};
  save.run(JSON.stringify(state));
  await runner.alarm();
  now+=10;await runner.alarm();
  assert.equal(runner.route(201),7);
  assert.equal(runner.status().daily.done,2);
  now+=10;
  runner=new Population({storage:store},env);
  store.db.prepare("UPDATE progress SET cursor=json_set(cursor,'$.queue',json(?))").run(JSON.stringify([[202,start]]));
  await runner.alarm();
  now+=10;await runner.alarm();
  assert.equal(runner.route(202),7);
  assert.equal(runner.status().daily.done,4);
  assert.equal(runner.status().daily.pendingSlots,4);
  assert.equal((await g.read(6)).players[6].captured,start-36000+6);
  assert.equal((await g.read(8)).rev,0);
});

import {protection,recordReport,parseReport,fetchReport,free} from "./quota.js";
const zero={reads:0,writes:0,requests:0,gbSeconds:0};
const sampleAt=(at,usage={})=>({at,through:at,usage:{...zero,...usage}});

test("Guard uses all four dimensions, including delayed spend without adding the day twice",()=>{
  const t=400*day+3600;
  for(const key in free){
    for(const tier of [70,80,85,90]){
      const report=recordReport(null,sampleAt(t,{[key]:tier/100*free[key]}),t);
      const q=protection({},report,t);
      assert.equal(q.tier,tier);
      assert.equal(q.allowNew,tier<80);
      assert.equal(q.stopped,tier>=90);
      assert.equal(protection({budget:{date:400,[key]:tier/100*free[key]}},recordReport(null,sampleAt(t),t),t).tier,tier);
    }
  }
  const s={budget:{date:400,writes:40000},quotaTrail:[[t-180,{writes:39500}],[t,{writes:40000}]]};
  const r=recordReport(null,sampleAt(t,{writes:65000}),t,s);
  assert.equal(protection(s,r,t).effective.writes,65000+500+650);
  const lower=recordReport(r,sampleAt(t+10,{writes:50000}),t+10);
  assert.equal(lower.high.writes,65000);
  assert.equal(recordReport(lower,sampleAt(t),t+10),null);
  assert.equal(recordReport(null,sampleAt(t,{reads:-5}),t),null);
  assert.equal(protection(s,r,t+601).allowNew,false);
  assert.equal(protection(s,r,t+1801).stopped,true);
  assert.equal(protection(s,r,401*day).actual,null);
  assert.equal(protection(s,r,401*day).estimated.writes,0);
});

test("Cloudflare meter refuses redirects without forwarding the token",async t=>{
  const mock=t.mock.method(globalThis,"fetch",async()=>Response.redirect("https://example.invalid/",307));
  await assert.rejects(fetchReport("a".repeat(32),"test",400*day+1800),/HTTP 307/);
  assert.equal(mock.mock.callCount(),1);
});

test("Cloudflare response validated, empty or incomplete counts never become zero",async t=>{
  const now=400*day+1800;
  const result={p:[{sum:{rowsRead:123,rowsWritten:456,duration:78.2}}],i:[{sum:{requests:1234}}],
    last:[{dimensions:{datetimeMinute:new Date((now-180)*1000).toISOString()}}]};
  const json={data:{viewer:{accounts:[result]}}};
  t.mock.method(globalThis,"fetch",async(url,init)=>{
    assert.equal(url,"https://api.cloudflare.com/client/v4/graphql");
    assert.equal(init.headers.Authorization,"Bearer test");
    assert.equal(init.redirect,"manual");
    assert.ok(JSON.parse(init.body).query.includes(new Date(400*day*1000).toISOString()));
    return Response.json(json);
  });
  const data=await fetchReport("a".repeat(32),"test",now);
  assert.deepEqual(data.usage,{reads:123,writes:456,gbSeconds:78.2,requests:1234});
  assert.equal(data.through,now-120);
  assert.throws(()=>parseReport({...json,errors:[{}]},now));
  result.i=[];
  assert.throws(()=>parseReport(json,now));
});

test("Missing or expired analytics stops background only, valid samples wake it and caps survive restart",async t=>{
  let now=400*day+3000;
  t.mock.method(Date,"now",()=>now*1000);
  const store=memory(t),env={QUOTA_PROTECTION:"on"};
  let runner=new Population({storage:store},env);
  store.db.prepare("UPDATE progress SET cursor=?").run(JSON.stringify({grouped:true,indexReady:true,nextSlot:2}));
  await runner.alarm();
  assert.equal(runner.status().reason,"analytics stale");
  assert.equal(runner.route(12),0);
  env.POPULATION={getByName:()=>runner};
  env.QUOTA_FEED={get:async()=>sampleAt(now,{writes:80000})};
  await worker.scheduled({cron:"*/3 * * * *"},env);
  assert.equal(runner.status().pausedUntil,null);
  now+=5;await runner.alarm();
  assert.equal(runner.status().reason,"reserve for queries");
  now=401*day;
  await runner.receiveReport(sampleAt(now,{reads:4500000}));
  runner=new Population({storage:store},env);
  await runner.alarm();
  assert.equal(runner.status().reason,"account quota");
  assert.equal(runner.status().pausedUntil,402*day);
  assert.equal(runner.route(12),0);
});

test("85% processes overdue slots only, never fresh accounts or a second snapshot",async t=>{
  let now=400*day+7200;
  t.mock.method(Date,"now",()=>now*1000);
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  mockNetwork(t,{n:2});
  const runner=new Population({storage:store},{QUOTA_PROTECTION:"on",HISTORY:{getByName:()=>({})},GROUPS:{getByName:()=>g}});
  for(let id=1;id<=2;id++){
    const ts=now-(id===1?day+5:36000);
    await g.apply(id,[{id,base:null,ts,rows:rowsFor(id,1)}]);
    store.db.prepare("INSERT INTO members VALUES(?,?)").run(id,id);
    runner.stamp(id,now-day,[ts]);
  }
  store.db.prepare("UPDATE progress SET size=2,cursor=?").run(JSON.stringify({grouped:true,indexReady:true,nextSlot:3,queue:[[30,now]]}));
  await runner.receiveReport(sampleAt(now,{writes:85000}));
  await runner.alarm();
  now+=5;await runner.alarm();
  assert.equal(runner.status().reason,"overdue only");
  assert.equal(runner.status().daily.done,1);
  assert.deepEqual((await g.read(2)).players[2].rows,rowsFor(2,1));
  assert.equal(runner.status().enrolled,2);
});

test("Cloud-sourced alarm at the reserve stops before a batch but allows a normal player lookup",async t=>{
  const store=memory(t),g=new Groups({storage:memory(t)},{}),now=400*day+3600;
  t.mock.method(Date,"now",()=>now*1000);
  const env={QUOTA_PROTECTION:"on",CF_ANALYTICS_TOKEN:"test",CF_ANALYTICS_ACCOUNT:"b".repeat(32),
    QUERIES:{limit:()=>({success:true})},GROUPS:{getByName:()=>g},HISTORY:{getByName:()=>null}};
  const runner=new Population({storage:store},env);
  env.POPULATION={getByName:()=>runner};
  await g.apply(1,[{id:1,base:null,ts:now-day,rows:rowsFor(1,1)}]);
  store.db.exec("INSERT INTO members VALUES(1,1)");
  store.db.prepare("UPDATE progress SET size=1,cursor=?").run(JSON.stringify({grouped:true,nextSlot:2,indexReady:true}));
  runner.stamp(1,now-day,[now-day]);
  t.mock.method(globalThis,"fetch",async()=>Response.json({data:{viewer:{accounts:[{
    p:[{sum:{rowsRead:1,rowsWritten:90000,duration:1}}],i:[{sum:{requests:200}}],
    last:[{dimensions:{datetimeMinute:new Date(now*1000).toISOString()}}]
  }]}}}));
  await runner.alarm();
  assert.equal(runner.status().quota.source,"cloud");
  assert.equal(runner.status().reason,"account quota");
  assert.equal(runner.status().daily.done,0);
  assert.equal(globalThis.fetch.mock.callCount(),1);
  t.mock.restoreAll();
  t.mock.method(Date,"now",()=>now*1000);
  mockNetwork(t,{n:2});
  const result=await worker.fetch(request("asia/1?days=7"),env);
  assert.equal(result.status,200);
  assert.deepEqual((await result.json()).rows,rowsFor(1,1));
  assert.deepEqual((await g.read(1)).players[1].rows,rowsFor(1,2));
});

test("Corrections settle only matched raw work and never lower the observed high or use tomorrow's credit",()=>{
  const t=400*day+7200;
  const spent={reads:4700000,writes:97000,requests:96000,gbSeconds:12100};
  const measured={reads:1100000,writes:49000,requests:51000,gbSeconds:7400};
  const recent={reads:1600,writes:100,requests:60,gbSeconds:20};
  const s={budget:{date:400,...spent},quotaTrail:[[t-200,Object.fromEntries(
    Object.keys(free).map(k=>[k,spent[k]-recent[k]]))],[t,spent]]};
  const r=recordReport(null,sampleAt(t,measured),t,s);
  const q=protection(s,JSON.parse(JSON.stringify(r)),t);
  assert.equal(q.tier,0);
  assert.equal(q.allowNew,true);
  assert.deepEqual(q.pending,recent);
  assert.equal(q.effective.writes,49750);
  for(const k in free){
    assert.ok(q.effective[k]>=measured[k] && q.limits[k]>spent[k]);
    assert.ok(q.remaining[k]+q.effective[k]<=free[k]*.9);
  }
  const later={...s,quotaTrail:[...s.quotaTrail,[t+180,spent]]};
  const same=recordReport(r,sampleAt(t+180,{...measured,writes:48000}),t+180,later);
  assert.deepEqual(protection(later,same,t+180).pending,recent);
  assert.equal(recordReport(r,{...sampleAt(t+1,measured),through:t-1},t+1,later),null);
  assert.equal(protection(s,r,t+601).stopped,true);
  const newDay=401*day+30;
  const reset=recordReport(r,sampleAt(newDay,{writes:10}),newDay,s);
  assert.equal(protection(s,reset,newDay).effective.writes,660);
  assert.equal(reset.settled.writes,0);
});

test("Recent underestimation raises both pending charges and the cost of the next batch",()=>{
  const t=400*day+5000;
  const s={budget:{date:400,writes:15000},quotaTrail:[]};
  let r;
  for(let i=0;i<=3;i++){
    const at=t+i*180;
    s.quotaTrail.push([at,{...zero,writes:12000+1000*i}]);
    r=recordReport(r,sampleAt(at,{writes:80000+i*2000}),at,s);
  }
  const q=protection(s,r,t+540);
  assert.equal(q.factor.writes,2.2);
  assert.equal(q.pending.writes,2200);
  assert.equal(q.effective.writes,88850);
  assert.ok(Math.abs(q.remaining.writes-1150/2.2)<0.001);
  assert.equal(q.allowNew,false);
  s.budget.writes+=523;
  assert.equal(protection(s,r,t+550).stopped,true);
});

test("A settled report reopens a raw-budget pause, enrolls new players and preserves upstream backoff",async t=>{
  let now=400*day+24000;
  t.mock.method(Date,"now",()=>now*1000);
  const store=memory(t),g=new Groups({storage:memory(t)},{});
  const env={QUOTA_PROTECTION:"on",HISTORY:{getByName:()=>({exportLegacy:async()=>null})},GROUPS:{getByName:()=>g}};
  mockNetwork(t,{n:2});
  const runner=new Population({storage:store},env);
  const raw={...zero,writes:94500};
  const set=store.db.prepare("UPDATE progress SET cursor=?");
  const s={grouped:true,indexReady:true,nextSlot:1,budget:{date:400,...raw},
    quotaTrail:[[now-240,{...zero,writes:94300}]],reason:"account quota",pausedUntil:401*day};
  set.run(JSON.stringify(s));
  await runner.receiveReport(sampleAt(now,{writes:52100}));
  assert.equal(runner.status().pausedUntil,null);
  now+=5;
  await runner.alarm();
  assert.equal(runner.status().enrolled,8);
  assert.ok(runner.status().budget.writes>90000);
  assert.equal(runner.status().quota.allowNew,true);
  assert.deepEqual((await g.read(1)).players[101].rows,rowsFor(101,2));
  const retry=now+1500;
  store.db.prepare("UPDATE progress SET cursor=json_set(cursor,'$.pausedUntil',?,'$.reason','upstream')").run(retry);
  now+=180;
  await runner.receiveReport(sampleAt(now,{writes:52200}));
  assert.equal(runner.status().pausedUntil,retry);
});
