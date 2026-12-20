import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { createPeakProjection, projectPeaksManaged } from "./peaks.js";

const compiled = new WebAssembly.Module(readFileSync(new URL("./peaks.wasm", import.meta.url)));
const projectPeaks = createPeakProjection(compiled);

test("Wasm preserves empty buckets, zero, history overlap and the live peak", () => {
  const { exports } = new WebAssembly.Instance(compiled);
  const input = new Float64Array(exports.memory.buffer, exports.peak_rows(), 6);
  input.set([15, 4, 19, 2, 25, 7]);
  assert.equal(exports.project_peaks(3, 0, 10, 4), 0);
  assert.deepEqual([...new Float64Array(exports.memory.buffer, exports.peak_points(), 4)], [-1, 4, 7, 0]);
  const rows = [{ time: 15, peak: 4 }, { time: 19, peak: 2 }, { time: 25, peak: 7 }];
  assert.deepEqual(projectPeaks(rows, { peak: 9 }, 29, 0, 10, 4), [null, 4, 9, 0]);
  assert.deepEqual(projectPeaks([], null, 20, 0, 10, 3), [null, null, null]);
  assert.deepEqual(projectPeaks([], { peak: 0 }, 20, 0, 10, 3), [null, null, 0]);
});

test("Wasm and JavaScript agree across all three dashboard ranges", () => {
  const day = 86400000, bucket = 300000, base = 1797686400000;
  let comparisons = 0;
  for (const [length, interval] of [[day, bucket], [7 * day, 3600000], [30 * day, 10800000]]) {
    for (let sample = 0; sample < 12; sample++) {
      const current = Math.floor((base + sample * 3 * bucket) / bucket) * bucket;
      const start = Math.floor(current / interval) * interval - length + interval;
      const rows = Array.from({ length: sample === 11 ? 8640 : sample * 600 }, (_, i) => ({
        time: current - (i + 1) * bucket,
        peak: i * (sample + 1) % 370,
      })).reverse().filter((_, i) => sample === 11 || i % 5 !== 0);
      const live = sample % 2 ? { peak: 400 } : null;
      const args = [rows, live, current, start, interval, length / interval];
      assert.deepEqual(projectPeaks(...args), projectPeaksManaged(...args));
      comparisons += length / interval;
    }
  }
  assert.equal(comparisons, 8352);
});

test("Incompatible data and module retain the JavaScript result", () => {
  const args = [[{ time: 12, peak: 4.5 }], { peak: 2 }, 25, 0, 10, 3];
  assert.deepEqual(projectPeaks(...args), projectPeaksManaged(...args));
  assert.deepEqual(createPeakProjection(null)(...args), projectPeaksManaged(...args));
});
