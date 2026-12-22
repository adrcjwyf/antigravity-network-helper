'use strict';
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const prefix = '\\\\.\\pipe\\';
const transportTypes = new Set(['vless','vmess','ss','shadowsocks','ssr','shadowsocksr','trojan','tuic','hysteria','hysteria2','http','socks5','wireguard','snell','anytls','ssh','mieru','sudoku','masque']);
const pins = ['AG-PIN-1','AG-PIN-2','AG-PIN-3'];
const fail = s => { throw new Error(s); };
function scalar(raw) {
  let s = raw.trim();
  if (s.startsWith('"')) { try {return JSON.parse(s);} catch {fail('Invalid controller pipe.');} }
  return s.startsWith("'") && s.endsWith("'") ? s.slice(1,-1).replace(/''/g,"'") : s;
}
function localController() {
  const file = path.join(process.env.APPDATA, 'io.github.clash-verge-rev.clash-verge-rev', 'clash-verge.yaml');
  const src = fs.readFileSync(file,'utf8').replace(/^\uFEFF/,'');
  const m = src.match(/^external-controller-pipe:[ \t]*(.+)$/m);
  if (!m) fail('external-controller-pipe is missing from clash-verge.yaml');
  let pipe = scalar(m[1].replace(/\s+#.*$/,''));
  if (!pipe.startsWith(prefix) || !/^[\w.-]+$/.test(pipe.slice(prefix.length))) fail('Expected a local Windows controller pipe.');
  function req(method, uri, value) {
    return new Promise((resolve,reject)=>{
      const body = value === undefined ? null : JSON.stringify(value);
      const r = http.request({method,socketPath:pipe,path:uri,headers:body ? {'Content-Type':'application/json','Content-Length':Buffer.byteLength(body)} : {}}, res=>{
        res.setEncoding('utf8'); let data='';
        res.on('error',()=>reject(Error('Incomplete controller response.')));
        res.on('data', chunk=>{data+=chunk});
        res.on('end',()=>{
          if (res.statusCode!==200 && !(method==='PUT' && res.statusCode===204)){
            let message;
            try{message=JSON.parse(data).message;}catch{}
            const probeFailed=(res.statusCode===503 && message==='An error occurred in the delay test') ||
                              (res.statusCode===504 && message==='Timeout');
            return reject(Object.assign(Error('Clash controller rejected request (HTTP '+res.statusCode+').'),{statusCode:res.statusCode,probeFailed}));
          }
          try { resolve(data?JSON.parse(data):null); } catch { reject(Error('Invalid controller response.')); }
        });
      });
      r.setTimeout(6000,()=>r.destroy(Error('Clash timeout')));r.on('error',reject);r.end(body);
    });
  }
  return async (method, uri, value) => {
    try {return await req(method,uri,value);} catch (e) {
      // Discover the core's pipe only on the initial read, never retry a mutation.
      const id = pipe.match(/-([a-f0-9]{64})$/i)?.[1];
      if (method!=='GET' || uri!=='/configs' || e.code!=='ENOENT' || !id) throw e;
      const hits=fs.readdirSync(prefix).filter(k=>k.startsWith('verge-mihomo-') && k.endsWith('-'+id));
      if(hits.length!==1)fail('Configured controller is unavailable; no unique pipe for this instance.');
      pipe=prefix+hits[0];return req(method,uri,value);
    }
  }
}
function leaf(p,n) {
  const x=Object.hasOwn(p,n) && p[n];
  return !!(x && !x.all && !x.now && transportTypes.has(String(x.type).toLowerCase()) && !x['dialer-proxy'] && !x.interface && !x['interface-name'] && !/^(?:AG-(?:BOOT|PIN)-|DNS-BOOT-IP$)/i.test(n));
}
function selector(x) {return !!(x && String(x.type).toLowerCase()==='selector' && Array.isArray(x.all));}
function region(n) {return /^(us|jp)[-.]/i.exec(n)?.[1].toLowerCase();}
function rank(p,n) {
  const x=p[n];let last=null;const now=Date.now();
  for(const [url,entry] of Object.entries(x.extra||{})){
    let h; try{h=new URL(url).hostname.toLowerCase();}catch{continue;}
    if(!['www.google.com','google.com','www.gstatic.com','gstatic.com'].includes(h))continue;
    for(const r of (Array.isArray(entry.history)?entry.history:[])){
      const t=Date.parse(r.time);
      if(t<=now+60000 && t>=now-86400000 && (!last || t>last.t))last={t,delay:r.delay};
    }
  }
  const f=/-cdn[.-]/i.test(n)?'cdn':/-xtls[.-]/i.test(n)?'xtls':/\bgrpc\b/i.test(n)?'grpc':/\bws\b/i.test(n)?'ws':x.type;
  return {n,tier:last?(last.delay>0?0:2):1,delay:last?.delay||Infinity,key:region(n)+':'+f};
}
function candidates(p, group) {
  const catalog=new Set(p['DNS-OUT']?.all||[]);
  const rows=[...new Set(group.all)].filter(n=>catalog.has(n)&&region(n)&&leaf(p,n)).map(n=>rank(p,n));
  rows.sort((a,b)=>a.tier-b.tier||a.delay-b.delay);
  const out=[];
  for(const tier of [0,1,2]){
    const buckets=new Map();
    for(const r of rows.filter(r=>r.tier===tier)){if(!buckets.has(r.key))buckets.set(r.key,[]);buckets.get(r.key).push(r.n);}
    while(buckets.size){for(const [k,v] of buckets){out.push(v.shift());if(out.length===12)return out;if(!v.length)buckets.delete(k);}}
  }
  return out;
}
async function run(args, api) {
  const [cmd, first, second, third, expectedGroup] = args;
  const repairingSystem = cmd === '--repair-system';
  const a = repairingSystem ? second : first;
  const b = repairingSystem ? third : second;
  const counts={'--guard-config':1,'--release':2,'--main-health':2,'--healthy':2,'--healthy-shared':2,'--healthy-us':2,'--healthy-jp':2,'--routes':2,'--pin':3,'--promote':3,'--repair-system':5,'--node-addresses':3};
  if(args.length && (!Object.hasOwn(counts,cmd)||counts[cmd]!==args.length))fail('Invalid helper arguments.');
  const get=uri=>api('GET',uri);
  const cfg=await get('/configs');
  if(cmd==='--guard-config'){
    return {mode:cfg.mode, ipv6:cfg.ipv6, tun:!!cfg.tun?.enable, mixedPort:cfg['mixed-port']};
  }
  if(cmd==='--release'){
    if(!/^[123]$/.test(a))fail('Invalid isolation slot.');
    const pin=pins[Number(a)-1],uri='/proxies/'+encodeURIComponent(pin);
    const group=await get(uri);
    if(!selector(group)||group.name!==pin||group.hidden!==true||!group.all.includes('REJECT'))
      fail('Release requires the exact dedicated hidden selector.');
    if(group.now!=='REJECT')await api('PUT',uri,{name:'REJECT'});
    if((await get(uri)).now!=='REJECT')fail('Dedicated slot release was not confirmed.');
    return {pinned:'REJECT',port:17870+Number(a)};
  }
  if(cfg.tun?.enable)fail('Use system proxy mode with TUN off.');
  const {proxies:p}=await get('/proxies');let root='GLOBAL';
  if(cfg.mode==='rule'){const r=(await get('/rules')).rules.at(-1);if(r?.type?.toLowerCase()!=='match')fail('No identifiable default rule group.');root=r.proxy;}
  else if(cfg.mode!=='global')fail('Select a proxy in Clash first.');
  let name=root;const seen=new Set();while(Object.hasOwn(p,name)&&p[name]?.now){if(seen.has(name))fail('Proxy group loop');seen.add(name);name=p[name].now;}
  if(!Object.hasOwn(p,name)||!p[name]||['direct','reject','pass','relay'].includes(String(p[name].type).toLowerCase())||p[name].all)fail('Select a single proxy node.');
  if(!cmd)return {node:name};
  if(cmd==='--node-addresses'){
    if(a!==name||!/^[a-z0-9.-]+$/i.test(b))fail('Node selection changed or hostname is invalid.');
    if(!seen.has('DNS-OUT'))fail('Current selection does not use DNS-OUT.');
    const v=await get('/dns/query?type=A&name='+encodeURIComponent(b));if(v.Status!==0)fail('Clash could not resolve the node.');
    return (v.Answer||[]).filter(r=>r.type===1).map(r=>r.data);
  }
  const gp=k=>'/proxies/'+encodeURIComponent(k);
  async function setChecked(k,target,old){
    const g=await get(gp(k));
    if(!selector(g)||!g.all.includes(target)||(old!==undefined&&g.now!==old))fail('Proxy selection changed; no switch authorized.');
    if(g.now!==target)await api('PUT',gp(k),{name:target});
    if((await get(gp(k))).now!==target)fail('Proxy switch was not confirmed.');
  }
  // Older app workers may still call this after an upgrade. The system-route
  // guard owns shared repair and verifies the real HTTP proxy before switching.
  if(cmd==='--promote')return {node:name,changed:false};
  if(cmd==='--main-health'||repairingSystem){
    const k='DNS-OUT', favorite='常用线路';
    function routeKey(cfg,root,table,old){
      const group=table[k], common=table[favorite];
      if(cfg.ipv6!==false || cfg.tun?.enable || cfg.mode!=='rule' || root!==k || !selector(group) || !leaf(table,old))
        fail('Main selection or mode changed; no switch authorized.');
      if(group.now===old && group.all.includes(old))return k;
      if(group.now===favorite && group.all.includes(favorite) && selector(common) && common.now===old && common.all.includes(old))return favorite;
      fail('Main route changed or uses an unsupported nested group.');
    }
    if(repairingSystem && !region(a))fail('Only US/JP shared residential routes participate in automatic recovery.');
    const initial=routeKey(cfg,root,p,a);
    if(repairingSystem && (!/^[123]$/.test(first) || initial!==expectedGroup))
      fail('Private slot or shared selection changed since the failure.');
    const targets=['https://www.google.com/generate_204','https://1.1.1.1/cdn-cgi/trace'];
    async function probe(url){
      try{
        const r=await get(gp(a)+'/delay?timeout=4000&url='+encodeURIComponent(url));
        if(!Number.isFinite(r?.delay)||r.delay<0)fail('Invalid controller delay response.');
        return r.delay>0;
      }catch(e){
        // Generic HTTP 503/504 (or an unreachable controller) is not a node verdict.
        if(e.probeFailed!==true)throw e;
        return false;
      }
    }
    async function healthyNow(){
      // Concurrent requests bound each pair to one timeout.
      const results=await Promise.all(targets.map(probe));
      return results.some(Boolean);
    }
    const guardPin = repairingSystem ? pins[Number(first)-1] : null;
    function readyToPromote(table){
      const group=table[guardPin];
      if(!region(b)||!leaf(table,b)||!table[k].all.includes(b)||!selector(group)||
          group.hidden!==true||group.name!==guardPin||group.now!==b||!group.all.includes(b))
        fail('Verified replacement no longer pinned in the leased slot.');
    }
    if(repairingSystem)readyToPromote(p);
    async function refresh(expected, expectedKey=initial){
      const currentCfg=await get('/configs'), last=(await get('/rules')).rules.at(-1), {proxies:current}=await get('/proxies');
      if(last?.type?.toLowerCase()!=='match'||routeKey(currentCfg,last.proxy,current,expected)!==expectedKey)
        fail('Main selection changed during probe.');
      return current;
    }
    const healthy=await healthyNow();
    let table=await refresh(a);
    if(cmd==='--main-health')return {healthy};
    if(healthy||a===b)return {node:a,changed:false};
    readyToPromote(table);
    // A fresh pair here protects unrelated browser traffic from a transient failure.
    const recovered=await healthyNow();
    table=await refresh(a);
    if(recovered)return {node:a,changed:false};
    readyToPromote(table);
    // Preserve the active nested selector whenever it offers the verified
    // route. If its shortlist is exhausted, the parent contains the full catalog.
    const targetGroup=table[initial].all.includes(b)?initial:k;
    const oldChoice=targetGroup===initial?a:initial;
    await setChecked(targetGroup,b,oldChoice);
    await refresh(b,targetGroup);
    return {node:b,changed:true};
  }
  if(!/^[123]$/.test(a))fail('Invalid isolation slot.');
  const pin=pins[Number(a)-1],group=p[pin],port=17870+Number(a);
  if(!selector(group))fail('Dedicated proxy slot is missing; refresh the Clash extension.');
  if(cfg.mode==='global' && [...seen].some(g=>pins.includes(g)||g==='DNS-BOOT-IP'))fail('Isolation groups cannot be the main global route.');
  if(cfg.ipv6!==false)fail('Clash IPv6 must be disabled for a pinned IPv4 route.');
  if(!leaf(p,name))fail('Main route is not an eligible standalone proxy node.');
  if(['--healthy','--healthy-shared','--healthy-us','--healthy-jp'].includes(cmd)){
    const country = cmd === '--healthy-us' || cmd === '--healthy-jp' ? cmd.slice(-2) : null;
    const allowed = n => Boolean(region(n)) && (!country || region(n) === country);
    const pool = group.all.filter(n=>allowed(n)&&leaf(p,n)&&p['DNS-OUT']?.all?.includes(n));
    const ranked = candidates(p, {all:pool});
    const favorites=p['常用线路']?.all || [];
    const recent=ranked.filter(n=>rank(p,n).tier===0).slice(0,4);
    const usual=favorites.filter(n=>pool.includes(n)).slice(0,3);
    const firstChoices=[...new Set([...recent,...usual])];
    // Rotate part of each bounded outage probe across the real subscription.
    // Even repeatedly failing favorites cannot lock recovery into yesterday's list.
    const rest=pool.filter(n=>!firstChoices.includes(n));
    const stride=Math.max(4,12-firstChoices.length);
    const batches=Math.max(1,Math.ceil(rest.length/stride));
    const offset=(Math.floor(Date.now()/180000)%batches)*stride;
    const rotating=rest.slice(offset,offset+stride);
    const list=[...new Set([...firstChoices,...rotating,...ranked])].slice(0,12);
    let index=0;const hits=[];
    async function probe(){
      while(index<list.length){
        const n=list[index++];
        try {
          const r=await get(gp(n)+'/delay?timeout=3500&url='+encodeURIComponent('https://www.google.com/generate_204'));
          if(Number.isFinite(r.delay)&&r.delay>0)hits.push({n,d:r.delay});
        } catch { /* one slow node cannot interrupt discovery */ }
      }
    }
    await Promise.all(Array.from({length:Math.min(list.length,2)},probe));
    // A worker started before the US-first upgrade still uses --healthy.
    // Keep its private recovery US-first and retain latency order for shared recovery.
    hits.sort((a,b)=>{
      if(cmd==='--healthy' && region(a.n)!==region(b.n))return region(a.n)==='us'?-1:1;
      return a.d-b.d;
    });
    return {candidates:hits.map(x=>x.n)};
  }
  if(cmd==='--routes')return {node:name,mode:cfg.mode,root,chain:[...seen],pinned:group.now,candidates:candidates(p,group),port,mixedPort:cfg['mixed-port']};
  if(!region(b))fail('The residential route requires a US or JP subscription node.');
  if(!leaf(p,b)||!group.all.includes(b)||!p['DNS-OUT']?.all?.includes(b))fail('Node cannot be pinned.');
  await setChecked(pin,b);return {pinned:b,port};
}
module.exports={run};
if(require.main===module)(async()=>{
  const result=await run(process.argv.slice(2),localController());process.stdout.write(JSON.stringify(result));
})().catch(e=>{const msg=e.code==='ENOENT'?'Configured controller is unavailable (ENOENT).':(e.code?'Clash controller unavailable ('+e.code+').':e.message);console.error(msg);process.exitCode=1;});