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
const labels = { "24h": "近 24 小時", "7d": "近 7 天", "30d": "近 30 天" };
const initialRange = new URL(location.href).searchParams.get("range");
if (Object.hasOwn(labels, initialRange)) {
  document.querySelector(`input[value="${initialRange}"]`).checked = true;
}
function renderRanks() {
  const { points, start, interval, asOf } = report;
  const list = document.querySelector("#ranks");
  list.replaceChildren();
  const sorted = points.map((value, i) => ({ value, i }))
    .filter(item => item.value !== null)
    .sort((a, b) => b.value - a.value || b.i - a.i).slice(0, 5);
  for (const { value, i } of sorted) {
    const tick = start + i * interval;
    const row = document.createElement("li");
    const button = document.createElement("button");
    const count = document.createElement("strong");
    count.textContent = countFormat.format(value) + " 個";
    button.append(periodLabel(tick, Math.min(tick + interval, asOf)), count);
    button.onclick = () => {
      cursor.value = i;
      showPoint();
      cursor.focus();
    };
    row.append(button);
    list.append(row);
  }
  if (!sorted.length) list.textContent = "此區間尚無紀錄";
}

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

function storageNotice(fallback) {
  const now=Date.now();
  return now>=Date.parse("2026-12-15T05:35:00Z") && now<Date.parse("2026-12-16T00:00:00Z")
    ? "Cloudflare 讀取額度已用完 · 12/16 08:00（台灣時間）重置" : fallback;
}

