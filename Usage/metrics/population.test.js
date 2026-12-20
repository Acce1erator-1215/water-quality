import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { createPopulationMath } from "./population.js";
import { workerMetrics } from "./core.js";
import { candidates } from "../recent/candidates.js";
import { collect } from "../recent/collect.js";
import { background, free } from "../recent/quota.js";

const binary = readFileSync(new URL("./peaks.wasm", import.meta.url));
const module = new WebAssembly.Module(binary);
const wasm = createPopulationMath(module);
const javascript = createPopulationMath(null);
const native = workerMetrics(module);
const data = new Float64Array(native.memory.buffer,native.population_data_v1(),4096);
const day = 86400, now=500*day;

test("Roster eligibility, stable ties and large daily counts match the JavaScript fallback", () => {
  const base = {is_hidden_statistics:false,battles_count:1,last_battle_time:now};
  const roster = [
    {...base,id:9,last_battle_time:now-30*day},{...base,id:3},{...base,id:1},
    {...base,id:7,last_battle_time:now+1},{...base,id:8,is_press:true},
    {...base,id:5,is_hidden_statistics:true},{...base,id:6,battles_count:0},
    {...base,id:4294967296},{...base,id:10,last_battle_time:now-30*day-1},
    {...base,id:11.5},{...base,id:12,last_battle_time:"0"},null,
  ];
  assert.deepEqual(candidates(roster,now,wasm), [3,1,9]);
  assert.deepEqual(candidates(roster,now,wasm), candidates(roster,now));
  assert.deepEqual([...data.subarray(0,3)], [3,1,9]);

  const stamps = [0,now,now-day,now-day-1,now-2*day,now-3*day-1,now-3*day,now+1];
  const times = new Map(Array.from({length:12500}, (_,i)=>[i+1,stamps]));
  assert.deepEqual(wasm.freshness(times,now,now-day,day), {
    known:87500,done:37500,overdue:[50000,25000,12500],
  });
  assert.deepEqual(wasm.freshness(times,now,now-day,day), javascript.freshness(times,now,now-day,day));
  const old = new Map([[1,[String(now),0,null,now-day-1]]]);
  assert.deepEqual(wasm.freshness(old,now,now-day,day),javascript.freshness(old,now,now-day,day));
});

test("Daily sweep keeps all 12,500 groups in the existing priority order", () => {
  const slots = Array.from({length:12500},(_,i) =>
    [i+1, i%13 === 0 ? 0 : now-(i%13)*day, now-i%3]);
  assert.deepEqual(wasm.orderSweep(slots.slice()),javascript.orderSweep(slots.slice()));
  const legacy = [[1,2**32,0],[2,0,0]];
  assert.deepEqual(wasm.orderSweep(legacy.slice()),javascript.orderSweep(legacy.slice()));
  const [count] = new Uint32Array(native.memory.buffer,native.peak_rows(),1);
  assert.equal(count,slots.findLast(slot=>slot[1]===now-day && slot[2]===now)[0]);
});

test("Snapshot collection rejects a split baseline and keeps the legacy frag exception", async () => {
  const pvp = {battles_count:5,wins:3,damage_dealt:301,frags:-1,original_exp:301,planes_killed:2};
  const snapshot = {pvp,pvp_solo:{},pvp_div2:{},pvp_div3:{}};
  let shipRequests=0;
  const response = statistics => ({status:"ok",data:{123:{statistics}}});
  const get = async url => {
    if (!url.includes("/ships/")) return response(snapshot);
    shipRequests++;
    return response({
      11:{pvp:{battles_count:2,wins:1,damage_dealt:101,frags:0,original_exp:101,planes_killed:1}},
      12:{pvp:{battles_count:3,wins:2,damage_dealt:200,frags:2,original_exp:200,planes_killed:1}},
    });
  };
  const baseline = await collect("asia","123",true,null,get);
  assert.deepEqual(await collect("asia","123",true,null,get,wasm),baseline);
  assert.equal(data[0],1);
  assert.equal(baseline[0][5],-1);
  pvp.damage_dealt++;
  await assert.rejects(collect("asia","123",true,null,get,wasm), /inconsistent pvp/);
  assert.equal(data[0],0);
  await assert.rejects(collect("asia","123",true,null,get), /inconsistent pvp/);
  pvp.damage_dealt--;
  const before=shipRequests;
  assert.equal(await collect("asia","123",true,baseline, get,wasm),baseline);
  assert.equal(shipRequests,before);
});

