import { workerMetrics } from "./core.js";

export function createQuotaMath(module) {
  const native = workerMetrics(module);
  if (typeof native?.project_quota_v1 !== "function" || typeof native?.calibrate_quota_v1 !== "function")
    return null;
  return {
    project(keys, estimated, settled, high, factor, background, overhead, includeEstimate) {
      if (keys.length !== 4) return null;
      try {
        const buffer = new Float64Array(native.memory.buffer, native.quota_input_v1(), 24);
        for (let i = 0; i < keys.length; i++) {
          const k = keys[i];
          const values = [estimated[k], settled[k], high[k], factor[k], background[k], overhead[k]];
          if (values.some(value => typeof value !== "number" || !Number.isFinite(value))) return null;
          buffer.set(values, i * 6);
        }
        if (native.project_quota_v1(Number(includeEstimate)) !== 0) return null;
        const result = new Float64Array(native.memory.buffer, native.quota_output_v1(), 16);
        const pending = {}, effective = {}, remaining = {}, limits = {};
        for (let i = 0; i < keys.length; i++) {
          const k = keys[i];
          pending[k] = result[i * 4];
          effective[k] = result[i * 4 + 1];
          remaining[k] = result[i * 4 + 2];
          limits[k] = result[i * 4 + 3];
        }
        return { pending, effective, remaining, limits };
      } catch {
        return null;
      }
    },
    calibrate(high, previousHigh, current, previous, overhead) {
      if ([high, previousHigh, current, previous, overhead].some(value => typeof value !== "number"))
        return null;
      try {
        const factor = native.calibrate_quota_v1(high, previousHigh, current, previous, overhead);
        return Number.isFinite(factor) ? factor : null;
      } catch {
        return null;
      }
    },
  };
}
