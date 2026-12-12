import { DurableObject } from "cloudflare:workers";
import { candidates } from "./candidates.js";
import { boundary, collect, day, fetchJson } from "./collect.js";

export const target = 40000;
const batch = 6;
// Keep ten percent outside the estimated background budget.
const limits = {writes:90000, requests:90000, gbSeconds:11700};
const utcDay = t=>Math.floor(t/day);
const base = "https://clans.worldofwarships.asia/api/";
const now = () => Math.floor(Date.now()/1000);
export const population = env => env.POPULATION.getByName("asia-v1");

const get = path=>fetchJson(base+path,12000,"roster ");

// One scheduler for the whole region. No public method accepts IDs or advances the cursor.
export class Population extends DurableObject {
  constructor(ctx,env) {
    super(ctx,env);
    this.history = env.HISTORY;
    this.storage = ctx.storage;
    this.sql = ctx.storage.sql;
    this.sql.exec("CREATE TABLE IF NOT EXISTS blocks (slot INTEGER PRIMARY KEY, headers TEXT)");
    this.sql.exec("CREATE TABLE IF NOT EXISTS members (id INTEGER PRIMARY KEY)");
    this.sql.exec("CREATE TABLE IF NOT EXISTS progress (id INTEGER PRIMARY KEY, size INTEGER, cursor TEXT)");
    this.sql.exec("INSERT OR IGNORE INTO progress VALUES(1,0,'{}')");
    if (ctx.blockConcurrencyWhile) ctx.blockConcurrencyWhile(() => this.ensureScheduled());
  }
  async ensureScheduled() {
    if (await this.storage.getAlarm() === null)
      await this.storage.setAlarm(Date.now()+1000);
  }
  async alarm() {
    // On an exception the platform retries the alarm. Cron repairs missing alarms.
    await this.tick();
    const state=this.status();
    const delay=state.pausedUntil ? Math.max(15,state.pausedUntil-now()) : state.interval;
    await this.storage.setAlarm(Date.now()+(state.pausedUntil ? delay*1000 : Math.max(1000,delay*1000-(Date.now()-state.updated*1000))));
  }
  status() {
    const {size,cursor} = this.sql.exec("SELECT size,cursor FROM progress WHERE id=1").one();
    const {checked,updated,pausedUntil,failures,reason,budget,interval,refreshed,scanning,samples=[],pace} = JSON.parse(cursor);
    const at=now();
    const recent=samples.filter(([ts])=>ts>=at-300);
    const elapsed=Math.min(300,at-(recent[0]?.[0] ?? at));
    const added=recent.slice(1).reduce((total,row)=>total+row[1],0);
    const speed=elapsed>=30 ? Math.round(added*3600/elapsed) : null;
    return {region:"asia",target,enrolled:size,interval:interval || 15,refreshed:refreshed || 0,
      at,scanning:!!scanning,speed,elapsed,pace,batch,
      budget:budget?.date===utcDay(at) ? budget : null,limits,checked:checked || 0,updated:updated || null,
      pausedUntil:pausedUntil || null,failures:failures || 0, reason:reason || null};
  }
  async remove(id) {
    if (this.sql.exec("DELETE FROM members WHERE id=? RETURNING id",id).toArray().length)
      this.sql.exec("UPDATE progress SET size=size-1 WHERE id=1");
    if (this.storage.getAlarm) await this.ensureScheduled();
  }
  async tick() {
    if (this.running) return;
    this.running=true;
    try { await this.advance(); } finally { this.running=false; }
  }
  async advance() {
    const t=now();
    const {size,cursor} = this.sql.exec("SELECT size,cursor FROM progress WHERE id=1").one();
    const s = {offset:0, clans:[], queue:[], checked:0, failures:0, ...JSON.parse(cursor)};
    if (s.pausedUntil > t || s.updated >= t-5) return;
    if (s.budget?.date!==utcDay(t))
      s.budget={date:utcDay(t),writes:0,requests:0,gbSeconds:0};
    const budget=s.budget;
    const reset=(utcDay(t)+1)*day;
    const cycle=boundary("asia",t);
    if (s.cycle!==cycle) {
      s.cycle=cycle; s.slot=0; s.lastId=0; s.refreshed=0; s.retries=[];
      // Existing objects still have alarms on the migration day.
      s.scanning=!!s.initialized;
      s.initialized=true;
    }
    const due=s.scanning ? this.sql.exec("SELECT id FROM members WHERE id>? ORDER BY id LIMIT ?",s.lastId,batch).toArray().map(r=>r.id) : [];
    if (!due.length) s.scanning=false;
    const retrying=!due.length && s.retries.length>0;
    if (retrying) due.push(...s.retries.splice(0,batch));
    const fresh=!due.length;
    s.updated=t;
    s.pausedUntil=null;
    s.interval=s.interval || 15;
    const persist=added=>this.sql.exec("UPDATE progress SET size=size+?,cursor=? WHERE id=1",added,JSON.stringify(s));
    // Persist reservation before fan-out. Leave headroom for the interactive APIs,
    // migrations, alarm retries and the separate usage service.
    const cost=fresh ? 3*batch+4 : batch+4;
    if (budget.writes+cost+4*batch>limits.writes || budget.requests+8>limits.requests ||
        budget.gbSeconds+6>limits.gbSeconds || reset-t<45 || cycle+day-t<45) {
      if (retrying) s.retries.unshift(...due);
      s.pausedUntil=Math.min(reset,cycle+day);
      s.reason="budget or day boundary";
      persist(0);return;
    }
    if (fresh && size>=target) {
      s.pausedUntil=cycle+day;s.reason=null;persist(0);return;
    }
    budget.writes+=cost;budget.requests+=8;budget.gbSeconds+=6;
    if (retrying) s.retries.unshift(...due);
    persist(0);
    if (retrying) s.retries.splice(0,due.length);
    const accepted=[];
    const started=Date.now();
    try {
      // Work through the most active clans on each page first. Keep the candidate queue short-lived.
      s.queue=s.queue.filter(([id,seen])=>seen>=t-30*day);
      for (let i=0; fresh && i<2 && s.queue.length<batch; i++) {
        if (!s.clans.length) {
          const page=await get("search/clans/?search=&limit=100&battle_type=pvp&offset="+s.offset);
          if (!Array.isArray(page.clans)) throw Error("clans");
          s.offset+=page.clans.length;
          if (!page.clans.length || s.offset >= page._meta_?.total) s.offset=0;
          s.clans=page.clans.filter(c=>c.is_hidden_by_account===false && Number.isSafeInteger(c.id)
            && c.table_fields?.average_battles_daily>0)
            .sort((a,b)=>b.table_fields.average_battles_daily-a.table_fields.average_battles_daily)
            .map(c=>c.id);
          if (!s.clans.length) break;
        }
        const roster=await get("members/"+s.clans[0]+"/");
        if (roster.status!=="ok") throw Error("members");
        const ids=candidates(roster.items,t);
        const last=new Map(roster.items.map(p=>[p.id,p.last_battle_time]));
        for (const id of ids) s.queue.push([id,last.get(id)]);
        s.queue.sort((a,b)=>b[1]-a[1]);
        s.clans.shift();
      }
      const selected=[];
      const ids=[...due];
      while (fresh && s.queue.length && ids.length<Math.min(batch,target-size)) {
        const row=s.queue.shift();
        const [id]=row;
        if (!ids.includes(id) && !this.sql.exec("SELECT 1 FROM members WHERE id=?",id).toArray().length)
          { ids.push(id); selected.push(row); }
      }
      // Fixed number of slots. Always key by account as membership may shift.
      const cacheable=!fresh && !retrying;
      const slot=s.slot || 0;
      const cache=cacheable ? this.sql.exec("SELECT headers FROM blocks WHERE slot=?",slot).toArray()[0] : null;
      const prior=JSON.parse(cache?.headers || "{}");
      const headersById={};
      const results=await Promise.all(ids.map(async id=>{
        try {
          const obj=this.history.getByName("v1/asia/"+id);
          const headers=prior[id];
          const rows=await collect("asia",String(id),true,headers);
          const same=rows && rows===headers;
          const result=await obj.commitDaily(String(id),same ? "same" : rows,t,fresh,same ? headers : null);
          if (result==="ok" && cacheable) headersById[id]=rows.filter(row=>row[0]===0);
          return result;
        } catch (e) { return e.message==="HTTP 429" ? "throttle" : "retry"; }
      }));
      if (cacheable) {
        const encoded=JSON.stringify(headersById);
        if (encoded!==cache?.headers)
          this.sql.exec("INSERT INTO blocks VALUES(?,?) ON CONFLICT(slot) DO UPDATE SET headers=excluded.headers",slot,encoded);
        s.slot=slot+1;
      }
      if (fresh) s.checked+=ids.length;
      else if (!retrying) s.lastId=ids.at(-1);
      let failed=0;
      for (const [i,result] of results.entries()) {
        if (result==="ok") {
          if (fresh) accepted.push(ids[i]); else s.refreshed++;
        } else if (result==="skip") {
          if (!fresh) {await this.remove(ids[i]); budget.writes+=4;}
        } else {
          failed++;
          if (!fresh && (!retrying || results.includes("throttle"))) s.retries.push(ids[i]);
          if (fresh && result==="throttle") s.queue.unshift(selected[i]);
        }
      }
      if (results.includes("throttle") || failed>=4) throw Error("upstream");
      s.good=failed ? 0 : (s.good||0)+1;
      if (failed) s.interval=Math.max(15,s.interval);
      else if (s.good>=5) s.interval=8;
      s.failures=0;
      s.reason=null;
    } catch (error) {
      s.reason=/^(roster HTTP [0-9]+|clans|members|response type|upstream|Invalid roster)$/.test(error.message)
        ? error.message : ["AbortError","TimeoutError"].includes(error.name) ? "timeout" : "unavailable";
      s.interval=30;s.good=0;s.failures++;
      s.pausedUntil=t+Math.min(3600,300*2**Math.min(s.failures-1,4));
      if (s.failures>=3 && fresh && s.reason!=="upstream") s.clans.shift();
    }
    let added=0;
    for (const id of accepted)
      added+=this.sql.exec("INSERT OR IGNORE INTO members VALUES(?) RETURNING id",id).toArray().length;
    if (size+added>=target) { s.clans=[]; s.queue=[]; }
    budget.gbSeconds+=Math.ceil((Date.now()-started)*0.014)/100+0.12-6;
    budget.gbSeconds=Math.ceil(budget.gbSeconds*100)/100;
    // Reuse the progress write. Count successful inserts, not HTTP attempts.
    const finished=now();
    s.samples=(s.samples || []).filter(([ts])=>ts>=finished-300);
    s.samples.push([finished,added]);
    if (fresh && !s.failures && added) {
      const weight=s.pace ? 0.1 : 1;
      const blend=(key,value)=>Math.round(((s.pace?.[key]||0)*(1-weight)+value*weight)*100)/100;
      s.pace={seconds:blend("seconds",Math.max(s.interval,finished-t+1)),
        added:blend("added",added),gb:blend("gb",(Date.now()-started)*0.00014+0.12)};
    }
    persist(added);
  }
}
