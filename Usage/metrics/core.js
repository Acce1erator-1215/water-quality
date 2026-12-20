const instances = new WeakMap();

export function workerMetrics(module) {
  if (!(module instanceof WebAssembly.Module)) return null;
  if (!instances.has(module)) {
    let native = null;
    try { native = new WebAssembly.Instance(module).exports; }
    catch { /* JavaScript remains available when Wasm cannot instantiate. */ }
    instances.set(module, native);
  }
  return instances.get(module);
}