test("Enrollment admission and daily batch decisions preserve every budget boundary", () => {
  for (const key of Object.keys(free)) assert.equal(background[key],free[key]*0.9);
  const extraCost = {reads:1760,writes:128,requests:50,gbSeconds:20};
  for (const key of Object.keys(background)) {
    for (const amount of [-0.01,0,0.01]) {
      const budget = {reads:0,writes:0,requests:0,gbSeconds:0,
        [key]:background[key]-extraCost[key]+amount};
      const args = [10,5,8,0,0,budget,background];
      assert.equal(wasm.hasImportRoom(...args),javascript.hasImportRoom(...args));
      assert.equal(wasm.hasImportRoom(...args),amount<=0);
    }
  }
  for (const [legacy,fresh,writes,requests] of [[false,false,5,3],[true,false,30,12],[false,true,22,12]]) {
    for (const [key,margin] of [["writes",writes+48],["requests",requests+8],["gbSeconds",12]]) {
      for (const offset of [-0.01,0,0.01]) {
        const budget={writes:0,requests:0,gbSeconds:0,[key]:background[key]-margin+offset};
        const args=[legacy,fresh,5,22,8,budget,background];
        assert.deepEqual(wasm.batchCost(...args),{writes,requests,blocked:offset>0});
        assert.deepEqual(wasm.batchCost(...args),javascript.batchCost(...args));
      }
    }
  }
  assert.equal(wasm.sweepReserve(100000,{reads:4199900,writes:0},background),300100);
  assert.equal(wasm.sweepReserve(100000,{reads:4199901,writes:0},background),null);
  assert.equal(wasm.sweepReserve(100000,{reads:0,writes:89999},background),null);
  assert.equal(wasm.indexRoom({writes:0,requests:0,gbSeconds:0},background,45),false);
  assert.equal(wasm.indexRoom({writes:0,requests:0,gbSeconds:0},background,46),true);
});

test("Cadence, slowdown, statistics and cost rounding match over deterministic samples", () => {
  let seed=0x2b15a, draws=0;
  const draw = () => ((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/2**32);
  for (let i=0;i<1024;i++) {
    const recent=Array.from({length:i%20},(_,j)=>[
      now-300+j*15, j%3?Math.floor(draw()*8):0,
      {requests:Math.floor(draw()*20),failed:j%4,ms:Math.floor(draw()*9000),peak:4},
      Math.floor(draw()*8),j%2?[j,3,0.2+j/100]:null
    ]);
    for (const [name,args] of [
      ["dashboard",[recent,now,now-200,100000]],["telemetry",[recent,now]],
      ["cadence",[i%200,3+draw()*2,3+Math.floor(draw()*5),i*3,i%2?now-60:undefined,now-day,i%2?70:0]],
      ["nextInterval",[3+i%2,i%19===0,6300+i*3,i%3,30+i%20,i%5,3+i%13,i%2]],
      ["refreshSeconds",[3+i%10,draw()*20000,i%2?3+draw():undefined]],
      ["duration",[draw()*10000]],
      ["blend",[3*draw(),3*draw(),i%2?0.1:1]],
      ["backoff",[3600,300,i%5]],
    ]) {
      assert.deepEqual(wasm[name](...args),javascript[name](...args),name);
      draws++;
    }
  }
  assert.equal(draws,8192);
  const old = [[now-200,1,{}],[now-100,2,{peak:4},undefined],[now-10,3,{peak:4},4]];
  assert.deepEqual(wasm.dashboard(old,now,now-day,100000),javascript.dashboard(old,now,now-day,100000));
  assert.deepEqual(wasm.telemetry(old,now),javascript.telemetry(old,now));
});
