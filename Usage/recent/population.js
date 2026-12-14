import { DurableObject } from "cloudflare:workers";
import { candidates } from "./candidates.js";
import { boundary, collect, day, fetchJson } from "./collect.js";

import {shard,width as batch} from "./groups.js";
export const target = 100000;
// Keep ten percent outside the estimated background budget.
const limits = {writes:90000, requests:90000, gbSeconds:11700};
// Count one alarm, one bundle, one freshness row and two scheduler writes. Enrollment also
// journals the handover and writes the directory row and its slot index.
const dailyWrites=5, enrollmentWrites=6+2*batch;
const utcDay = t=>Math.floor(t/day);
const base = "https://clans.worldofwarships.asia/api/";
const now = () => Math.floor(Date.now()/1000);
export const population = env => env.POPULATION.getByName("asia-v1");

// This queue belongs only to a background alarm. User queries bypass it.
export function apiQueue(busy) {
  const waiting=[];
  let running=0;
  const stats={requests:0,failed:0,timeouts:0,limited:0,ms:0,peak:0};
  function drain(){
    while(waiting.length && running<(busy()?4:6)){
      const {args,resolve,reject}=waiting.shift();
      if(stats.limited){reject(Error("HTTP 429"));continue;}
      running++;
      stats.peak=Math.max(stats.peak,running);
      stats.requests++;
      const start=Date.now();
      fetchJson(...args).then(resolve,error=>{
        stats.failed++;
        if(error.name==="AbortError" || error.name==="TimeoutError")stats.timeouts++;
        if(error.message.endsWith("HTTP 429"))stats.limited++;
        reject(error);
      }).finally(()=>{
        stats.ms+=Date.now()-start;
        running--;
        drain();
      });
    }
  }
  return {stats,get:(...args)=>new Promise((resolve,reject)=>{waiting.push({args,resolve,reject});drain();})};
}

function telemetry(samples,at){
  const total={requests:0,failed:0,timeouts:0,limited:0,ms:0,peak:0,retries:0};
  for(const [ts,,m] of samples){
    if(!m || ts<at-300)continue;
    for(const k of Object.keys(total))total[k]=k==="peak"?Math.max(total[k],m[k]):total[k]+m[k];
  }
  return {...total,avgMs:total.requests?Math.round(total.ms/total.requests):null};
}

