export const realms = {asia: ["asia",21], eu: ["eu",5], na: ["com",10]};
export const day = 86400;
const modes = ["pvp","pvp_solo","pvp_div2","pvp_div3"];
const keys = ["battles_count","wins","damage_dealt","frags","original_exp","planes_killed"];
const idPattern = /^[1-9][0-9]{0,9}$/;

export function parseRequest(request) {
  const url = new URL(request.url);
  const parts = /^\/v1\/(asia|eu|na)\/([1-9][0-9]{0,9})$/.exec(url.pathname);
  const days = url.searchParams.get("days");
  if (request.method !== "POST" || !parts || Number(parts[2]) > 4294967295 ||
      !/^(?:[0-9]|[12][0-9]|30)$/.test(days)) return null;
  return {region: parts[1], id: parts[2], days: Number(days) || 30, watch:url.searchParams.get("watch")==="1"};
}

export function boundary(region, now) {
  const offset = realms[region][1] * 3600;
  return Math.floor((now - offset) / day) * day + offset;
}

// Clear the timeout as soon as the body arrives so an idle object can hibernate.
export async function fetchJson(url, timeout, prefix="") {
  const controller=new AbortController();
  const timer=setTimeout(()=>controller.abort(),timeout);
  try {
    const response=await fetch(url,{redirect:"manual",signal:controller.signal});
    if (!response.ok) throw Error(prefix+"HTTP "+response.status);
    if (prefix && !response.headers.get("content-type")?.includes("json")) throw Error("response type");
    return await response.json();
  } finally {
    clearTimeout(timer);
  }
}

async function load(root, suffix, id, get) {
  const body = await get(root+suffix,9000);
  // Temporary missing accounts must not wipe a verified archive.
  if (body.status === "not_found") throw Error("account");
  if (body.data?.hidden_profile === true) return null;
  const player = body.data?.[id];
  if (body.status !== "ok" || !player) throw Error("account");
  if (player.hidden_profile === true) return null;
  if (!player.statistics) throw Error("statistics");
  return player.statistics;
}

export async function collect(region, id, needSnapshot, previous, get=fetchJson, math=null) {
  const root = "https://vortex.worldofwarships." + realms[region][0] + "/api/accounts/" + id + "/";
  const current = await load(root, "", id, get);
  if (!current) return null;
  if (!current.pvp) throw Error("missing pvp");
  if (!needSnapshot) return [];
  if (previous && modes.every((mode,i) => {
    const header = previous.find(row => row[0] === 0 && row[1] === i);
    const stats = current[mode];
    if (!stats) return false;
    return header ? keys.every((k,j)=>stats[k] === header[j+2]) :
      stats.battles_count === 0 || Object.keys(stats).length === 0;
  })) return previous;
  const jobs = modes.map(async (mode, index) => {
    const expected = current[mode];
    if (!expected || (Object.keys(expected).length && !Number.isSafeInteger(expected.battles_count)))
      throw Error("missing mode");
    if (!expected.battles_count) return [];
    const ships = await load(root, "ships/" + mode + "/", id, get);
    if (ships === null) return null;
    const rows = [];
    for (const [ship, entry] of Object.entries(ships)) {
      const stats = entry[mode];
      if (!stats?.battles_count) continue;
      if (!idPattern.test(ship) || Number(ship) > 4294967295) throw Error("ship");
      const values = keys.map(key => {
        const value = stats[key];
        if (!Number.isSafeInteger(value) || value < 0) throw Error("counter " + key);
        return value;
      });
      rows.push([Number(ship),index,...values]);
    }
    // A fight may finish during collection. Never save a split baseline.
    const counters = keys.map(key => expected[key]);
    let matches = math?.matchesShipCounters(rows,counters);
    if (matches == null) {
      const totals = keys.map(() => 0);
      for (const row of rows) for (let k = 0; k < totals.length; k++) totals[k] += row[k+2];
      matches = keys.every((key,k) => key === "frags" || totals[k] === counters[k]);
    }
    if (!matches) throw Error("inconsistent " + mode);
    // Some legacy accounts have a different net frag count in their account totals.
    if (!Number.isSafeInteger(expected.frags)) throw Error("counter frags");
    rows.unshift([0,index,...counters]);
    return rows;
  });
  if(get===fetchJson){
    const rows=await Promise.all(jobs);
    return rows.includes(null) ? null : rows.flat();
  }
  const settled=await Promise.allSettled(jobs);
  const error=settled.find(r=>r.status==="rejected");
  if(error) throw error.reason;
  const result=settled.map(r=>r.value);
  return result.includes(null) ? null : result.flat();
}
