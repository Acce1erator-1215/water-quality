import { workerMetrics } from "./core.js";

export function projectPeaksManaged(rows, live, current, start, interval, count) {
  const first = rows[0]?.time ?? (live ? current : null);
  const peaks = new Map();
  for (const { time, peak } of rows) {
    if (time < start) continue;
    const tick = Math.floor(time / interval) * interval;
    peaks.set(tick, Math.max(peak, peaks.get(tick) ?? 0));
  }
  if (live) {
    const tick = Math.floor(current / interval) * interval;
    peaks.set(tick, Math.max(live.peak, peaks.get(tick) ?? 0));
  }
  return Array.from({ length: count }, (_, i) => {
    const tick = start + i * interval;
    return peaks.get(tick) ?? (first !== null && first < tick + interval ? 0 : null);
  });
}

export function createPeakProjection(module) {
  const native = workerMetrics(module);
  if (!native) return projectPeaksManaged;
  return (rows, live, current, start, interval, count) => {
    const fallback = () => projectPeaksManaged(rows, live, current, start, interval, count);
    const inputCount = rows.length + Number(!!live);
    if (!Number.isSafeInteger(start) || !Number.isSafeInteger(interval) || interval <= 0 ||
        !Number.isSafeInteger(count) || start < 0 || start % interval !== 0 ||
        inputCount > 8641 || count < 1 || count > 288)
      return fallback();
    try {
      const buffer = new Float64Array(native.memory.buffer, native.peak_rows(), inputCount * 2);
      let i = 0;
      for (const { time, peak } of rows) {
        if (!Number.isSafeInteger(time) || time < 0 || !Number.isSafeInteger(peak) || peak < 0)
          return fallback();
        buffer[i++] = time;
        buffer[i++] = peak;
      }
      if (live) {
        if (!Number.isSafeInteger(current) || current < start || !Number.isSafeInteger(live.peak) || live.peak < 0)
          return fallback();
        buffer[i++] = current;
        buffer[i] = live.peak;
      }
      if (native.project_peaks(inputCount, start, interval, count) !== 0) return fallback();
      return Array.from(new Float64Array(native.memory.buffer, native.peak_points(), count),
        value => value < 0 ? null : value);
    } catch {
      return fallback();
    }
  };
}
