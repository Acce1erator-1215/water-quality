import { DurableObject } from "cloudflare:workers";
import peaksModule from "./metrics/peaks.wasm";
import { createPeakProjection } from "./metrics/peaks.js";

const projectPeaks = createPeakProjection(peaksModule);

const minute = 60_000;
const bucket = 5 * minute;
const day = 24 * 60 * minute;
const retention = 30 * day;
const sessionBytes = 32;
const ranges = {
  "24h": [day, bucket],
  "7d": [7 * day, 60 * minute],
  "30d": [retention, 3 * 60 * minute]
};

const floorTime = (time, step) => Math.floor(time / step) * step;
const noCache = { "Cache-Control": "no-store" };

// A failed storage read must never look like zero players or an empty history.
function unavailable() {
  return Response.json({error:"storage unavailable"}, {
    status:503,headers:{...noCache,"Retry-After":"60"}
  });
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/api/coverage" && request.method==="GET") {
      const cache=caches.default;
      const key=new Request(new URL("/api/coverage",url));
      const cached=await cache.match(key);
      if (cached) return cached;
      let result;
      try { result=await env.RECENT.fetch("https://recent.internal/v1/coverage"); }
      catch { return unavailable(); }
      if (!result.ok) return new Response(null,{status:503,headers:noCache});
      const response=Response.json(await result.json(),{headers:{"Cache-Control":"public, max-age=15"}});
      await cache.put(key,response.clone());
      return response;
    }
    if (url.pathname === "/api/heartbeat") {
      if (request.method !== "POST") return new Response(null, { status: 405, headers: { Allow: "POST" } });
      if (request.headers.get("Content-Type") !== "application/octet-stream" ||
          request.headers.get("Content-Length") !== String(sessionBytes)) {
        return new Response(null, { status: 400 });
      }

      const session = await request.text();
      if (!/^[a-f0-9]{32}$/.test(session)) return new Response(null, { status: 400 });
      // Forward just an ephemeral ID digest. The storage object never receives the request metadata.
      const hash = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(session));
      const key = Array.from(new Uint8Array(hash), byte => byte.toString(16).padStart(2, "0")).join("");
      try { await env.USAGE.getByName("water-quality").record(key); }
      catch { return unavailable(); }
      return new Response(null, { status: 204, headers: noCache });
    }

    if (url.pathname === "/api/stats") {
      if (request.method !== "GET") return new Response(null, { status: 405, headers: { Allow: "GET" } });
      const range = url.searchParams.get("range") ?? "24h";
      if (!Object.hasOwn(ranges, range)) return new Response(null, { status: 400 });
      try {
        const result = await env.USAGE.getByName("water-quality").summary(range);
        return Response.json(result, { headers: noCache });
      } catch { return unavailable(); }
    }

    return new Response(null, { status: 404 });
  }
};

export class Usage extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.storage = ctx.storage;
    this.sql = ctx.storage.sql;
    this.sql.exec(`
      CREATE TABLE IF NOT EXISTS active_sessions (id TEXT PRIMARY KEY, seen INTEGER NOT NULL) WITHOUT ROWID;
      CREATE INDEX IF NOT EXISTS active_seen ON active_sessions (seen);
      CREATE TABLE IF NOT EXISTS samples (time INTEGER PRIMARY KEY, peak INTEGER NOT NULL);
    `);
  }

  async record(id) {
    const now = Date.now();
    this.storage.transactionSync(() => {
      this.sql.exec(`
        INSERT INTO active_sessions VALUES (?, ?)
        ON CONFLICT(id) DO UPDATE SET seen = excluded.seen
        WHERE excluded.seen - seen >= 45000
      `, id, now);
      this.#sample(now);
    });
    await this.#schedule(now);
  }

  async alarm() {
    const now = Date.now();
    this.storage.transactionSync(() => this.#sample(now));
    await this.#schedule(now);
  }

  #sample(now) {
    this.sql.exec("DELETE FROM active_sessions WHERE seen <= ?", now - bucket);
    this.sql.exec("DELETE FROM samples WHERE time < ?", floorTime(now - retention, bucket));
    const { online } = this.sql.exec("SELECT count(*) AS online FROM active_sessions").one();
    if (online > 0) {
      this.sql.exec(`
        INSERT INTO samples VALUES (?, ?)
        ON CONFLICT(time) DO UPDATE SET peak = excluded.peak WHERE excluded.peak > peak
      `, floorTime(now, bucket), online);
    }
  }

  async #schedule(now) {
    const { oldest } = this.sql.exec("SELECT min(seen) AS oldest FROM active_sessions").one();
    const { hasHistory } = this.sql.exec("SELECT exists(SELECT 1 FROM samples) AS hasHistory").one();
    const next = oldest === null ? (hasHistory ? floorTime(now, day) + day : null)
      : Math.min(oldest + bucket, floorTime(now, bucket) + bucket);

    const scheduled = await this.storage.getAlarm();
    if (next !== null && (scheduled === null || next < scheduled)) await this.storage.setAlarm(next);
  }

  summary(range) {
    const now = Date.now();
    const [length, interval] = ranges[range];
    const start = floorTime(now, interval) - length + interval;
    const { online } = this.sql.exec("SELECT count(*) AS online FROM active_sessions WHERE seen > ?", now - bucket).one();
    // Historical five-minute buckets are immutable. Reuse them for all
    // ranges until the next bucket, reading only the live peak on refresh.
    const current=floorTime(now,bucket);
    if(this.history?.current!==current){
      const rows=this.sql.exec("SELECT time,peak FROM samples WHERE time >= ? AND time < ? ORDER BY time",
        current-retention,current).toArray();
      this.history={current,rows};
    }
    const live=this.sql.exec("SELECT peak FROM samples WHERE time=?",current).toArray()[0];
    const points = projectPeaks(this.history.rows, live, current, start, interval, length / interval);
    return { online, asOf: now, start, interval, points };
  }
}
