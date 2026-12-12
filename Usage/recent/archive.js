import {day} from "./collect.js";

// Newest snapshot plus reverse patches. Each patch restores only changed counters.
// A two-element row removes a ship that did not yet exist in the previous snapshot.
const key = row => row[0]*4 + row[1];
const index = rows => new Map(rows.map(row => [key(row),row]));

export function append(archive,captured,rows) {
  if (!archive) return {captured,rows,previous:[]};
  if (captured <= archive.captured) return archive;
  const changes = [];
  if (rows !== archive.rows) {
    const newer = index(rows);
    for (const old of archive.rows) {
      const current = newer.get(key(old));
      if (!current || old.some((v,i)=>current[i] !== v)) changes.push(old);
      newer.delete(key(old));
    }
    for (const added of newer.values()) changes.push(added.slice(0,2));
  }
  const previous = [[archive.captured,changes],...archive.previous].filter(([ts])=>ts>=captured-31*day);
  return {captured,rows,previous};
}

export function select(archive,cutoff) {
  if (!archive || archive.captured < cutoff) return {captured:null,rows:[]};
  let captured = archive.captured;
  const rows = index(archive.rows);
  for (const [ts,changes] of archive.previous) {
    if (ts < cutoff) break;
    for (const row of changes) {
      if (row.length === 2) rows.delete(key(row));
      else rows.set(key(row),row);
    }
    captured = ts;
  }
  return {captured,rows:[...rows.values()]};
}

export async function pack(archive) {
  const input = new Response(JSON.stringify(archive));
  return new Response(input.body.pipeThrough(new CompressionStream("gzip"))).arrayBuffer();
}

export async function readArchive(sql) {
  const entries = sql.exec("SELECT captured,counters FROM history ORDER BY captured").toArray();
  let archive;
  for (const {captured,counters} of entries) {
    // Original releases wrote one JSON snapshot per day. Migrate on the next daily write.
    if (typeof counters === "string") archive = append(archive,captured,JSON.parse(counters));
    else archive = await new Response(new Response(counters).body.pipeThrough(new DecompressionStream("gzip"))).json();
  }
  return archive;
}
