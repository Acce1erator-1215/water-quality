import { DurableObject } from "cloudflare:workers";
import { parseRequest, boundary, collect, day } from "./collect.js";

const seconds = () => Math.floor(Date.now()/1000);
const reply = (body,status = 200) => Response.json(body, {status, headers:{"Cache-Control":"private, no-store"}});

export default {
  async fetch(request,env) {
    const query = parseRequest(request);
    if (!query) return reply({error:"request"},400);
    const {success} = await env.QUERIES.limit({key:request.headers.get("CF-Connecting-IP") || "unknown"});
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
    const last = this.sql.exec("SELECT MAX(captured) AS ts FROM history").one().ts || 0;
    // Re-check public visibility even on a cache hit.
    const rows = await collect(region,id,last < cutoff);
    if (rows === null) {
      this.sql.exec("DELETE FROM history");
      await this.store.delete("profile");
      await this.store.deleteAlarm();
      return false;
    }
    requested = Math.max(requested, this.lastLookup || 0);
    const expires = requested + 31 * day;
    const alarm = Math.min(expires,cutoff + day + (Number(id) % 600));
    await this.store.put("profile",{region,id,requested});
    await this.store.setAlarm(alarm*1000);
    this.sql.exec("DELETE FROM history WHERE captured < ?", now - 31*day);
    if (rows.length && last < cutoff)
      this.sql.exec("INSERT OR IGNORE INTO history VALUES (?,?)",now,JSON.stringify(rows));
    return true;
  }

  async fetch(request) {
    const {region,id,days} = parseRequest(request);
    this.lastLookup = seconds();
    try {
      if (!this.pending) {
        this.pending = this.refresh(region,id,seconds()).finally(() => {this.pending = null;});
      }
      if (!await this.pending) return reply({error:"unavailable"},404);
      const now = seconds();
      const rows = this.sql.exec("SELECT captured,counters FROM history WHERE captured >= ? ORDER BY captured LIMIT 1",
        now-days*day).toArray();
      const row = rows[0];
      return reply({region,id,captured:row?.captured ?? null, rows:row ? JSON.parse(row.counters) : [],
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
