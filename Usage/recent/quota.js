const day=86400;
export const free={reads:5000000,writes:100000,requests:100000,gbSeconds:13000};
const keys=Object.keys(free);
const each=fn=>Object.fromEntries(keys.map(k=>[k,fn(k)]));
export const background=each(k=>free[k]*0.9);
// Allow for polling, alarm repairs and settlement after a stop.
const overhead={reads:4000,writes:650,requests:650,gbSeconds:100};
const valid=values=>keys.every(k=>Number.isFinite(values?.[k]) && values[k]>=0);

export function parseReport(data,at){
  if(data?.errors?.length || data?.data?.viewer?.accounts?.length!==1)throw Error("analytics unavailable");
  const account=data.data.viewer.accounts[0];
  const totals=account.p?.[0]?.sum;
  const through=Math.min(at,Date.parse(account.last?.[0]?.dimensions?.datetimeMinute)/1000+60);
  const usage={reads:totals?.rowsRead,writes:totals?.rowsWritten,
    gbSeconds:totals?.duration,requests:account.i?.[0]?.sum?.requests};
  if(!valid(usage) || !Number.isFinite(through))throw Error("incomplete report");
  return {at,through,usage};
}

export async function fetchReport(id,token,at){
  if(!/^[0-9a-f]{32}$/.test(id) || !token)throw Error("analytics not configured");
  const iso=t=>new Date(t*1000).toISOString();
  const query='{viewer{accounts(filter:{accountTag:"ACCOUNT"}){p:durableObjectsPeriodicGroups(limit:1,filter:{datetime_geq:"START",datetime_lt:"END"}){sum{rowsRead rowsWritten duration}} i:durableObjectsInvocationsAdaptiveGroups(limit:1,filter:{datetime_geq:"START",datetime_lt:"END"}){sum{requests}} last:durableObjectsPeriodicGroups(limit:1,filter:{datetime_geq:"START",datetime_lt:"END"},orderBy:[datetimeMinute_DESC]){dimensions{datetimeMinute}}}}}'
    .replace("ACCOUNT",id).replaceAll("START",iso(at-at%day)).replaceAll("END",iso(at));
  const response=await fetch("https://api.cloudflare.com/client/v4/graphql",{
    // This Worker compatibility date supports manual redirects. Reject 3xx below.
    method:"POST",redirect:"manual",signal:AbortSignal.timeout(8000),
    headers:{Authorization:"Bearer "+token,"Content-Type":"application/json",
      Accept:"application/json","User-Agent":"WaterQuality-Usage/1.0"},
    body:JSON.stringify({query})
  });
  if(!response.ok)throw Error("analytics HTTP "+response.status);
  return parseReport(await response.json(),at);
}

export async function readReport(env,t){
  if(env.CF_ANALYTICS_TOKEN){
    try{
      const sample=await fetchReport(env.CF_ANALYTICS_ACCOUNT,env.CF_ANALYTICS_TOKEN,t);
      return {...sample,source:"cloud"};
    }catch(error){
      // Restrict diagnostics to known codes. Never log the query or API response.
      const reason=/^(analytics (HTTP [1-5]\d\d|not configured|unavailable)|incomplete report)$/.test(error?.message)
        ?error.message:error?.name==="TimeoutError"?"timeout":"transport";
      console.warn("Cloudflare report unavailable: "+reason);
    }
  }
  const sample=await env.QUOTA_FEED?.get("usage-v1","json");
  return sample?{...sample,source:"relay"}:null;
}

