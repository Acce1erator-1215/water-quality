import { DurableObject } from "cloudflare:workers";
import { parseRequest, boundary, collect, day } from "./collect.js";
import { append, select, pack, readArchive } from "./archive.js";

const seconds = () => Math.floor(Date.now()/1000);
const reply = (body,status = 200) => Response.json(body, {status, headers:{"Cache-Control":"private, no-store"}});

import { readReport } from "./quota.js";
import { population } from "./population.js";
import {shard} from "./groups.js";
export {Groups} from "./groups.js";
export { Population } from "./population.js";

export default {
  async scheduled(event,env) {
    const scheduler=population(env);
    if(event.cron==="*/3 * * * *"){
      const at=seconds();
      try{
        const report=await readReport(env,at);
        if(report)await scheduler.receiveReport(report);
      }catch{
        // Do not log headers, account details or upstream payloads. Age the last good reading.
        console.warn("Account usage unavailable");
      }
      return;
    }
    await scheduler.ensureScheduled();
  },
  async fetch(request,env) {
    if (request.method==="GET" && new URL(request.url).pathname==="/v1/coverage") {
      const limit=await env.QUERIES.limit({key:request.headers.get("CF-Connecting-IP") || "unknown"});
      if (!limit.success) return reply({error:"rate"},429);
      return reply(await population(env).status());
    }
    const query = parseRequest(request);
    if (!query) return reply({error:"request"},400);
    const limiter = query.watch ? env.ENROLLMENTS : env.QUERIES;
    const {success} = await limiter.limit({key:request.headers.get("CF-Connecting-IP") || "unknown"});
    if (!success) return reply({error:"rate"},429);
    if(query.region==="asia"){
      try {
        const slot=await population(env).route(Number(query.id));
        // During the short handover, serve only a verified existing snapshot.
        if(slot<0){
          const legacy=await env.HISTORY.getByName("v1/asia/"+query.id).exportLegacy(query.id);
          if(!legacy) return reply({error:"migrating"},503);
          if(!await collect("asia",query.id,false)) return reply({error:"unavailable"},404);
          if(query.watch) return new Response(null,{status:204});
          return reply({region:"asia",id:query.id,...select(legacy,seconds()-query.days*day),next:seconds()+60});
        }
        if(slot>0){
          const data=await shard(env,slot).lookup(slot,query.id,query.days,query.watch);
          if(!data) return reply({error:"unavailable"},404);
          return query.watch ? new Response(null,{status:204}) : reply(data);
        }
      } catch { return reply({error:"upstream"},503); }
    }
    const object = env.HISTORY.getByName("v1/" + query.region + "/" + query.id);
    return object.fetch(request);
  }
};

export class PlayerHistory extends DurableObject {
  constructor(ctx,env) {
    super(ctx,env);
    this.store = ctx.storage;
    this.bindings = env;
    this.sql = ctx.storage.sql;
  }

  init() {
    this.sql.exec("CREATE TABLE IF NOT EXISTS history (captured INTEGER PRIMARY KEY, counters TEXT NOT NULL)");
  }

  // Internal RPC. Never create a SQLite table for a previously unseen account.
  async exportLegacy(id) {
    if (this.pending) await this.pending;
    if (!this.sql.exec("PRAGMA table_info(history)").toArray().length) return null;
    const a=await readArchive(this.sql);
    if(!a) return null;
    const profile=a.profile ?? await this.store.get("profile");
    if(profile && (String(profile.id)!==id || profile.region!=="asia")) throw Error("identity");
    a.profile={...profile,region:"asia",id,captured:a.captured,requested:profile?.requested ?? a.captured};
    return a;
  }

  async purgeLegacy() {
    if (this.pending) await this.pending;
    if (this.sql.exec("PRAGMA table_info(history)").toArray().length)
      this.sql.exec("DELETE FROM history");
    await this.store.delete("profile");
    await this.store.deleteAlarm();
  }

  // Internal only. The scheduler does remote I/O once for the whole batch.
  async commitDaily(id, rows, stamp, fresh, headers=null) {
    if (this.pending) return "retry";
    this.pending=this.refresh("asia",id,fresh ? stamp : 0,true,{rows,headers})
      .finally(()=>{this.pending=null;});
    return await this.pending ? "ok" : "skip";
  }

