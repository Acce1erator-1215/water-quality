import {execFileSync} from "node:child_process";
import {readFileSync} from "node:fs";
import {fileURLToPath} from "node:url";
import {fetchReport} from "./quota.js";

// Optional desktop relay. Keep the Wrangler login on this device. Only the
// timestamp and four counters are sent to the private KV namespace.
let stage=10;
async function sync(){
  const cwd=fileURLToPath(new URL("../",import.meta.url));
  const config=readFileSync(new URL("./wrangler.toml",import.meta.url),"utf8");
  const namespace=config.match(/binding = "QUOTA_FEED"\s+id = "([a-f0-9]{32})"/)?.[1];
  if(!namespace)throw Error();
  const cli=fileURLToPath(new URL("../node_modules/wrangler/wrangler-dist/cli.js",import.meta.url));
  stage=11;
  const {token}=JSON.parse(execFileSync(process.execPath,[cli,"auth","token","--json"],{
    cwd,windowsHide:true,encoding:"utf8",timeout:35000,stdio:["ignore","pipe","pipe"],
    env:{...process.env,WRANGLER_SEND_METRICS:"false"}
  }));
  if(!token)throw Error();
  const headers={Authorization:"Bearer "+token};
  const api="https://api.cloudflare.com/client/v4/accounts";
  stage=12;
  const accounts=await fetch(api,{headers,redirect:"error",signal:AbortSignal.timeout(8000)});
  stage=13;
  const list=(await accounts.json()).result;
  if(!accounts.ok || list?.length!==1)throw Error();
  const id=list[0].id;
  const at=Math.floor(Date.now()/1000);
  stage=14;
  const report=await fetchReport(id,token,at);
  if(at-report.through>600)throw Error();
  stage=15;
  const result=await fetch(api+"/"+id+"/storage/kv/namespaces/"+namespace+"/values/usage-v1?expiration_ttl=86400",{
    method:"PUT",headers:{...headers,"Content-Type":"application/octet-stream"},
    signal:AbortSignal.timeout(8000),redirect:"error",body:JSON.stringify(report)
  });
  stage=16;
  if(!result.ok || !(await result.json()).success)throw Error();
  console.log(JSON.stringify(report));
}
const repeat=process.argv.includes("--watch");
do {
  try{ await sync(); }
  catch{
    console.error("Account usage sync failed at step "+stage);
    if(!repeat)process.exitCode=stage;
  }
  if(repeat)await new Promise(resolve=>setTimeout(resolve,180000));
}while(repeat);
