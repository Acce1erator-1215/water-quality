import { DurableObject } from "cloudflare:workers";
import { parseRequest, boundary, collect, day } from "./collect.js";
import { append, select, pack, readArchive } from "./archive.js";

const seconds = () => Math.floor(Date.now()/1000);
const reply = (body,status = 200) => Response.json(body, {status, headers:{"Cache-Control":"private, no-store"}});

import { population } from "./population.js";
export { Population } from "./population.js";

export default {
  async scheduled(event,env) {
    await population(env).ensureScheduled();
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
    this.sql.exec("CREATE TABLE IF NOT EXISTS history (captured INTEGER PRIMARY KEY, counters TEXT NOT NULL)");
  }

  // Internal RPC only. Never accept managed enrollments from a public client.
  async enroll(id) {
    if (!/^[1-9][0-9]{0,9}$/.test(id)) return "skip";
    if (this.pending) await this.pending.catch(()=>{});
    if (this.pending) return "retry";
    try {
      this.pending = (async()=>{
        const profile=await this.store.get("profile");
        if (profile?.captured >= boundary("asia",seconds())) {
          await this.store.put("profile",{...profile,managed:true,requested:seconds()});
          return true;
        }
        return this.refresh("asia",id,seconds(),true);
      })().finally(()=>{ this.pending=null; });
      return await this.pending ? "ok" : "skip";
    } catch (e) { return e.message==="HTTP 429" ? "throttle" : "retry"; }
  }

  async refresh(region,id,requested,enrolling=false) {
    const now = seconds();
    const cutoff = boundary(region,now);
    const archive = await readArchive(this.sql);
    const profile = await this.store.get("profile");
    const capture = !archive || archive.captured < cutoff;
    // Even on a cache hit the profile must still be public before returning counters.
    const rows = await collect(region,id,capture,archive?.rows);
    if (rows === null || (capture && !rows.length)) {
      if (profile?.managed) await population(this.bindings).remove(Number(id));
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
    this.lastLookup = seconds();
    try {
      // A second client can encounter the same player. This write-only path never
      // returns stored data or contacts Vortex twice in one server day.
      if (watch) {
        const profile = await this.store.get("profile");
        const cutoff = boundary(region,this.lastLookup);
        if (profile?.captured >= cutoff && profile.requested >= cutoff)
          return new Response(null,{status:204});
      }
      if (!this.pending) {
        this.pending = this.refresh(region,id,seconds()).finally(() => {this.pending = null;});
      }
      if (!await this.pending) return reply({error:"unavailable"},404);
      if (watch) return new Response(null,{status:204});
      const snapshot = select(await readArchive(this.sql),seconds()-days*day);
      return reply({region,id,...snapshot,
        next:Math.floor((await this.store.getAlarm())/1000)});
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
