import { DurableObject } from "cloudflare:workers";
import { candidates } from "./candidates.js";
import { day } from "./collect.js";

export const target = 15000;
const batch = 12;
const base = "https://clans.worldofwarships.asia/api/";
const now = () => Math.floor(Date.now()/1000);
export const population = env => env.POPULATION.getByName("asia-v1");

async function get(path) {
  const response = await fetch(base+path,{redirect:"manual",signal:AbortSignal.timeout(12000)});
  if (!response.ok) throw Error("roster HTTP "+response.status);
  if (!response.headers.get("content-type")?.includes("json")) throw Error("response type");
  return response.json();
}

// One scheduler for the whole region. No public method accepts IDs or advances the cursor.
export class Population extends DurableObject {
  constructor(ctx,env) {
    super(ctx,env);
    this.history = env.HISTORY;
    this.storage = ctx.storage;
    this.sql = ctx.storage.sql;
    this.sql.exec("CREATE TABLE IF NOT EXISTS members (id INTEGER PRIMARY KEY)");
    this.sql.exec("CREATE TABLE IF NOT EXISTS progress (id INTEGER PRIMARY KEY, size INTEGER, cursor TEXT)");
    this.sql.exec("INSERT OR IGNORE INTO progress VALUES(1,0,'{}')");
    if (ctx.blockConcurrencyWhile) ctx.blockConcurrencyWhile(() => this.ensureScheduled());
  }
  async ensureScheduled() {
    if (this.status().enrolled < target && await this.storage.getAlarm() === null)
      await this.storage.setAlarm(Date.now()+1000);
  }
  async alarm() {
    // Arm the next batch before collecting. The hourly Cron repairs a lost alarm.
    if (this.status().enrolled>=target) return;
    await this.storage.setAlarm(Date.now()+60000);
    await this.tick();
  }
  status() {
    const {size,cursor} = this.sql.exec("SELECT size,cursor FROM progress WHERE id=1").one();
    const {checked,updated,pausedUntil,failures,reason} = JSON.parse(cursor);
    return {region:"asia",target,enrolled:size,checked:checked || 0,updated:updated || null,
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
    if (size >= target || s.pausedUntil > t || s.updated >= t-40) return;
    s.pausedUntil=null;
    const accepted=[];
    try {
      // Work through the most active clans on each page first. Keep the candidate queue short-lived.
      s.queue=s.queue.filter(([id,seen])=>seen>=t-30*day);
      for (let i=0; i<2 && s.queue.length<batch; i++) {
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
      const ids=[];
      while (s.queue.length && ids.length<Math.min(batch,target-size)) {
        const row=s.queue.shift();
        const [id]=row;
        if (!ids.includes(id) && !this.sql.exec("SELECT 1 FROM members WHERE id=?",id).toArray().length)
          { ids.push(id); selected.push(row); }
      }
      // Two concurrent player reads at most. A Vortex throttle pauses the entire job.
      let unavailable=0;
      for (let i=0; i<ids.length; i+=2) {
        const results=await Promise.all(ids.slice(i,i+2).map(async id=>{
          try { return await this.history.getByName("v1/asia/"+id).enroll(String(id)); }
          catch { return "retry"; }
        }));
        s.checked+=results.length;
        for (const [j,result] of results.entries()) {
          if (result==="retry") unavailable++;
          if (result==="ok") accepted.push(ids[i+j]);
        }
        if (results.includes("throttle") || unavailable>=4) {
          // Retry on a later pass. Do not keep sending traffic into an outage.
          s.queue.unshift(...selected.slice(i+2));
          throw Error("upstream");
        }
      }
      s.failures=0;
      s.reason=null;
    } catch (error) {
      s.reason=/^(roster HTTP [0-9]+|clans|members|response type|upstream|Invalid roster)$/.test(error.message)
        ? error.message : error.name==="TimeoutError" ? "timeout" : "unavailable";
      s.failures++;
      s.pausedUntil=t+Math.min(3600,300*2**Math.min(s.failures-1,4));
      if (s.failures>=3) s.clans.shift();
    }
    let added=0;
    for (const id of accepted)
      added+=this.sql.exec("INSERT OR IGNORE INTO members VALUES(?) RETURNING id",id).toArray().length;
    if (size+added>=target) { s.clans=[]; s.queue=[]; }
    s.updated=t;
    this.sql.exec("UPDATE progress SET size=size+?,cursor=? WHERE id=1",added,JSON.stringify(s));
  }
}
