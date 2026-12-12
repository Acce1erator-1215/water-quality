import { DurableObject } from "cloudflare:workers";
import { parseRequest, boundary, collect, day } from "./collect.js";
import { append, select, pack, readArchive } from "./archive.js";

const seconds = () => Math.floor(Date.now()/1000);
const reply = (body,status = 200) => Response.json(body, {status, headers:{"Cache-Control":"private, no-store"}});

export default {
  async fetch(request,env) {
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
    this.sql = ctx.storage.sql;
    this.sql.exec("CREATE TABLE IF NOT EXISTS history (captured INTEGER PRIMARY KEY, counters TEXT NOT NULL)");
  }

  async refresh(region,id,requested) {
    const now = seconds();
    const cutoff = boundary(region,now);
    const archive = await readArchive(this.sql);
    const capture = !archive || archive.captured < cutoff;
    // Even on a cache hit the profile must still be public before returning counters.
    const rows = await collect(region,id,capture,archive?.rows);
    if (rows === null) {
      this.sql.exec("DELETE FROM history");
      await this.store.delete("profile");
      await this.store.deleteAlarm();
      return false;
    }
    requested = Math.max(requested, this.lastLookup || 0);
    const expires = requested + 31 * day;
    const alarm = Math.min(expires,cutoff + day + (Number(id) % 600));
    if (capture && rows.length) {
      const packed = await pack(append(archive,now,rows));
      // Keep the existing archive until packing succeeds. Both writes share one transaction.
      this.sql.exec("INSERT OR REPLACE INTO history VALUES (0,?)",packed);
      this.sql.exec("DELETE FROM history WHERE captured > 0");
    }
    await this.store.put("profile",{region,id,requested,captured: capture && rows.length ? now : archive?.captured});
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
