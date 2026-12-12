// Operator-only, bounded seeding. The existing PlayerHistory alarm handles subsequent days.
import {setTimeout as delay} from "node:timers/promises";
import {pathToFileURL} from "node:url";
import {realms, day} from "./collect.js";

const service = "https://water-quality-recent.water-quality-usage.workers.dev";

export function candidates(items, now) {
  if (!Array.isArray(items)) throw Error("Invalid roster");
  return items.filter(p => p?.is_hidden_statistics === false && !p.is_banned && !p.is_press &&
    Number.isSafeInteger(p.id) && p.id > 0 && p.id <= 4294967295 &&
    Number.isSafeInteger(p.last_battle_time) && p.last_battle_time >= now - 30*day &&
    p.last_battle_time <= now && p.battles_count > 0)
    .sort((a,b) => b.last_battle_time - a.last_battle_time).map(p => p.id);
}

async function request(url, method = "GET") {
  return fetch(url, {method, redirect:"error", signal:AbortSignal.timeout(20000)});
}

async function roster(region, tag) {
  const root = "https://clans.worldofwarships." + realms[region][0] + "/api/";
  const query = new URLSearchParams({search:tag,limit:"10",battle_type:"pvp",offset:"0"});
  const search = await request(root+"search/clans/?"+query);
  if (!search.ok) throw Error("Clan search HTTP "+search.status);
  const clan = (await search.json()).clans.find(c => c.tag === tag && c.is_hidden_by_account === false);
  if (!clan || !Number.isSafeInteger(clan.id)) return [];
  await delay(1000);
  const members = await request(root+"members/"+clan.id+"/");
  if (!members.ok) throw Error("Roster HTTP "+members.status);
  const data = await members.json();
  if (data.status !== "ok") throw Error("Roster unavailable");
  return candidates(data.items, Math.floor(Date.now()/1000));
}

async function main([region, ...args]) {
  const commit = args.at(-1) === "--apply";
  if (commit) args.pop();
  if (!Object.hasOwn(realms,region) || !args.length || args.length > 10 ||
      args.some(tag => !/^[A-Z0-9_-]{2,5}$/.test(tag)))
    throw Error("Usage: node enroll.mjs asia|na|eu TAG [TAG ...] [--apply]");
  const ids = new Set();
  for (const tag of new Set(args)) {
    if (ids.size >= 100) break;
    const list = await roster(region,tag);
    console.log(tag, list.length, "eligible");
    for (const id of list) if (ids.size < 100) ids.add(id);
    await delay(1000);
  }
  console.log(ids.size, "unique candidates", commit ? "applying" : "dry run");
  if (!commit) return;
  let accepted = 0, unavailable = 0;
  for (const id of ids) {
    const response = await request(service+"/v1/"+region+"/"+id+"?watch=1&days=30","POST");
    if (response.status === 204) accepted++;
    else if (response.status === 404) unavailable++;
    else throw Error("Enrollment stopped: HTTP "+response.status);
    if ((accepted + unavailable)%10 === 0) console.log({accepted,unavailable});
    await delay(1750);
  }
  console.log("Finished", {accepted,unavailable});
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  main(process.argv.slice(2)).catch(err => {console.error(err.message);process.exitCode=1;});