// Stored separately from the scheduler cursor. A concurrent alarm cannot clobber a sample.
export function recordReport(previous,sample,t,state={},math=null){
  const start=t-t%day;
  if(!Number.isInteger(sample?.at) || sample.at<start || sample.at>t+5 ||
     !Number.isInteger(sample.through) || sample.through<start || sample.through>sample.at ||
     !valid(sample.usage) || previous?.at>=sample.at)return null;
  const prior=previous?.at>=start?previous:null;
  const {at,through}=sample;
  if(prior && through<prior.through)return null;
  const usage=each(k=>sample.usage[k]);
  const high=each(k=>Math.max(usage[k],prior?.high[k]||0));
  const trail=state.quotaTrail??[];
  const point=ts=>trail.findLast(([when])=>when>=start && when<=ts);
  // Settle each dimension independently. A delayed requests dataset, a duplicate
  // minute or a downward revision must not erase outstanding background spend.
  const base=point(through-180);
  const settled=each(k=>{
    const last=prior?.settled?.[k]??0;
    if(!base || usage[k]<=(prior?.high[k]??0) || through===prior?.through)return last;
    return Math.max(last,base[1][k]||0);
  });

  // Compare changes over matched windows, never the cumulative ratio (which
  // includes startup work). Bound the history and discard old or idle samples.
  const history=(prior?.history??[]).filter(([ts])=>ts>=through-900 && ts<through);
  const current=point(through);
  const factor=each(k=>{
    if(!current || through-current[0]>90)return 1;
    const first=history.find(([ts])=>through-ts>=360);
    if(!first)return 1;
    const native=math?.calibrate(high[k],first[1][k],current[1][k],first[2][k],overhead[k]);
    if(native!=null)return native;
    const delta=current[1][k]-first[2][k];
    if(!(delta>=overhead[k]/4))return 1;
    const observed=(high[k]-first[1][k])/delta;
    // Never discount an unreported batch. Increase its price when the recent
    // account burn exceeds the model, including a margin for reporting jitter.
    return Math.max(1,Math.min(3,Math.ceil(observed*110)/100));
  });
  if(current && through-current[0]<=90)history.push([through,high,current[1]]);
  return {at,through,source:sample.source==="cloud"?"cloud":"relay",usage,high,settled,factor,history:history.slice(-8)};
}

// One minute checkpoints of estimated background spend, carried in existing progress writes.
export function checkpoint(s,t){
  const times=s.quotaTrail??=[];
  if(times.length && times.at(-1)[0]>=t-t%day && t-times.at(-1)[0]<60)return;
  times.push([t,each(k=>s.budget[k]||0)]);
  s.quotaTrail=times.filter(([ts])=>ts>=t-t%day && ts>=t-2400);
}

function projectBudget(estimated, settled, high, factor, includeEstimate){
  const pending=each(k=>{
    const base=settled[k];
    const raw=estimated[k]-(base<=estimated[k]?base:0);
    return Math.ceil(raw*factor[k]*100)/100;
  });
  const effective=each(k=>Math.max(high[k]+pending[k],includeEstimate ? estimated[k]:0)+overhead[k]);
  // Existing batch gates consume raw units.
  const remaining=each(k=>Math.max(0,(background[k]-effective[k])/factor[k]));
  return {pending,effective,remaining,limits:each(k=>estimated[k]+remaining[k])};
}

export function protection(s,report,t,math=null){
  const start=t-t%day;
  const actual=report?.at>=start ? report:null;
  const budget=s.budget?.date===Math.floor(t/day)?s.budget:{};
  const age=actual ? t-actual.through : null;
  const stale=!actual || age>600;
  const estimated=each(k=>budget[k]||0);
  // Pre-upgrade reports have no settlement cursor. Keep the previous guard
  // until the next report rather than inferring a credit at read time.
  const legacy=actual && !actual.settled &&
    s.quotaTrail?.findLast(([ts])=>ts>=start && ts<=actual.through-120)?.[1];
  const factor=each(k=>actual?.factor?.[k]??1);
  const settled=each(k=>actual?.settled?.[k]??legacy?.[k]??0);
  const high=each(k=>actual?.high[k]??0);
  const includeEstimate=stale || !actual?.settled;
  const {pending,effective,remaining,limits}=
    math?.project(keys,estimated,settled,high,factor,background,overhead,includeEstimate)
    ?? projectBudget(estimated,settled,high,factor,includeEstimate);
  const ratio=Math.max(...keys.map(k=>effective[k]/free[k]));
  const tier=ratio>=.9 ? 90 : ratio>=.85 ? 85 : ratio>=.8 ? 80 : ratio>=.7 ? 70 : 0;
  const stopped=tier===90 || !actual || age>1800;
  return {source:actual?.source??null,at:actual?.at??null,through:actual?.through??null,actual:actual?.usage??null,estimated,
    effective,remaining,pending,factor,calibrated:!!actual?.settled && !stale,limits,free,tier,stale,stopped,allowNew:!stopped && !stale && tier<80};
}
