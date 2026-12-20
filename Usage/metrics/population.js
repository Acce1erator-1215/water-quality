import { workerMetrics } from "./core.js";

const CAPACITY = 4096;
const telemetryKeys = ["requests","failed","timeouts","limited","ms","peak","retries"];
const nonnegative = value => Number.isFinite(value) && value >= 0;

function freshnessManaged(times, at, cycle, day) {
  let known = 0, done = 0;
  const overdue = [0,0,0];
  for (const group of times.values()) for (const ts of group) {
    if (!ts) continue;
    known++;
    if (ts >= cycle) done++;
    for (let i = 0; i < 3; i++) if (at - ts > (i + 1) * day) overdue[i]++;
  }
  return {known,done,overdue};
}

function dashboardManaged(recent, at, start, target) {
  const elapsed = Math.min(300, at - (recent[0]?.[0] ?? at));
  const added = recent.slice(1).reduce((total,row) => total + row[1], 0);
  const speed = elapsed >= 30 ? Math.round(added * 3600 / elapsed) : null;
  const measured = recent.filter(row => row[0] >= start && row.length >= 4);
  const span = at - (measured[0]?.[0] ?? at);
  const dailySpeed = span >= 30 ? Math.round(measured.slice(1).reduce((n,row) => n + row[3], 0) * 3600 / span) : null;
  const imports = recent.slice(1).filter(row => row[4]);
  const successes = imports.filter(row => row[1] > 0);
  const cost = successes.length >= 2 && elapsed >= 120 && added > 0 ? {
    writes:imports.reduce((n,row) => n + row[4][0], 0) / added,
    requests:imports.reduce((n,row) => n + row[4][1], 0) / added,
    gb:imports.reduce((n,row) => n + row[4][2], 0) / added,
    reads:imports.length * 160 / added
  } : null;
  return {elapsed,speed,dailySpeed,capacity:dailySpeed == null ? null : Math.min(target,dailySpeed * 18),cost};
}

function telemetryManaged(samples, at) {
  const total = {requests:0,failed:0,timeouts:0,limited:0,ms:0,peak:0,retries:0};
  for (const [ts,,m] of samples) {
    if (!m || ts < at - 300) continue;
    for (const k of telemetryKeys) total[k] = k === "peak" ? Math.max(total[k],m[k]) : total[k] + (m[k] || 0);
  }
  return {...total,avgMs:total.requests ? Math.round(total.ms / total.requests) : null};
}