// One scheduler for the whole region. No public method accepts IDs or advances the cursor.
export class Population extends DurableObject {
  constructor(ctx,env) {
    super(ctx,env);
    this.envRef=env;
    this.history = env.HISTORY;
    this.storage = ctx.storage;
    this.sql = ctx.storage.sql;

    this.sql.exec("CREATE TABLE IF NOT EXISTS members (id INTEGER PRIMARY KEY,slot INTEGER NOT NULL DEFAULT 0)");
    if(!this.sql.exec("PRAGMA table_info(members)").toArray().some(c=>c.name==="slot"))
      this.sql.exec("ALTER TABLE members ADD COLUMN slot INTEGER NOT NULL DEFAULT 0");
    this.sql.exec("CREATE INDEX IF NOT EXISTS by_slot ON members(slot)");
    this.sql.exec("CREATE TABLE IF NOT EXISTS freshness(slot INTEGER PRIMARY KEY,attempt INTEGER,stamps TEXT)");
    this.sql.exec("CREATE TABLE IF NOT EXISTS progress (id INTEGER PRIMARY KEY, size INTEGER, cursor TEXT)");
    this.sql.exec("INSERT OR IGNORE INTO progress VALUES(1,0,'{}')");
    if (ctx.blockConcurrencyWhile) ctx.blockConcurrencyWhile(() => this.ensureScheduled());
  }
  async ensureScheduled() {
    // Only wake a previous release's reserve pause. Preserve budget, cursor,
    // transfer journal and real backoffs, even if the object is restarted.
    const alarm=await this.storage.getAlarm();
    const state=JSON.parse(this.sql.exec("SELECT cursor FROM progress WHERE id=1").one().cursor);
    if (state.reason==="daily reserve" || (["timeout","roster timeout"].includes(state.reason) && state.failures>=3 && !state.transfer && !state.rosterStage)){
      // Upgrade an old global roster timeout once. advance() still checks all budgets.
      if(state.reason==="timeout" && state.clans?.length>1) state.clans.push(state.clans.shift());
      await this.storage.setAlarm(Date.now()+1000);
      this.sql.exec("UPDATE progress SET cursor=? WHERE id=1",JSON.stringify({...state,reason:null,pausedUntil:null}));
    }else if (alarm===null)
      await this.storage.setAlarm(Date.now()+1000);
  }
  async alarm() {
    // On an exception the platform retries the alarm. Cron repairs missing alarms.
    await this.tick();
    const state=JSON.parse(this.sql.exec("SELECT cursor FROM progress WHERE id=1").one().cursor);
    const next=state.pausedUntil || (state.updated+(state.interval||6));
    await this.storage.setAlarm(Math.max(Date.now()+1000,next*1000));
  }
  route(id) {
    // Keep pressure hints in memory. Reads must never queue behind background I/O.
    const t=now();
    this.lookups=(this.lookups||[]).filter(at=>at>t-10).slice(-3);
    this.lookups.push(t);
    if(this.lookups.length>=4) this.busyUntil=t+20;
    const moving=JSON.parse(this.sql.exec("SELECT cursor FROM progress WHERE id=1").one().cursor).transfer;
    if(moving?.ids.includes(id)) return -1;
    return this.sql.exec("SELECT slot FROM members WHERE id=?",id).toArray()[0]?.slot ?? 0;
  }
  // Persist a single vector of verified snapshot times for each bundle.
  // No player counters or account names are copied to this table.
  stamp(slot,attempt,times) {
    this.sql.exec("INSERT INTO freshness VALUES(?,?,?) ON CONFLICT(slot) DO UPDATE SET attempt=excluded.attempt,stamps=excluded.stamps",slot,attempt,JSON.stringify(times));
  }
  plan(cycle){
    if(this.order?.cycle!==cycle){
      const slots=[];
      for(const row of this.sql.exec("SELECT m.slot,f.attempt,f.stamps FROM (SELECT DISTINCT slot FROM members WHERE slot>0) m LEFT JOIN freshness f ON m.slot=f.slot WHERE f.attempt IS NULL OR f.attempt<?",cycle).toArray()){
        const stamps=JSON.parse(row.stamps||"[]");
        slots.push([row.slot,stamps.length?Math.min(...stamps):0,row.attempt||0]);
      }
      slots.sort((a,b)=>b[1]-a[1]||b[2]-a[2]||b[0]-a[0]);
      this.order={cycle,slots};
    }
    return this.order.slots;
  }
  daily(at,size,s){
    const start=utcDay(at)*day;
    const cycle=boundary("asia",start);
    if(!this.times){
      this.times=new Map();
      for(const row of this.sql.exec("SELECT slot,stamps FROM freshness").toArray())
        this.times.set(row.slot,JSON.parse(row.stamps));
    }
    let done=0,unknown=size;
    const overdue=[0,0,0];
    for(const times of this.times.values())for(const ts of times){
      if(!ts)continue;
      unknown--;
      if(ts>=cycle)done++;
      for(let i=0;i<3;i++)if(at-ts>(i+1)*day)overdue[i]++;
    }
    return {indexing:!s.indexReady && !s.scanning,cycle,start,deadline:start+64800,done,unknown,overdue,remaining:size-done,
      carried:s.cycle===cycle?s.carried||0:0,capacity:s.capacity??null,
      completed:s.cycle===cycle?s.completed||null:null};
  }
  status() {
    const {size,cursor} = this.sql.exec("SELECT size,cursor FROM progress WHERE id=1").one();
    const {checked,updated,pausedUntil,failures,reason,budget,interval,refreshed,scanning,missed,samples=[],pace} = JSON.parse(cursor);
    const at=now();
    const recent=samples.filter(([ts])=>ts>=at-300);
    const elapsed=Math.min(300,at-(recent[0]?.[0] ?? at));
    const added=recent.slice(1).reduce((total,row)=>total+row[1],0);
    const speed=elapsed>=30 ? Math.round(added*3600/elapsed) : null;
    const daily=this.daily(at,size,JSON.parse(cursor));
    const measured=recent.filter(r=>r[0]>=daily.start && r.length>=4);
    const span=at-(measured[0]?.[0]??at);
    daily.speed=span>=30 ? Math.round(measured.slice(1).reduce((n,r)=>n+r[3],0)*3600/span) : null;
    const migrated=this.sql.exec("SELECT count(*) AS n FROM members WHERE slot=0").one().n;
    const {groupBytes,grouped,legacyAfter}=JSON.parse(cursor);
    const migrating=!!grouped && !!this.sql.exec("SELECT 1 FROM members WHERE slot=0 AND id>? LIMIT 1",legacyAfter??0).toArray().length;
    return {daily,api:telemetry(recent,at),dailyWrites,enrollmentWrites,dailyInterval:3,grouped:size-migrated,migrating,groupBytes:groupBytes||0,missed:missed||0,region:"asia",target,enrolled:size,interval:interval || 15,refreshed:refreshed || 0,
      at,scanning:!!scanning,speed,elapsed,pace,batch,
      budget:budget?.date===utcDay(at) ? budget : null,limits,checked:checked || 0,updated:updated || null,
      rosterStage:JSON.parse(cursor).rosterStage??null,pausedUntil:pausedUntil || null,failures:failures || 0, reason:reason || null};
  }
  async remove(id) {
    if (this.sql.exec("DELETE FROM members WHERE id=? AND slot=0 RETURNING id",id).toArray().length)
      this.sql.exec("UPDATE progress SET size=size-1 WHERE id=1");
    if (this.storage.getAlarm) await this.ensureScheduled();
  }
  async tick() {
    if (this.running) return;
    this.running=true;
    try { await this.advance(); } finally { this.running=false; }
  }
  async fillQueue(s,t,api,want=batch) {
      const get=path=>{
        s.rosterStage=path.startsWith("search/") ? "search" : "members";
        return api.get(base+path, s.failures ? 20000 : 12000,"roster ");
      };
      // Work through the most active clans on each page first. Keep the candidate queue short-lived.
      s.queue=s.queue.filter(([id,seen])=>seen>=t-30*day);
      for (let i=0; i<2 && s.queue.length<want; i++) {
        if (!s.clans.length) {
          const limit=s.failures ? 25 : 100;
          const page=await get("search/clans/?search=&limit="+limit+"&battle_type=pvp&offset="+s.offset);
          if (!Array.isArray(page.clans)) throw Error("clans");
          s.deferred=[];
          s.offset+=page.clans.length;
          if (!page.clans.length || s.offset >= page._meta_?.total) s.offset=0;
          s.clans=page.clans.filter(c=>c.is_hidden_by_account===false && Number.isSafeInteger(c.id)
            && c.table_fields?.average_battles_daily>0)
            .sort((a,b)=>b.table_fields.average_battles_daily-a.table_fields.average_battles_daily)
            .map(c=>c.id);
          if (!s.clans.length) break;
        }
        let roster;
        try {
          roster=await get("members/"+s.clans[0]+"/");
        } catch(error) {
          if (!["AbortError","TimeoutError"].includes(error.name)) throw error;
          const id=s.clans.shift();
          // Retry a slow clan once at the back, then allow the next search page.
          s.deferred??=[];
          if(!s.deferred.includes(id)){s.clans.push(id);s.deferred.push(id);}
          throw error;
        }
        if (roster.status!=="ok") throw Error("members");
        const ids=candidates(roster.items,t);
        const last=new Map(roster.items.map(p=>[p.id,p.last_battle_time]));
        for (const id of ids) s.queue.push([id,last.get(id)]);
        s.queue.sort((a,b)=>b[1]-a[1]);
        s.clans.shift();
      }
  }

