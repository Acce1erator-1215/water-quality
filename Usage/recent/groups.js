import {DurableObject} from "cloudflare:workers";
import {append,pack,select} from "./archive.js";
import {boundary,collect,day} from "./collect.js";

export const width=8;
export const shard=(env,slot)=>env.GROUPS.getByName("asia/"+(slot%64));
const time=()=>Math.floor(Date.now()/1000);
const equal=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
const headers=a=>a?.rows.filter(r=>r[0]===0);
const battles=a=>headers(a)?.find(r=>r[1]===0)?.[2];
const check=(ok)=>{if(!ok) throw Error("invalid group");};
const hash=async data=>Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",data)),b=>b.toString(16).padStart(2,"0")).join("");
const decode=bytes=>new Response(new Response(bytes).body.pipeThrough(new DecompressionStream("gzip"))).json();
function validate(id,a) {
  check(/^[1-9]\d{0,9}$/.test(id) && +id<=4294967295 && a.profile?.region==="asia" &&
    String(a.profile.id)===id && Number.isSafeInteger(a.captured) && a.captured===a.profile.captured &&
    Number.isSafeInteger(a.profile.requested) && Array.isArray(a.previous) && battles(a)>0);
  let last=a.captured;
  for(const [ts] of a.previous){check(Number.isSafeInteger(ts)&&ts<last);last=ts;}
  for(const rows of [a.rows,...a.previous.map(p=>p[1])]){
    const keys=new Set();
    for(const r of rows){
      const k=r[0]*4+r[1];
      check((r.length===8 || (rows!==a.rows && r.length===2)) &&
        r.every(Number.isSafeInteger) && r[0]>=0 && r[1]>=0 && r[1]<4 && !keys.has(k));
      keys.add(k);
    }
  }
}

export class Groups extends DurableObject {
  constructor(ctx,env) {
    super(ctx,env);
    this.sql=ctx.storage.sql;
    this.bindings=env;
    this.sql.exec("CREATE TABLE IF NOT EXISTS bundles (slot INTEGER PRIMARY KEY,rev INTEGER NOT NULL,digest TEXT NOT NULL,data BLOB NOT NULL)");
  }

  async read(slot) {
    check(Number.isSafeInteger(slot)&&slot>0);
    const row=this.sql.exec("SELECT * FROM bundles WHERE slot=?",slot).toArray()[0];
    if(!row) return {rev:0,players:{}};
    check(await hash(row.data)===row.digest);
    const obj=await decode(row.data);
    check(obj.format===1 && obj.slot===slot && obj.rev===row.rev && Object.keys(obj.players).length<=width);
    for(const [id,a] of Object.entries(obj.players)) validate(id,a);
    return obj;
  }

  async summary(slot) {
    const {players,rev,removed=[]}=await this.read(slot);
    return {rev,removed,bytes:this.sql.databaseSize??0,accounts:Object.fromEntries(Object.entries(players).map(([id,a])=>
      [id,{headers:headers(a),captured:a.captured,requested:a.profile.requested,legacy:a.profile.legacy}]))};
  }

  // All patches are absolute snapshots, never increments. Retry a stale group
  // only when the affected player's baseline is still the same.
  async apply(slot,patches) {
    const ids=patches.map(p=>String(p.id));
    check(ids.length<=width && new Set(ids).size===ids.length);
    for(let attempt=0;attempt<4;attempt++){
      const {rev,players,removed=[]}=await this.read(slot);
      const dropped=new Set(removed);
      const results={};
      let dirty=false;
      for(const p of patches) {
        const id=String(p.id);
        check(/^[1-9]\d{0,9}$/.test(id) && Number.isSafeInteger(p.ts));
        const old=players[id];
        if ((old?.captured ?? null)!==p.base) {
          results[id]="retry";continue;
        }
        if (p.drop) {
          if(old){delete players[id];dropped.add(id);dirty=true;}
          results[id]="skip";continue;
        }
        const before=old ?? p.seed;
        if(before) validate(id,before);
        if(old && p.ts<=old.captured){results[id]="retry";continue;}
        if(p.keep && !before) throw Error("missing baseline");
        let a;
        if(p.keep) a=before;
        else {
          const rows=p.same ? before?.rows : p.rows;
          check(rows?.length && (!p.same || equal(headers(before),p.headers)));
          if(before && (p.ts<=before.captured || battles({rows})<battles(before))) {
            results[id]="retry";continue;
          }
          a=append(before,p.ts,rows);
        }
        const active=!before || battles(a)>battles(before) || p.lookup;
        a={...a,profile:{id,region:"asia",managed:true,captured:a.captured,
          requested:active ? p.ts : before.profile.requested,legacy:!!(p.seed||before?.profile.legacy)}};
        validate(id,a);
        dropped.delete(id);
        players[id]=a;
        dirty=true;
        results[id]="ok";
      }
      if(!dirty) return results;
      check(Object.keys(players).length<=width);
      const next={format:1,slot,rev:rev+1,players,removed:Array.from(dropped).slice(-2*width)};
      const data=await pack(next);
      check(data.byteLength<7000000 && equal(await decode(data),next));
      const digest=await hash(data);
      const saved=rev ?
        this.sql.exec("UPDATE bundles SET rev=rev+1,digest=?,data=? WHERE slot=? AND rev=? RETURNING rev",digest,data,slot,rev) :
        this.sql.exec("INSERT OR IGNORE INTO bundles VALUES(?,1,?,?) RETURNING rev",slot,digest,data);
      if(saved.toArray().length) return results;
    }
    throw Error("busy");
  }

  async lookup(slot,id,days,watch) {
    const ts=time();
    const {players}=await this.read(slot);
    let a=players[id];
    if(!a) return null;
    const capture=a.captured<boundary("asia",ts);
    if(!watch || capture){
      const rows=await collect("asia",id,capture,a.rows);
      if(rows===null) {
        if(a.profile.legacy) await this.bindings.HISTORY.getByName("v1/asia/"+id).purgeLegacy();
        await this.apply(slot,[{id,base:a.captured,ts,drop:true}]);
        return null;
      }
      if(capture && rows.length){
        await this.apply(slot,[{id,base:a.captured,ts,rows,lookup:true}]);
      }
      a=(await this.read(slot)).players[id];
      if(!a) return null;
      if(capture && a.captured<boundary("asia",ts)) throw Error("incomplete");
    }
    if(watch) return true;
    return {region:"asia",id,...select(a,ts-days*day),next:boundary("asia",ts)+day};
  }
}
