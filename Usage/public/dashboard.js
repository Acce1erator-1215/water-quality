const canvas = document.querySelector("#chart");
const ctx = canvas.getContext("2d");
const cursor = document.querySelector("#cursor");
const updated = document.querySelector("#updated");
const empty = document.querySelector("#empty");
const point = document.querySelector("#point");
const rangeSelected = () => document.querySelector("[name=range]:checked").value;
const compactTime = new Intl.DateTimeFormat("zh-TW", { hour: "2-digit", minute: "2-digit", hour12: false });
const fullTime = new Intl.DateTimeFormat("zh-TW", {
  month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false
});
const compactDate = new Intl.DateTimeFormat("zh-TW", { month: "numeric", day: "numeric" });
const countFormat = new Intl.NumberFormat("zh-TW");
const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
const plot = { left: 40, right: 14, top: 14, bottom: 29 };
let report = null;
let request = null;

function periodLabel(start, end) {
  const first = fullTime.format(start);
  if (first === fullTime.format(end)) return first;
  return `${first}–${(compactDate.format(start) === compactDate.format(end) ? compactTime : fullTime).format(end)}`;
}

function render() {
  const width = canvas.clientWidth;
  const height = canvas.clientHeight;
  const ratio = window.devicePixelRatio || 1;
  const pixelWidth = Math.round(width * ratio);
  const pixelHeight = Math.round(height * ratio);
  if (canvas.width !== pixelWidth || canvas.height !== pixelHeight) {
    canvas.width = pixelWidth;
    canvas.height = pixelHeight;
  }
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  ctx.clearRect(0, 0, width, height);
  if (!report) return;

  const { points, start, interval } = report;
  const right = width - plot.right;
  const bottom = height - plot.bottom;
  const x = i => plot.left + i * (right - plot.left) / (points.length - 1);
  const peak = Math.max(...points);
  const step = Math.max(1, Math.ceil(peak / 4));
  const max = Math.max(step, Math.ceil(peak / step) * step);
  const y = value => bottom - (bottom - plot.top) * value / max;

  ctx.font = '12px "Segoe UI", sans-serif';
  ctx.textBaseline = "middle";
  for (let value = 0; value <= max; value += step) {
    const lineY = y(value);
    ctx.strokeStyle = "#34434d";
    ctx.beginPath();
    ctx.moveTo(plot.left, lineY);
    ctx.lineTo(right, lineY);
    ctx.stroke();
    ctx.textAlign = "right";
    ctx.fillStyle = "#a6b3ba";
    ctx.fillText(countFormat.format(value), plot.left - 7, lineY);
  }
  const splits = width < 500 ? 3 : 6;
  const xTime = interval <= 5 * 60_000 ? compactTime : compactDate;
  for (let mark = 0; mark <= splits; mark++) {
    const index = Math.round(mark * (points.length - 1) / splits);
    ctx.textAlign = mark === 0 ? "left" : mark === splits ? "right" : "center";
    ctx.fillText(xTime.format(start + index * interval), x(index), bottom + 16);
  }

  ctx.lineWidth = 2;
  ctx.strokeStyle = "#70e3d3";
  ctx.beginPath();
  let continues = false;
  points.forEach((value, index) => {
    if (value === null) {
      continues = false;
      return;
    }
    if (continues) ctx.lineTo(x(index), y(value));
    else ctx.moveTo(x(index), y(value));
    continues = true;
  });
  ctx.stroke();

  const selected = Number(cursor.value);
  const value = points[selected];
  if (value === null) return;
  ctx.lineWidth = 1;
  ctx.strokeStyle = "#527176";
  ctx.beginPath();
  ctx.moveTo(x(selected), plot.top);
  ctx.lineTo(x(selected), bottom);
  ctx.stroke();
  ctx.fillStyle = "#70e3d3";
  ctx.beginPath();
  ctx.arc(x(selected), y(value), 4, 0, 2 * Math.PI);
  ctx.fill();
}

function showPoint() {
  if (!report) return;
  const i = Number(cursor.value);
  const { points, start, interval, asOf } = report;
  const tick = start + interval * i;
  const time = periodLabel(tick, Math.min(tick + interval, asOf));
  const text = points[i] === null ? `${time} · 尚無紀錄` : `${time} · ${countFormat.format(points[i])} 個在線`;
  point.textContent = text;
  cursor.setAttribute("aria-valuetext", text);
  render();
}

async function refresh() {
  request?.abort();
  const pending = new AbortController();
  request = pending;
  const range = rangeSelected();
  try {
    const response = await fetch(`/api/stats?range=${range}`, {
      signal: AbortSignal.any([pending.signal, AbortSignal.timeout(8000)])
    });
    if (!response.ok) throw new Error("Statistics unavailable");
    const fresh = await response.json();
    if (pending.signal.aborted) return;

    const oldIndex = Number(cursor.value);
    const keepSelection = report?.range === range && oldIndex < report.points.length - 1;
    const selectedTime = keepSelection ? report.start + oldIndex * report.interval : fresh.asOf;
    report = { ...fresh, range };
    const { points, start, interval, online, asOf } = report;
    const peak = points.reduce((highest, value) => Math.max(highest, value ?? -1), -1);
    document.querySelector("#online").textContent = countFormat.format(online);
    document.querySelector("#peak").textContent = peak >= 0 ? countFormat.format(peak) : "—";
    const peakAt = points.lastIndexOf(peak);
    const peakTick = start + peakAt * interval;
    document.querySelector("#peak-time").textContent = peakAt >= 0
      ? periodLabel(peakTick, Math.min(peakTick + interval, asOf)) : "所選區間的最高在線數";
    const minutes = interval / 60_000;
    document.querySelector("#interval").textContent = `每 ${minutes < 60 ? minutes + " 分鐘" : minutes / 60 + " 小時"}的在線峰值 · ${zone}`;
    cursor.max = points.length - 1;
    cursor.value = Math.max(0, Math.min(points.length - 1, Math.floor((selectedTime - start) / interval)));
    cursor.disabled = peak < 0;
    empty.hidden = peak >= 0;
    empty.textContent = "此區間還沒有統計紀錄";
    updated.textContent = `資料時間 ${fullTime.format(asOf)}`;
    showPoint();
  } catch {
    if (pending.signal.aborted) return;
    updated.textContent = report ? "目前無法更新 · 顯示上次資料" : "目前無法取得在線統計";
    if (!report) {
      document.querySelector("#interval").textContent = "等待服務回應";
      empty.hidden = false;
      empty.textContent = updated.textContent;
    }
  }
}

canvas.addEventListener("pointermove", event => {
  if (!report || cursor.disabled) return;
  const span = canvas.clientWidth - plot.left - plot.right;
  const fraction = Math.max(0, Math.min(1, (event.offsetX - plot.left) / span));
  const selected = Math.round(fraction * (report.points.length - 1));
  if (Number(cursor.value) !== selected) {
    cursor.value = selected;
    showPoint();
  }
});
cursor.addEventListener("input", showPoint);
document.querySelector("fieldset").addEventListener("change", refresh);
new ResizeObserver(render).observe(canvas);
document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
setInterval(() => { if (!document.hidden) refresh(); }, 30_000);
refresh();