async function refresh() {
  request?.abort();
  document.querySelector("#refresh").disabled = true;
  const pending = new AbortController();
  request = pending;
  refreshCloud(pending.signal);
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
    document.querySelector("#peak-label").textContent = labels[range] + "最高在線";
    renderRanks();
    cursor.disabled = peak < 0;
    empty.hidden = peak >= 0;
    empty.textContent = "此區間還沒有統計紀錄";
    updated.textContent = `資料時間 ${fullTime.format(asOf)}`;
    showPoint();
  } catch {
    if (pending.signal.aborted) return;
    updated.textContent = report ? "目前無法更新 · 顯示上次資料" : storageNotice("目前無法取得在線統計");
    if (report && report.range !== range) {
      document.querySelector(`input[value="${report.range}"]`).checked = true;
      saveRange();
    }
    if (!report) {
      document.querySelector("#interval").textContent = "等待服務回應";
      empty.hidden = false;
      empty.textContent = updated.textContent;
    }
  } finally {
    if (request === pending) document.querySelector("#refresh").disabled = false;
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
function saveRange() {
  const url = new URL(location.href);
  url.searchParams.set("range", rangeSelected());
  history.replaceState(null, "", url);
}
document.querySelector("fieldset").addEventListener("change", () => {
  saveRange();
  refresh();
});
document.querySelector("#refresh").addEventListener("click", refresh);
new ResizeObserver(render).observe(canvas);
document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
setInterval(() => { if (!document.hidden) refresh(); }, 30_000);
refresh();

// Refresh and budget reset share UTC midnight. Game snapshots still roll at 21 UTC.
function completion(d) {
  // Count empty attempts in the observed cost. Never extrapolate through a stalled feed.
  if (d.quota?.allowNew===false || !d.cost || !(d.speed>0) || !d.budget || d.daily?.indexing || d.enrolled>=d.target ||
      d.pausedUntil>d.at || d.rosterRetry>d.at || d.importRetry>d.at ||
      d.at-d.lastAdded>180 || d.reason==="storage" || !d.batch) return null;
  const day=86400;
  let time=d.at, n=d.enrolled, due=d.scanning?d.daily.remaining:0;
  for(let i=0;i<45;i++){
    const start=Math.floor(time/day)*day, end=start+day;
    const slots=Math.max(Math.ceil(due/d.batch),i ? 0 : d.daily?.pendingSlots||0);
    const used=i ? {reads:3*n+100,writes:1,requests:0,gbSeconds:0} : d.budget;
    const reserved={reads:160*slots,writes:d.dailyWrites*slots,requests:3*slots,gbSeconds:0.8*slots};
    if(i && slots*(d.refreshSeconds||4)>64800)return null;
    const room=Math.min(...Object.keys(reserved).map(k=>{
      const quota=i?null:d.quota;
      const available=quota?.remaining?.[k]??((quota?.limits??d.limits)[k]-used[k]);
      // New enrollment stops at 80%. Leave the rest for the daily sweep.
      const untilHold=quota ? (quota.free[k]*0.8-quota.effective[k])/(quota.factor?.[k]??1)
        :d.limits[k]*8/9-used[k];
      return Math.max(0,Math.floor(Math.min(available-reserved[k],untilHold)/(k==="gbSeconds"?d.cost.gb:d.cost[k])));
    }));
    const count=Math.min(room,Math.floor(d.speed*(end-time)/3600));
    if(!Number.isFinite(count) || (i>0 && !count))return null;
    if(n+count>=d.target)return time+Math.ceil((d.target-n)*3600/d.speed);
    n+=count;due=n;time=end;
  }
  return null;
}

async function refreshCloud(signal) {
  const el=id=>document.getElementById(id);
  const state=el("cloud-state");
  const fmt=v=>countFormat.format(v);
  const when=t=>new Date(t*1000).toLocaleString("zh-TW",{timeZone:"Asia/Taipei",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hour12:false});
  try {
    const res=await fetch("/api/coverage",{cache:"no-store",signal:AbortSignal.any([signal,AbortSignal.timeout(9000)])});
    if (!res.ok) throw Error();
    const d=await res.json();
    if (!d.target || signal.aborted) throw Error();
    d.at ??= Math.floor(Date.now()/1000);
    const done=d.enrolled>=d.target, paused=d.pausedUntil>d.at, stale=!paused && d.at-d.updated>180;
    const blocked=paused && (!done || d.reason);
    const rosterWait=d.rosterRetry>d.at || d.importRetry>d.at;
    const retryAt=Math.max(d.rosterRetry||0,d.importRetry||0);
    const feed=d.rosterReason==="roster HTTP 429" ? "公會名單限流" :
      d.rosterReason==="roster timeout" ? "公會名單逾時" : "建檔重試";
    state.dataset.mode=stale || blocked || rosterWait ? "paused":"active";
    state.textContent=stale ? "排程延遲" : rosterWait && (!blocked || d.reason==="enrollment retry") ?
      (d.scanning ? "更新中 · " : "")+feed+" · "+when(retryAt)+" 再試" : blocked ?
      (d.reason==="read budget" ? "讀取額度保護" : d.reason==="daily reserve" ? "保留每日更新額度" : d.reason==="storage" ? "儲存空間保護" : d.reason==="roster timeout" ? "公會名單逾時，輪替重試" : d.failures ? "排程重試中" : "等待額度或換日")+" · "+when(d.pausedUntil)+" 再檢查" :
      d.daily?.indexing ? "核對快照時間" : d.scanning ? (d.speed>0 && d.daily?.speed>0 ? "每日更新與建檔中" : "更新既有玩家") : d.migrating ? "移轉既有戰績中" : done ? "已達目標" : "建檔中";
    const quota=d.quota;
    const mode=quota?.tier===90 ? "保留查詢額度，背景暫停" :
      quota?.stopped ? "等待當日用量，背景暫停" :
      quota?.tier===85 ? "只更新逾期玩家" :
      quota?.stale ? "報表延遲，暫停建檔" :
      quota?.tier===80 ? "暫停建檔，優先每日更新" :
      quota?.tier===70 ? "降低建檔速度" : "正常排程";
    if(quota && (quota.stopped || !quota.allowNew || paused && d.reason==="account quota")){
      state.dataset.mode="paused";
      state.textContent=paused && d.reason==="account quota" ? "已預留查詢額度，等待下一份報表或重置" :
        paused && d.reason==="overdue only" ? "等待下一批逾期玩家" : mode;
    }
    el("cloud-total").textContent=fmt(d.enrolled)+" / "+fmt(d.target)+" 人 · "+(Math.floor(d.enrolled*10000/d.target)/100).toFixed(2)+"%";
    el("cloud-progress").max=d.target;
    el("cloud-progress").value=d.enrolled;
    el("cloud-window").textContent="實測新增速度";
    el("cloud-speed").textContent=stale || d.quota?.allowNew===false ? "—" : d.speed==null ? (paused || done ? "0 人／分":"採樣中") : fmt(Math.round(d.speed/6)/10)+" 人／分";
    el("cloud-hour").textContent=d.quota?.allowNew===false ? "保留查詢額度" : d.speed==null || stale ? "近 5 分鐘" : "近 "+Math.ceil(d.elapsed/60)+" 分鐘 · 約 "+fmt(d.speed)+" 人／時";
    const eta=stale ? null : completion(d);
    el("cloud-eta").textContent=done ? "已達目標" : eta ? "約 "+when(eta) : quota?.allowNew===false ? "建檔暫停" : d.migrating ? "移轉後估算" : rosterWait ? "等待重試" : d.speed>0 && !d.cost ? "累積樣本中" : "暫無估計";
    el("cloud-remaining").textContent="剩餘 "+fmt(Math.max(0,d.target-d.enrolled))+" 人";
    const rows=[["reads","讀取"," 列"],["writes","寫入"," 列"],["requests","物件請求"," 次"],["gbSeconds","運算時間"," GB 秒"]];
    const free=quota?.free??{reads:5000000,writes:100000,requests:100000,gbSeconds:13000};
    const estimates=quota?.estimated??d.budget;
    const high=quota && rows.map(([k,title])=>[title,quota.effective[k]/free[k]]).sort((a,b)=>b[1]-a[1])[0];
    if(el("quota-mode")){
      const held=paused && ["account quota","batch budget","budget or day boundary","read budget","reserve for queries"].includes(d.reason);
      const basis=quota?.calibrated?"校正後":"保守估算";
      el("quota-mode").textContent=quota?.actual ? (held ? "背景暫停" : mode)+" · "+high[0]+basis+" "+(high[1]*100).toFixed(2)+"%" : "等待當日用量，背景暫停";
      el("quota-mode").dataset.warn=String(!quota || held || quota.stale || quota.tier>0);
      el("quota-time").textContent=quota?.through ? "Cloudflare 資料時間 "+when(quota.through)+(quota.stale?"（已延遲）":"") : "尚無當日資料";
    }
    el("quotas").replaceChildren(...rows.map(([key,title,unit])=>{
      const row=document.createElement("div"), label=document.createElement("div");
      const name=document.createElement("strong"), limit=document.createElement("small");
      name.textContent=title;
      limit.textContent="每日 "+fmt(free[key])+unit;
      label.append(name,limit);row.append(label);
      const decision=quota?.actual ? quota.effective[key] : null;
      for(const [source,value,color] of [
        ["Cloudflare 實際",quota?.actual?.[key],"#71baff"],
        ["程式預估",estimates?.[key],"#b8aceb"],
        [quota?.actual && !quota.calibrated?"保守估算 · 排程依據":"校正後用量 · 排程依據",decision,"var(--teal)"]
      ]){
        const cell=document.createElement("div"), heading=document.createElement("small"), meter=document.createElement("progress");
        const amount=document.createElement("span"), pct=document.createElement("b");
        const ratio=value/free[key];
        heading.textContent=source;
        amount.textContent=value==null?"等待資料":fmt(Math.round(value*100)/100)+unit;
        pct.textContent=value==null?"—":(100*ratio).toFixed(2)+"%";
        meter.max=free[key];meter.value=value??0;
        meter.hidden=value==null;
        meter.setAttribute("aria-label",source+" "+title);
        meter.style.setProperty("--bar",ratio>=.85?"#ff8989":ratio>=.7?"#ffcb79":color);
        cell.append(heading,amount,pct,meter);row.append(cell);
      }
      return row;
    }));
    const daily=d.daily;
    const panel=document.querySelector(".daily");
    if(panel)panel.hidden=!daily;
    if(daily && panel){
      const pct=d.enrolled ? (Math.floor(daily.done*10000/d.enrolled)/100).toFixed(2) : "0.00";
      el("daily-count").textContent=fmt(daily.done)+" / "+fmt(d.enrolled)+" 人 · "+pct+"%";
      el("daily-left").textContent="尚餘 "+fmt(daily.remaining)+" 人";
      el("daily-progress").max=d.enrolled||1;
      el("daily-progress").value=daily.done;
      const rate=stale || blocked || quota?.stopped ? null : daily.speed;
      el("daily-speed").textContent=rate==null ? (stale || blocked || quota?.stopped ? "—":"採樣中") : fmt(Math.round(rate/6)/10)+" 人／分";
      el("daily-hour").textContent="近 5 分鐘"+(rate==null?"":" · 約 "+fmt(rate)+" 人／時");
      const finish=rate>0 && quota?.tier!==85 ? d.at+3600*daily.remaining/rate : null;
      el("daily-eta").textContent=!daily.remaining ? "已完成" :
        finish && d.scanning ? (finish>=daily.start+75600 ? "可能跨日" : "約 "+when(finish)) :
        !d.scanning && !daily.indexing ? "待核對" : "暫無估計";
      const goal=daily.indexing ? "核對既有快照中" : daily.completed && !daily.remaining ?
        (daily.completed<=daily.deadline?"已達標":"逾時完成")+" · "+when(daily.completed) :
        daily.remaining && d.at>daily.deadline ? "已超過 18 小時目標" : "逾期玩家優先";
      const need=daily.deadline>d.at && daily.remaining ? Math.ceil(daily.remaining*3600/(daily.deadline-d.at)) : 0;
      el("daily-state").textContent=goal+" · 跨日優先處理 "+fmt(daily.carried)+" 人"
        +(need && d.scanning ? " · 準時完成需 "+fmt(need)+" 人／時" : "")
        +(d.scanning && rate!=null ? " · 近 5 分鐘速度換算 18 小時約 "+fmt(rate*18)+" 人" : "");
      el("daily-ages").replaceChildren(...[...daily.overdue,daily.unknown].map((n,i)=>{
        const box=document.createElement("div"),title=document.createElement("small"),v=document.createElement("strong");
        title.textContent=i===3?"待核對":"超過 "+(i+1)*24+" 小時";
        v.textContent=fmt(n)+" 人";v.className=n?"warn":"ok";
        box.append(title,v);return box;
      }));
    }
    const api=d.api;
    if(el("api-stats")){
      const n=api?.requests;
      el("api-window").textContent=n ? "批次間隔 "+d.interval+" 秒 · 並行峰值 "+api.peak+" · 重試 "+fmt(api.retries)+" 人次"
        +(d.rosterFailures ? " · 名單連續失敗 "+fmt(d.rosterFailures)+" 次" : "") : "近 5 分鐘無樣本";
      const cells=n ? [
        ["請求次數",fmt(n)],["平均耗時",fmt(api.avgMs)+" ms"],
        ["失敗率",(100*api.failed/n).toFixed(2)+"%",api.failed],
        ["失敗次數",fmt(api.failed),api.failed],["逾時",fmt(api.timeouts),api.timeouts],
        ["限流 429",fmt(api.limited),api.limited]
      ] : [];
      el("api-stats").replaceChildren(...cells.map(([label,value,count])=>{
        const box=document.createElement("div"),title=document.createElement("small"),v=document.createElement("strong");
        title.textContent=label;v.textContent=value;
        if(count!=null)v.className=count?"warn":"ok";
        box.append(title,v);return box;
      }));
    }
    el("cloud-last").textContent="最近批次 "+when(d.updated)+" · 本日已更新 "+fmt(d.refreshed)+" 人 · 累計檢查 "+fmt(d.checked)+" 次"
      +(d.grouped==null ? "" : " · 已分組 "+fmt(d.grouped)+" 人")
      +(d.missed ? " · 本輪未更新 "+fmt(d.missed)+" 人" : "");
    document.querySelector(".cloud-data").hidden=false;
  } catch {
    if (signal.aborted) return;
    state.dataset.mode="paused";
    state.textContent=document.querySelector(".cloud-data").hidden ? storageNotice("暫時無法取得，稍後自動重試"):"更新失敗 · 保留上次資料";
  }
}