  async advance() {
    const t=now();
    const {size,cursor}=this.sql.exec("SELECT size,cursor FROM progress WHERE id=1").one();
    const s={offset:0,clans:[],queue:[],checked:0,failures:0,nextSlot:1,free:[],...JSON.parse(cursor)};
    if(s.pausedUntil>t || s.updated>=t-2) return;
    if(s.budget?.date!==utcDay(t)) s.budget={date:utcDay(t),writes:0,requests:0,gbSeconds:0};
    const budget=s.budget;
    if(!s.grouped){
      // Allow for the one-time directory index and pre-deploy background usage.
      budget.writes+=size+10000;
      budget.requests+=3000;
      budget.gbSeconds+=1800;
      s.grouped=true;s.pace=null;s.samples=[];s.interval=6;
      s.legacyAfter=0;s.scanAfter=0;s.retrySlots=[];s.scanning=true;s.refreshed=0;
      delete s.retries;
    }
    // UTC midnight = 08:00 Taipei. Keep the existing 05:00 marker for
    // persisted attempts so deployment cannot restart today's completed sweep.
    const start=utcDay(t)*day;
    const cycle=boundary("asia",start);
    const snapshotDay=boundary("asia",t);
    const reset=start+day;
    if(s.cycle!==cycle) {
      s.carried=s.cycle && s.scanning ? Math.max(0,size-(s.refreshed||0)) : s.missed||0;
      s.sinceImport=0;s.completed=null;s.roundStart=size;s.roundBatches=0;s.roundGb=0;
      s.cycle=cycle;s.refreshed=0;s.scanAfter=0;s.scanning=true;s.retrySlots=[];
      s.legacyAfter=0;s.missed=0;
    }
    const persist=(delta=0)=>this.sql.exec("UPDATE progress SET size=size+?,cursor=? WHERE id=1",delta,JSON.stringify(s));
    const one=(query,...args)=>this.sql.exec(query,...args).toArray()[0];
    const list=(query,...args)=>this.sql.exec(query,...args).toArray().map(r=>r.id);

    const members=slot=>list("SELECT id FROM members WHERE slot=?",slot);
    const legacyIds=()=>list("SELECT id FROM members WHERE slot=0 AND id>? ORDER BY id LIMIT ?",s.legacyAfter,batch);
    const vacancies=(slot,count)=>{
      s.free=s.free.filter(n=>n!==slot);
      if(count<batch && s.free.length<12000) s.free.push(slot);
    };
    const adopt=(slot,ids,legacy)=>{
      let delta=0;
      for(const id of ids){
        if(legacy) this.sql.exec("UPDATE members SET slot=? WHERE id=? AND slot=0",slot,id);
        else delta+=this.sql.exec("INSERT OR IGNORE INTO members(id,slot) VALUES(?,?) RETURNING id",id,slot).toArray().length;
      }
      vacancies(slot,members(slot).length);
      delete s.transfer;
      return delta;
    };
    // A failed RPC can have committed remotely. Reconstruct routing from the
    // verified bundle before reusing any slot, even after a scheduler restart.
    if(s.transfer){
      const {slot,ids,legacy}=s.transfer;
      const {accounts}=await shard(this.envRef,slot).summary(slot);
      s.updated=t;s.pausedUntil=null;s.interval=6;
      this.storage.transactionSync(()=>{
        const delta=adopt(slot,ids.filter(id=>accounts[id]),legacy);
        this.stamp(slot,0,members(slot).map(id=>accounts[id]?.captured||0));
        persist(delta);
      });
      this.times=null;this.order=null;
      return;
    }
    // Backfill the timestamp index from verified summaries without rewriting history.
    if(!s.scanning && !s.indexReady && budget.writes+24<limits.writes &&
        budget.requests+20<limits.requests && budget.gbSeconds+12<limits.gbSeconds && Math.min(reset,snapshotDay+day)-t>45){
      const slots=this.sql.exec("SELECT DISTINCT slot FROM members WHERE slot>? ORDER BY slot LIMIT 16",s.indexAfter||0).toArray();
      if(slots.length){
        budget.requests+=slots.length+1;budget.writes+=slots.length+3;budget.gbSeconds+=12;
        s.interval=3;s.updated=t;persist();
        const rows=await Promise.all(slots.map(async ({slot})=>[slot,(await shard(this.envRef,slot).summary(slot)).accounts]));
        budget.gbSeconds+=Math.max(0.5,(now()-t)*0.2)-12;
        s.indexAfter=slots.at(-1).slot;
        this.storage.transactionSync(()=>{
          for(const [slot,accounts] of rows)this.stamp(slot,0,members(slot).map(id=>accounts[id]?.captured||0));
          persist();
        });
        this.times=null;
        return;
      }
      s.indexReady=true;
    }
    // Between 05:00 and 08:00 only enroll. The next sweep rebuilds
    // priorities from the last confirmed timestamps, including overdue slots.
    const between=snapshotDay!==cycle;
    const order=s.scanning && !between?this.plan(cycle):[];
    let slot=order.at(-1)?.[0];
    const retry=!between && !slot && s.retrySlots.length>0;
    const retryEntry=retry ? s.retrySlots[0] : null;
    if(retry) slot=retryEntry.slot ?? retryEntry;
    if(!between && !slot && s.scanning){
      s.scanning=false;s.indexReady=true;
      if(!s.missed && s.roundStart && s.refreshed>=s.roundStart)s.completed=t;
      if(s.roundStart && s.roundBatches>=10){
        const seconds=Math.max(3,(t-start)/s.roundBatches);
        const gb=Math.max(0.2,s.roundGb/s.roundBatches);
        s.capacity=Math.min(target,Math.floor(Math.min(64800/seconds,limits.gbSeconds/gb,limits.writes/dailyWrites,limits.requests/3)*Math.min(batch,s.roundStart/s.roundBatches)));
      }
    }
    // Interleave on the same alarm. Leave retries and the last slot uninterrupted.
    // Price remaining refreshes before spending surplus on another import.
    const pending=order.length+s.retrySlots.length;
    const seconds=Math.max(4,s.interval||4);
    const pressure=pending*seconds/Math.max(1,start+64800-t);
    const cadence=pressure<0.70 && order.at(-1)?.[1]<t-day ? 4 : pressure<0.35 ? 1 : pressure<0.55 ? 2 : pressure<0.70 ? 4 : Infinity;
    const mix=slot && !retry && order.length>1 && size<target && (s.groupBytes||0)<3900000000
      && (s.sinceImport??s.roundBatches??0)>=cadence && !s.failures && !(this.busyUntil>t)
      && budget.writes+pending*dailyWrites+3*batch+6+batch*6<=limits.writes
      && budget.requests+pending*3+2*batch+4<=limits.requests
      && budget.gbSeconds+pending*Math.max(0.8,(s.roundGb||0)/Math.max(1,s.roundBatches))+12<=limits.gbSeconds;
    if(mix) slot=undefined;
    const importing=!slot;
    let ids=slot ? members(slot) : legacyIds();
    if(retryEntry?.ids) ids=ids.filter(id=>retryEntry.ids.includes(id));
    const legacy=importing && !!ids.length;
    const fresh=importing && !legacy;
    s.updated=t;s.pausedUntil=null;
    // Keep the older conservative reserve for changes to existing slot indexes.
    const writes=legacy ? 3*batch+6 : fresh ? enrollmentWrites : dailyWrites;
    const requests=importing ? batch+4 : 3;
    const stop=Math.min(snapshotDay+day,reset);
    if(budget.writes+writes+batch*6>limits.writes || budget.requests+requests+batch>limits.requests ||
       budget.gbSeconds+12>limits.gbSeconds) {
      s.pausedUntil=reset;s.reason="budget or day boundary";persist();return;
    }
    if(stop-t<45) {
      s.pausedUntil=stop;s.reason="budget or day boundary";persist();return;
    }
    // Keep SQLite headroom for older individual histories, indexes and growth.
    if(s.groupBytes>=4250000000 || (fresh && s.groupBytes>=3900000000)){
      s.pausedUntil=reset;s.reason="storage";persist();return;
    }
    if(fresh && size>=target) {
      s.pausedUntil=reset;s.reason=null;persist();return;
    }
    budget.writes+=writes;budget.requests+=requests;budget.gbSeconds+=12;
    persist();
    const started=Date.now();
    const api=apiQueue(()=>this.busyUntil>now());
    api.stats.retries=0;
    let updatedPlayers=0, added=0, commitDirectory=null, stamps=null;
    try {
      const selected=[];let filled=false;
      if(importing){
        // Never stamp a partially filled group that still awaits its daily refresh.
        const free=s.free[0];
        slot=free && (!mix || (one("SELECT attempt FROM freshness WHERE slot=?",free)?.attempt>=cycle &&
          !s.retrySlots.some(r=>(r.slot??r)===free))) ? free : s.nextSlot++;
        const space=batch-members(slot).length;
        if(legacy) ids=ids.slice(0,space);
        else {
          s.retryPlayers??=[];
          const due=s.retryPlayers.filter(r=>r[3]<=t);
          s.retryPlayers=s.retryPlayers.filter(r=>r[3]>t);
          s.queue.unshift(...due);
          s.queue=s.queue.filter(([id,seen])=>seen>=t-30*day && !one("SELECT 1 FROM members WHERE id=?",id));
          if(!s.queue.length){await this.fillQueue(s,t,api);filled=true;}
          while(s.queue.length && ids.length<Math.min(space,target-size)){
            const row=s.queue.shift();
            if(!ids.includes(row[0]) && !one("SELECT 1 FROM members WHERE id=?",row[0])){
              ids.push(row[0]);selected.push(row);
            }
          }
        }
        if(ids.length){
          s.transfer={slot,ids,legacy};
          persist();
        }
      }
      const group=shard(this.envRef,slot);
      const {accounts,removed,bytes}=await group.summary(slot);
      s.shardBytes??={};
      s.shardBytes[slot%64]=bytes;
      s.groupBytes=Object.values(s.shardBytes).reduce((a,b)=>a+b,0);
      // A failed prefetch must not discard an otherwise valid batch.
      const prefetch=fresh && !filled && s.queue.length<batch*2 && size+ids.length<target
        ? this.fillQueue(s,t,api,batch*2).then(()=>null,e=>e) : null;
      api.stats.retries=retry ? ids.length : selected.filter(r=>r[2]).length;
      const info=await Promise.all(ids.map(async id=>{
        try {
          const old=this.history.getByName("v1/asia/"+id);
          const seed=importing ? await old.exportLegacy(String(id)) : null;
          const h=accounts[id];
          if(importing && h) throw Error("route");
          if(!importing && !h) return removed.includes(String(id)) ? {id,skip:true} : {id,error:"retry"};
          if(legacy && !seed) throw Error("missing legacy archive");
          const base=h?.captured ?? null;
          const last=h?.captured ?? seed?.captured;
          const previous=h?.headers ?? seed?.rows.filter(r=>r[0]===0);
          const keep=last>=snapshotDay;
          const rows=await collect("asia",String(id),!keep,previous,api.get);
          if(boundary("asia",now())!==snapshotDay || now()>=reset) throw Error("rollover");
          const oldBattles=previous?.find(r=>r[1]===0)?.[2];
          const current=rows?.find(r=>r[0]===0 && r[1]===0)?.[2];
          const expired=h && !keep && current===oldBattles && h.requested+31*day<=t;
          if(rows===null || expired){
            if(seed || h?.legacy){
              budget.requests++;budget.writes+=4;
              await old.purgeLegacy();
            }
            return importing ? {id,skip:true} : {id,base,ts:t,drop:true};
          }
          if(!keep && !rows.length) return (h || seed) ? {id,error:"retry"} : {id,skip:true};
          if(keep && !importing) return {id,current:true};
          const same=rows===previous;
          return {id,base,seed,ts:t,keep,same,headers:same ? previous : null,rows:same ? null : rows};
        }catch(e){return {id,error:e.message==="HTTP 429"?"throttle":"retry"};}
      }));
      const rosterError=await prefetch;
      const patches=info.filter(r=>!r.skip && !r.error && !r.current);
      const results=patches.length ? await group.apply(slot,patches) : {};
      const ok=[],skipped=[],failed=[];
      for(const item of info) {
        const result=item.error ?? (item.skip?"skip":item.current?"ok":results[item.id]);
        (result==="ok"?ok:result==="skip"?skipped:failed).push(item.id);
      }
      const throttled=api.stats.limited>0 || info.some(r=>r.error==="throttle");
      if(fresh){
        s.checked+=ids.length;
        for(const [id,seen,tries=0] of selected){
          if(!failed.includes(id))continue;
          if(throttled) s.queue.unshift([id,seen,tries]);
          else if(tries<2 && s.retryPlayers.length<128)
            s.retryPlayers.push([id,seen,tries+1,t+(tries?120:30)]);
        }
      }
      if(legacy && ids.length && !throttled && failed.length<4){
        s.legacyAfter=ids.at(-1);
        s.missed=(s.missed||0)+failed.length;
      }
      if(!importing){
        if(retry) s.retrySlots.shift();
        else s.scanAfter=slot;
        if(failed.length){
          if(!retry || throttled) s.retrySlots.push({slot,ids:failed});
          else s.missed=(s.missed||0)+failed.length;
        }
        // Count successful players once even when retrying a partially failed group.
        s.refreshed+=ok.filter(id=>!retry || results[id]==="ok").length;
      }
      if(legacy) s.refreshed+=ok.length;
      if(!fresh) budget.writes+=2*skipped.length;
      // Commit the directory, journal removal, totals and timing together.
      // Let transaction errors propagate so the persistent journal survives.
      commitDirectory=()=>{
        s.sinceImport=importing ? 0 : (s.sinceImport||0)+1;
        if(!fresh) updatedPlayers=ok.filter(id=>results[id]==="ok" && (accounts[id]?.captured||0)<cycle).length;
        if(!fresh) for(const id of skipped)
          added-=this.sql.exec("DELETE FROM members WHERE id=? AND slot=? RETURNING id",id,legacy?0:slot).toArray().length;
        if(importing) added+=adopt(slot,ok,legacy);
        else if(skipped.length) vacancies(slot,members(slot).length);
        if(fresh) budget.writes-=2*(batch-added);
        stamps=members(slot).map(id=>{
          const patch=patches.find(p=>p.id===id);
          if(results[id]==="ok" && patch)return patch.keep?patch.seed.captured:patch.ts;
          return accounts[id]?.captured||0;
        });
        if(ids.length || !importing)this.stamp(slot,cycle,stamps);
        if(!importing){
          s.roundBatches=(s.roundBatches||0)+1;
          s.roundGb=(s.roundGb||0)+(Date.now()-started)*0.00015+0.21;
        }
      };
      if(rosterError) throw rosterError;
      if(throttled || failed.length>=4) throw Error("upstream");
      const elapsed=Date.now()-started;
      const floor=fresh ? 4 : 3;
      const load=telemetry(s.samples||[],t);
      const highErrors=load.requests>=30 && load.failed/load.requests>=0.08;
      if(this.busyUntil>now() || elapsed>9000 || failed.length>=2 || highErrors){
        s.good=0;s.interval=Math.min(15,Math.max(8,s.interval+2));
      }else if(elapsed>6500){
        s.good=0;s.interval=Math.max(floor,Math.min(8,Math.ceil(elapsed/1000)));
      }else{
        s.good=(s.good||0)+1;
        if(s.good>=2){s.interval=Math.max(floor,Math.min(8,s.interval)-1);s.good=0;}
        s.interval=Math.max(floor,s.interval);
      }
      s.failures=0;s.reason=null;
    }catch(error){
      s.reason=/^(roster HTTP [0-9]+|clans|members|response type|upstream|Invalid roster|invalid group|busy)$/.test(error.message)
        ? error.message : ["AbortError","TimeoutError"].includes(error.name) ? "timeout" : "unavailable";
      s.interval=30;s.good=0;s.failures=(s.failures||0)+1;
      if(fresh && s.reason==="timeout"){
        s.reason="roster timeout";
        s.pausedUntil=now()+Math.min(120,15*2**Math.min(s.failures-1,3));
      }else s.pausedUntil=t+Math.min(3600,300*2**Math.min(s.failures-1,4));
      if(s.failures>=3 && fresh && s.reason.startsWith("roster HTTP") && !api.stats.limited) s.clans.shift();
    }
    budget.gbSeconds+=Math.ceil((Date.now()-started)*0.015)/100+0.2-12;
    budget.gbSeconds=Math.ceil(budget.gbSeconds*100)/100;
    this.storage.transactionSync(()=>{
      commitDirectory?.();
      const finished=now();
      s.samples=(s.samples || []).filter(([ts])=>ts>=finished-300);
      s.samples.push([finished,Math.max(0,added),api.stats,updatedPlayers]);
      if (fresh && !s.failures && added>0) {
        const weight=s.pace ? 0.1 : 1;
        const blend=(key,value)=>Math.round(((s.pace?.[key]||0)*(1-weight)+value*weight)*100)/100;
        s.pace={seconds:blend("seconds",Math.max(s.interval,finished-t+1)),
          added:blend("added",added),gb:blend("gb",(Date.now()-started)*0.00015+0.2)};
      }
      persist(added);
    });
    if(stamps){
      this.times?.set(slot,stamps);
      if(!importing && !retry)order.pop();
    }
  }
}
