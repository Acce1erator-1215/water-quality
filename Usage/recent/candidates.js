import { day } from "./collect.js";

export function candidates(items, now, math=null) {
  if (!Array.isArray(items)) throw Error("Invalid roster");
  const projected=math?.candidates(items,now,day);
  if (projected != null) return projected;
  return items.filter(p => p?.is_hidden_statistics === false && !p.is_banned && !p.is_press &&
    Number.isSafeInteger(p.id) && p.id > 0 && p.id <= 4294967295 &&
    Number.isSafeInteger(p.last_battle_time) && p.last_battle_time >= now - 30*day &&
    p.last_battle_time <= now && p.battles_count > 0)
    .sort((a,b) => b.last_battle_time - a.last_battle_time).map(p => p.id);
}