  async refresh(region,id,requested,enrolling=false,job=null) {
    // A request may have resolved the old route before migration started.
    if (!job && region==="asia" && this.bindings.GROUPS && await population(this.bindings).route(+id)!==0)
      throw Error("migrating");
    this.init();
    const now = seconds();
    const cutoff = boundary(region,now);
    const archive = await readArchive(this.sql);
    const profile = archive?.profile ?? await this.store.get("profile");
    if (job && archive?.profile && archive.captured >= cutoff && job.rows !== null) return true;
    if (job?.rows==="same" && JSON.stringify(job.headers)!==JSON.stringify(archive?.rows.filter(r=>r[0]===0)))
      throw Error("stale baseline");
    const capture = !archive || archive.captured < cutoff;
    // Even on a cache hit the profile must still be public before returning counters.
    const rows = job ? (job.rows==="same" ? archive?.rows : job.rows)
                     : await collect(region,id,capture,archive?.rows);
    if (job && !rows && rows!==null) throw Error("stale baseline");
    if (rows === null || (capture && !rows.length)) {
      if (profile?.managed && !job) await population(this.bindings).remove(Number(id));
      this.sql.exec("DELETE FROM history");
      await this.store.delete("profile");
      await this.store.deleteAlarm();
      return false;
    }
    const managed = enrolling || !!profile?.managed;
    // Keep active public players in the cohort. Stale records still expire after 31 days.
    const battles = list => list?.find(r=>r[0]===0 && r[1]===0)?.[2];
    if (managed && capture && battles(rows)>battles(archive?.rows)) requested = now;
    requested = Math.max(requested, this.lastLookup || 0);
    if (managed) {
      requested=Math.max(requested,profile?.requested || 0);
      if (requested && now>=requested+31*day && job) {
        this.sql.exec("DELETE FROM history");
        await this.store.delete("profile");
        await this.store.deleteAlarm();
        return false;
      }
      if (!capture && archive.profile && requested < (profile.requested+day)) return true;
      const next=capture ? append(archive,now,rows) : {...archive};
      next.profile={region,id,managed:true,requested:requested || now,captured:next.captured};
      const bytes=await pack(next);
      this.sql.exec("INSERT INTO history VALUES(0,?) ON CONFLICT(captured) DO UPDATE SET counters=excluded.counters",bytes);
      if (!archive?.profile && profile) {
        this.sql.exec("DELETE FROM history WHERE captured > 0");
        await this.store.delete("profile");
        await this.store.deleteAlarm();
      }
      return true;
    }
    if (!capture && profile?.requested >= cutoff) return true;
    const expires = requested + 31 * day;
    const alarm = Math.min(expires,cutoff + day + (Math.imul(Number(id),2654435761) >>> 0) % (12*3600));
    if (capture && rows.length) {
      const packed = await pack(append(archive,now,rows));
      // Keep the existing archive until packing succeeds. Both writes share one transaction.
      this.sql.exec("INSERT OR REPLACE INTO history VALUES (0,?)",packed);
      this.sql.exec("DELETE FROM history WHERE captured > 0");
    }
    await this.store.put("profile",{region,id,requested,managed,captured: capture && rows.length ? now : archive?.captured});
    await this.store.setAlarm(alarm*1000);
    return true;
  }

  async fetch(request) {
    const {region,id,days,watch} = parseRequest(request);
    this.init();
    this.lastLookup = seconds();
    try {
      // A second client can encounter the same player. This write-only path never
      // returns stored data or contacts Vortex twice in one server day.
      if (watch) {
        const profile = await this.store.get("profile") ?? (await readArchive(this.sql))?.profile;
        const cutoff = boundary(region,this.lastLookup);
        if (profile?.captured >= cutoff && (profile.managed || profile.requested >= cutoff))
          return new Response(null,{status:204});
      }
      if (!this.pending) {
        this.pending = this.refresh(region,id,seconds()).finally(() => {this.pending = null;});
      }
      if (!await this.pending) return reply({error:"unavailable"},404);
      if (watch) return new Response(null,{status:204});
      const snapshot = select(await readArchive(this.sql),seconds()-days*day);
      return reply({region,id,...snapshot,
        next:Math.floor((await this.store.getAlarm())/1000) || boundary(region,seconds())+day});
    } catch (error) {
      return reply({error:"upstream",reason:/^(HTTP \d+|missing mode|missing pvp|inconsistent pvp\w*|counter \w+|statistics|account)$/.test(error.message) ? error.message : "unavailable"},503);
    }
  }

  async alarm() {
    const profile = await this.store.get("profile");
    if (!profile) return;
    if (this.pending) {
      try { await this.pending; }
      catch { await this.store.setAlarm((seconds()+3600)*1000); }
      return;
    }
    const {region,id,requested} = profile;
    if(region==="asia" && this.bindings.GROUPS){
      const slot=await population(this.bindings).route(+id);
      if(slot>0) return;
      if(slot<0) {await this.store.setAlarm((seconds()+300)*1000);return;}
    }
    if (seconds() >= requested + 31 * day) {
      if (profile.managed) await population(this.bindings).remove(Number(id));
      this.sql.exec("DELETE FROM history");
      await this.store.delete("profile");
      return;
    }
    try {
      this.pending = this.refresh(region,id,requested).finally(() => {this.pending = null;});
      await this.pending;
    } catch {
      await this.store.setAlarm((seconds()+3600)*1000);
    }
  }
}