export function createPopulationMath(module) {
  const native = workerMetrics(module);
  function buffer() {
    return new Float64Array(native.memory.buffer,native.population_data_v1(),CAPACITY);
  }

  function call(name, args, values, output) {
    if (!native || typeof native[name] !== "function" || !args.every(Number.isFinite) ||
        !values.every(Number.isFinite) || values.length > CAPACITY) return null;
    try {
      if (!output) {
        const value = native[name](...args);
        return Number.isFinite(value) ? value : null;
      }
      const data = buffer();
      data.set(values);
      return native[name](...args) === output ? Array.from(data.subarray(0,output)) : null;
    } catch {
      return null;
    }
  }

  function countFreshness(times, at, cycle, day) {
    if (!native?.freshness_v1 || ![at,cycle,day].every(Number.isFinite)) return null;
    try {
      const data = buffer();
      const total = [0,0,0,0,0];
      let count = 0;
      function flush() {
        if (native.freshness_v1(count,at,cycle,day) !== 5) return false;
        for (let i = 0; i < total.length; i++) total[i] += data[i];
        count = 0;
        return true;
      }
      for (const group of times.values()) for (const ts of group) {
        if (!ts) continue;
        if (!Number.isSafeInteger(ts) || ts < 0) return null;
        data[count++] = ts;
        if (count === data.length && !flush()) return null;
      }
      if (count && !flush()) return null;
      return {known:total[0],done:total[1],overdue:total.slice(2)};
    } catch {
      return null;
    }
  }

  return {
    freshness(times, at, cycle, day) {
      return countFreshness(times,at,cycle,day) ?? freshnessManaged(times,at,cycle,day);
    },
    dashboard(recent, at, start, target) {
      const fallback = () => dashboardManaged(recent,at,start,target);
      if (!native?.dashboard_v1 || recent.length > Math.floor(CAPACITY / 6)) return fallback();
      const values = [];
      for (const row of recent) {
        const [ts,added,,updated,cost] = row;
        if (![ts,added].every(nonnegative) || (row.length >= 4 && !nonnegative(updated)) ||
            (cost && (!Array.isArray(cost) || ![cost[0],cost[1],cost[2]].every(nonnegative)))) return fallback();
        values.push(ts,added,updated ?? -1,cost ? cost[0] : -1,cost ? cost[1] : 0,cost ? cost[2] : 0);
      }
      const out = call("dashboard_v1",[recent.length,at,start,target],values,8);
      if (!out) return fallback();
      const [elapsed,speed,dailySpeed,capacity,writes,requests,gb,reads] = out;
      const optional = value => value < 0 ? null : value;
      return {elapsed,speed:optional(speed),dailySpeed:optional(dailySpeed),capacity:optional(capacity),
        cost:writes < 0 ? null : {writes,requests,gb,reads}};
    },
    telemetry(samples, at) {
      const fallback = () => telemetryManaged(samples,at);
      if (!native?.telemetry_v1 || !Number.isFinite(at) || samples.length > Math.floor(CAPACITY / 7)) return fallback();
      const values = [];
      for (const [ts,,m] of samples) {
        if (!m || ts < at - 300) continue;
        if (!Number.isFinite(ts) || !nonnegative(m.peak)) return fallback();
        for (const key of telemetryKeys) {
          const value = m[key] || 0;
          if (!nonnegative(value)) return fallback();
          values.push(value);
        }
      }
      const out = call("telemetry_v1",[values.length/7],values,8);
      if (!out) return fallback();
      const [requests,failed,timeouts,limited,ms,peak,retries,avgMs] = out;
      return {requests,failed,timeouts,limited,ms,peak,retries,avgMs:avgMs < 0 ? null : avgMs};
    },
    candidates(items, now, day) {
      if (!native?.candidates_v1 || items.length > CAPACITY / 2 || ![now,day].every(Number.isFinite)) return null;
      try {
        const data = buffer();
        let count = 0;
        for (const p of items) {
          if (p?.is_hidden_statistics !== false || p.is_banned || p.is_press ||
              !Number.isFinite(p.id) || !Number.isFinite(p.last_battle_time) || !(p.battles_count > 0)) continue;
          data[count++] = p.id;
          data[count++] = p.last_battle_time;
        }
        const matched = native.candidates_v1(count / 2,now,day);
        return matched >= 0 && matched <= count / 2 ? Array.from(data.subarray(0,matched)) : null;
      } catch {
        return null;
      }
    },
    orderSweep(slots) {
      if (native?.sweep_order_v1 && slots.length <= 12500 && slots.every(row =>
          row.length === 3 && row.every(value => Number.isInteger(value) && value >= 0 && value <= 4294967295))) {
        try {
          const data = new Uint32Array(native.memory.buffer,native.peak_rows(),slots.length * 3);
          for (let i = 0; i < slots.length; i++) data.set(slots[i],i * 3);
          if (native.sweep_order_v1(slots.length) === 0)
            return slots.map((_,i) => [data[i*3],data[i*3+1],data[i*3+2]]);
        } catch {
          // Keep the original priority ordering if the module is unavailable.
        }
      }
      return slots.sort((a,b)=>b[1]-a[1]||b[2]-a[2]||b[0]-a[0]);
    },
    matchesShipCounters(ships, expected) {
      if (!native?.ship_totals_v1 || expected.length !== 6 || ships.length > Math.floor(CAPACITY / 6) - 1 ||
          !expected.every(Number.isFinite)) return null;
      try {
        const data = buffer();
        data.set(expected);
        for (let i = 0; i < ships.length; i++) {
          const row = ships[i];
          for (let k = 0; k < 6; k++) data[(i+1)*6+k] = row[k+2];
        }
        return native.ship_totals_v1(ships.length) === 1 ? data[0] === 1 : null;
      } catch {
        return null;
      }
    },
    sweepReserve(size, budget, limits) {
      const nativeResult = nonnegative(size) ?
        call("sweep_reserve_v1",[size,budget.reads,budget.writes,limits.reads,limits.writes],[],0) : null;
      if (nativeResult != null) return nativeResult < 0 ? null : nativeResult;
      const reserve = 3*size+100;
      return budget.reads+reserve>limits.reads || budget.writes+1>=limits.writes ? null : reserve;
    },
    indexRoom(budget, limits, remaining) {
      const out = call("index_room_v1",[],[budget.writes,budget.requests,budget.gbSeconds,
        limits.writes,limits.requests,limits.gbSeconds,remaining],1);
      return out ? out[0] === 1 : budget.writes+24<limits.writes &&
        budget.requests+20<limits.requests && budget.gbSeconds+12<limits.gbSeconds && remaining>45;
    },
    backoff(limit, base, exponent) {
      return call("backoff_v1",[limit,base,exponent],[],0) ?? Math.min(limit,base*2**exponent);
    },
    cadence(pending, refreshSeconds, refreshInterval, remaining, oldest, cutoff, tier) {
      const elapsed = Math.max(3,refreshSeconds,refreshInterval);
      const nativeResult = oldest === null ? null : call("cadence_v1",[],[
        pending,refreshSeconds,refreshInterval,remaining,oldest ?? -Number.MAX_VALUE,cutoff,tier],1);
      if (nativeResult) return nativeResult[0];
      const pressure = pending * elapsed / Math.max(1,remaining);
      const value = pending < 100 && pressure < 0.35 && oldest >= cutoff ? 1 :
        pressure >= 0.95 || elapsed >= 4.8 ? 12 : pressure >= 0.8 || elapsed >= 4.2 ? 8 : 5;
      return tier === 70 ? Math.max(12,2 * value) : value;
    },
    hasImportRoom(pending, dailyWrites, batch, roundGb, roundBatches, budget, limits) {
      const out = call("import_room_v1",[],[pending,dailyWrites,batch,roundGb,roundBatches,
        budget.reads,budget.writes,budget.requests,budget.gbSeconds,
        limits.reads,limits.writes,limits.requests,limits.gbSeconds],1);
      if (out) return out[0] === 1;
      return budget.reads+(pending+1)*160<=limits.reads &&
        budget.writes+pending*dailyWrites+3*batch+6+batch*6<=limits.writes &&
        budget.requests+pending*3+2*batch+4<=limits.requests &&
        budget.gbSeconds+pending*Math.max(0.8,roundGb/Math.max(1,roundBatches))+12<=limits.gbSeconds;
    },
    batchCost(legacy, fresh, dailyWrites, enrollmentWrites, batch, budget, limits) {
      const out = call("batch_cost_v1",[],[Number(legacy),Number(fresh),dailyWrites,enrollmentWrites,batch,
        budget.writes,budget.requests,budget.gbSeconds,limits.writes,limits.requests,limits.gbSeconds],3);
      if (out) return {writes:out[0],requests:out[1],blocked:out[2] === 1};
      const writes = legacy ? 3*batch+6 : fresh ? enrollmentWrites : dailyWrites;
      const requests = legacy || fresh ? batch+4 : 3;
      const blocked = budget.writes+writes+batch*6>limits.writes ||
        budget.requests+requests+batch>limits.requests || budget.gbSeconds+12>limits.gbSeconds;
      return {writes,requests,blocked};
    },
    nextInterval(floor, busy, ms, failed, requests, errors, interval, good) {
      const out = call("next_interval_v1",[],[floor,Number(busy),ms,failed,requests,errors,interval,good],2);
      if (out) return {interval:out[0],good:out[1]};
      if (busy || ms > 9000 || failed >= 2 || requests >= 30 && errors/requests >= 0.08) {
        good=0; interval=Math.min(15,Math.max(8,interval+2));
      } else if (ms > 6500) {
        good=0; interval=Math.max(floor,Math.min(8,Math.ceil(ms/1000)));
      } else {
        good += 1;
        if (good >= 2) { good=0; interval=Math.max(floor,Math.min(8,interval)-1); }
      }
      return {interval:Math.max(floor,interval),good};
    },
    refreshSeconds(interval, ms, previous) {
      const nativeResult = previous != null && (!nonnegative(previous)) ? null :
        call("smooth_refresh_v1",[interval,ms,previous ?? -1],[],0);
      if (nativeResult != null) return nativeResult;
      const elapsed = Math.max(interval,ms/1000+0.25);
      return Math.round(((previous ?? elapsed)*0.9+elapsed*0.1)*100)/100;
    },
    duration(ms) {
      return call("batch_duration_v1",[ms],[],0) ?? Math.ceil(ms*0.015)/100+0.2;
    },
    blend(previous, value, weight) {
      return call("enrollment_blend_v1",[previous,value,weight],[],0) ??
        Math.round((previous*(1-weight)+value*weight)*100)/100;
    }
  };
}
