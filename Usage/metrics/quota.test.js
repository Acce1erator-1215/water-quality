import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { createQuotaMath } from "./quota.js";
import { free, protection, recordReport } from "../recent/quota.js";

const compiled = new WebAssembly.Module(readFileSync(new URL("./peaks.wasm", import.meta.url)));
const math = createQuotaMath(compiled);
const keys = Object.keys(free);
const overhead = { reads: 4000, writes: 650, requests: 650, gbSeconds: 100 };
const usage = fn => Object.fromEntries(keys.map(k => [k, fn(k)]));
const zero = usage(() => 0);
const at = 500 * 86400 + 4000;

test("Wasm matches the existing protection across four resources and each tier", () => {
  for (const key of keys) {
    for (const tier of [0.7, 0.8, 0.85, 0.9]) {
      for (const offset of [-0.01, 0, 0.01]) {
        const high = { ...zero, [key]: tier * free[key] - overhead[key] + offset };
        const report = { at, through: at, high, usage: high, settled: zero };
        const expected = protection({}, report, at);
        assert.deepEqual(protection({}, report, at, math), expected);
        if (offset === 0) assert.equal(expected.tier, tier * 100);
        if (tier === 0.9) assert.equal(expected.stopped, offset >= 0);
      }
    }
  }
  assert.equal(protection({}, null, at, math).stopped, true);
  assert.equal(protection({}, { at, through: at - 601, high: zero }, at, math).allowNew, false);
});

test("Calibration and pending units match on legacy, stale and rolled-over reports", () => {
  let seed = 20261220;
  const draw = () => ((seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0) / 2 ** 32);
  let projected = 0, calibrated = 0;
  const verifiedMath = {
    project(...args) {
      const result = math.project(...args);
      assert.ok(result, "expected a native quota projection");
      projected++;
      return result;
    },
    calibrate(...args) {
      const result = math.calibrate(...args);
      assert.notEqual(result, null, "expected a native calibration");
      calibrated++;
      return result;
    },
  };
  for (let i = 0; i < 2048; i++) {
    const oldEstimate = usage(k => Math.floor(draw() * free[k] * 80) / 100);
    const work = usage(k => Math.floor(draw() * free[k] * 25) / 100);
    const newEstimate = usage(k => oldEstimate[k] + work[k]);
    const previousHigh = usage(k => Math.floor(draw() * free[k] * 68) / 100);
    const high = usage(k => previousHigh[k] + work[k] * (0.3 + 3 * draw()));
    const previous = {
      at: at - 420, through: at - 450, high: previousHigh, settled: oldEstimate,
      history: [[at - 480, previousHigh, oldEstimate]],
    };
    const report = { at, through: at - 10, usage: high, source: "cloud" };
    const state = {
      budget: { date: 500, ...newEstimate },
      quotaTrail: [[at - 450, oldEstimate], [at - 45, newEstimate]],
    };
    const actual = recordReport(previous, report, at, state);
    assert.deepEqual(recordReport(previous, report, at, state, verifiedMath), actual);
    for (const age of [0, 601, 1801, 86400]) {
      const candidate = i % 2 ? actual : { ...actual, settled: undefined };
      assert.deepEqual(protection(state, candidate, at + age, verifiedMath),
        protection(state, candidate, at + age));
    }
  }
  assert.equal(projected, 8192);
  assert.equal(calibrated, 8192);
});

test("Older or invalid inputs stay on the JavaScript path", () => {
  assert.equal(createQuotaMath(null), null);
  const previousModule = new WebAssembly.Module(Uint8Array.from([0,97,115,109,1,0,0,0]));
  assert.equal(createQuotaMath(previousModule), null);
  const report = { at, through: at, high: zero, usage: zero, factor: { reads: "1.25" } };
  const state = { budget: { date: 500, reads: 42 } };
  assert.deepEqual(protection(state, report, at, math), protection(state, report, at));
  assert.equal(math.calibrate(1, 0, undefined, 0, 100), null);
});
