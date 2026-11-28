/*
 * LagScope demo mode. Loaded only when ui/index.html is opened straight from disk (file://).
 * Simulates a busy 16-core / 32 GB PC and speaks the same messages as the real service
 * (hello / point / view over a fake WebSocket, actions over a fake fetch), so the real UI runs unchanged.
 * Deterministic (seeded random) so README screenshots are reproducible.
 *
 * Optional URL fragment parameters, e.g. index.html#scene=table&theme=dark
 *   theme = light | dark
 *   scene = live (default) | rewind-driver | rewind-disk | table | kill
 */
(() => {
  'use strict';
  const HIST = 600, RAM = 32768, LIMIT = 40960, CORES = 16;
  const hash = window.__lagscopeHash || '';
  const param = k => (hash.match(new RegExp('[#&]' + k + '=([\\w-]+)')) || [])[1];
  const ix = T => ((T % HIST) + HIST) % HIST;
  const R = (v, d = 1) => Math.round(v * 10 ** d) / 10 ** d;
  let seed = 20261128;
  const rand = () => { seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const CRIT = 'Critical Windows process: ending it would crash or destabilize Windows';

  /* ---------- the simulated machine ---------- */
  const apps = [], procs = [];
  let pidSeq = 1200, tick = 0;
  function app(name, o = {}){ const a = {key:o.key || 'x:' + name.toLowerCase(), name, path:o.path || null, lock:o.lock || null, procs:[]}; apps.push(a); return a; }
  function proc(a, name, title, o = {}){
    pidSeq += 4 * (1 + Math.floor(rand() * 90));
    const p = {pid:o.pid ?? pidSeq, app:a, name, title, base:o.base ?? .1, noise:o.noise ?? .15, mem:o.mem ?? 80, mem0:o.mem ?? 80,
      leak:o.leak || 0, burst:o.burst || null, io:o.io || 0, hf:o.hf || 0, lock:o.lock || null, denied:!!o.denied,
      threads:o.threads || 8 + Math.floor(rand() * 40), prio:'Normal', suspended:false, killedAt:Infinity, nz:0,
      parent:a.procs[0] || null, hc:new Float32Array(HIST), hm:new Float32Array(HIST), hi:new Float32Array(HIST), hh:new Float32Array(HIST)};
    p.id = p.pid + ':133' + p.pid;
    a.procs.push(p); procs.push(p); return p;
  }
  const spike = {period:210, dur:14, phase:32}; // a browser tab spike lands right at "now" (ticks 598-611)
  let a;
  a = app('Google Chrome', {path:'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe'});
  proc(a, 'chrome.exe', 'Design system – Figma - Google Chrome', {base:1.2, noise:.8, mem:420, threads:52});
  proc(a, 'chrome.exe', 'GPU process', {base:1.4, noise:1, mem:610, burst:{...spike, cpu:9}});
  proc(a, 'chrome.exe', 'Renderer', {base:2, noise:1.5, mem:1150, leak:.9, burst:{...spike, cpu:64, hf:120, mem:300}});
  proc(a, 'chrome.exe', 'Renderer', {base:3, noise:1.2, mem:520});
  proc(a, 'chrome.exe', 'Renderer', {base:.3, noise:.3, mem:310});
  proc(a, 'chrome.exe', 'Renderer', {base:.4, noise:.4, mem:390});
  proc(a, 'chrome.exe', 'Renderer', {base:.1, mem:180});
  proc(a, 'chrome.exe', 'Extension', {base:.2, mem:140});
  proc(a, 'chrome.exe', 'Utility: Network Service', {base:.3, mem:95, io:.4});
  proc(a, 'chrome.exe', 'Utility: Audio Service', {base:.2, mem:40});
  proc(a, 'chrome.exe', 'Utility: Storage Service', {base:.05, mem:30});
  a = app('Node.js JavaScript Runtime', {key:'x:node.js', path:'C:\\Program Files\\nodejs\\node.exe'});
  proc(a, 'node.exe', 'vite.js --port 5173', {base:.8, noise:.5, mem:600, leak:2.2, burst:{period:45, dur:3, phase:0, cpu:12}});
  proc(a, 'node.exe', 'tsc.js --watch --noEmit', {base:.3, mem:600, burst:{period:45, dur:2, phase:1, cpu:6}});
  a = app('Visual Studio Code', {path:'C:\\Users\\dev\\AppData\\Local\\Programs\\Microsoft VS Code\\Code.exe'});
  proc(a, 'Code.exe', 'App.tsx - web-app - Visual Studio Code', {base:.8, mem:350});
  proc(a, 'Code.exe', 'Renderer', {base:1.4, noise:.8, mem:520});
  proc(a, 'Code.exe', 'Utility: Node Service', {base:.9, mem:780, burst:{period:300, dur:20, phase:40, cpu:14}});
  proc(a, 'Code.exe', 'GPU process', {base:.5, mem:250});
  proc(a, 'Code.exe', 'Utility: File Watcher', {base:.2, mem:150});
  proc(a, 'Code.exe', 'Crash reporter', {base:0, mem:12});
  a = app('Microsoft Teams', {path:'C:\\Program Files\\WindowsApps\\MSTeams\\ms-teams.exe'});
  proc(a, 'ms-teams.exe', 'Chat | Design sync | Microsoft Teams', {base:1, noise:.6, mem:380});
  proc(a, 'msedgewebview2.exe', 'Renderer', {base:.8, noise:.5, mem:420});
  proc(a, 'msedgewebview2.exe', 'GPU process', {base:.4, mem:260});
  proc(a, 'msedgewebview2.exe', 'Utility: Network Service', {base:.2, mem:120});
  a = app('Spotify', {path:'C:\\Users\\dev\\AppData\\Roaming\\Spotify\\Spotify.exe'});
  proc(a, 'Spotify.exe', 'Spotify Premium', {base:.6, mem:260}); proc(a, 'Spotify.exe', 'Renderer', {base:.8, noise:.4, mem:380}); proc(a, 'Spotify.exe', 'GPU process', {base:.3, mem:180});
  a = app('Discord', {path:'C:\\Users\\dev\\AppData\\Local\\Discord\\app-1.0.9\\Discord.exe'});
  proc(a, 'Discord.exe', '#general | Discord', {base:.4, mem:260}); proc(a, 'Discord.exe', 'Renderer', {base:.6, noise:.4, mem:380}); proc(a, 'Discord.exe', 'GPU process', {base:.3, mem:180});
  a = app('OneDrive', {path:'C:\\Program Files\\Microsoft OneDrive\\OneDrive.exe'});
  proc(a, 'OneDrive.exe', '', {base:.2, mem:110, burst:{period:240, dur:30, phase:100, cpu:3, io:6}});
  a = app('Windows Explorer', {path:'C:\\Windows\\explorer.exe'});
  proc(a, 'explorer.exe', 'Downloads', {base:.6, noise:.4, mem:210});
  a = app('Microsoft Windows Search Indexer', {path:'C:\\Windows\\System32\\SearchIndexer.exe'});
  proc(a, 'SearchIndexer.exe', '', {base:.1, mem:80, burst:{period:260, dur:25, phase:120, cpu:9, io:38, hf:2600}});
  a = app('Antimalware Service Executable', {path:'C:\\ProgramData\\Microsoft\\Windows Defender\\Platform\\MsMpEng.exe'});
  proc(a, 'MsMpEng.exe', '', {base:.4, mem:310, denied:true, burst:{period:330, dur:35, phase:10, cpu:11, io:22, hf:400}});
  a = app('Desktop Window Manager', {path:'C:\\Windows\\System32\\dwm.exe'});
  proc(a, 'dwm.exe', '', {base:1.2, noise:.5, mem:180, lock:CRIT, burst:{...spike, cpu:4}});
  a = app('Service Host (Windows services)', {key:'svc', lock:'Windows services: stop them from the Services app instead'});
  const svcLock = 'Hosts Windows services: stop the service from the Services app instead';
  for (const [t, m, b] of [['Windows Update', 60, .1], ['Windows Audio', 30, .3], ['Network List Service', 25, .1], ['Diagnostic Policy Service', 40, .2],
    ['Windows Push Notifications System Service', 35, .1], ['Background Tasks Infrastructure Service, DCOM Server Process Launcher +2 more', 30, .1],
    ['Windows Event Log', 28, .1], ['DHCP Client', 12, .05]]) proc(a, 'svchost.exe', t, {base:b, mem:m, lock:svcLock});
  a = app('Windows system', {key:'sys', lock:CRIT});
  proc(a, 'System', '', {pid:4, base:.4, mem:8, lock:CRIT}); proc(a, 'Memory Compression', '', {base:.2, mem:400, lock:CRIT});
  proc(a, 'csrss.exe', '', {base:.2, mem:6, lock:CRIT}); proc(a, 'lsass.exe', 'CNG Key Isolation, Security Accounts Manager', {base:.1, mem:28, lock:CRIT});
  proc(a, 'services.exe', '', {base:.1, mem:12, lock:CRIT}); proc(a, 'wininit.exe', '', {base:0, mem:5, lock:CRIT}); proc(a, 'Registry', '', {base:0, mem:70, lock:CRIT});
  for (const p of a.procs) p.parent = null;
  a = app('LagScope', {path:'C:\\Program Files\\LagScope\\LagScope.exe'});
  proc(a, 'LagScope.exe', '', {base:.15, mem:40, lock:'This is LagScope itself'});
  a = app('LagScope.Tray', {path:'C:\\Program Files\\LagScope\\tray\\LagScope.Tray.exe'});
  proc(a, 'LagScope.Tray.exe', '', {base:0, mem:24});

  const sys = {cpu:new Float32Array(HIST), dpc:new Float32Array(HIST), dpcMax:new Float32Array(HIST), hf:new Float32Array(HIST), io:new Float32Array(HIST), mem:new Float32Array(HIST)};
  const PRIO = {Low:.55, 'Below normal':.8, Normal:1, 'Above normal':1.05, High:1.1};
  const events = [];
  let diskRun = 0;
  const alive = (p, t) => t < p.killedAt;
  const oldest = () => Math.max(1, tick - HIST + 1);

  function advance(){
    tick++; const T = tick, i = ix(T);
    let sum = 0, hf = 0, io = 0, mem = 2600;
    for (const p of procs){
      if (T >= p.killedAt) continue;
      p.nz = p.nz * .6 + (rand() - .5) * .8;
      let cpu = p.base + p.nz * p.noise * 2, pio = p.io * (.6 + rand() * .8), f = p.hf * (.5 + rand()), madd = 0;
      const b = p.burst;
      if (b){ const ph = (T + b.phase) % b.period;
        if (ph < b.dur){ const k = Math.sqrt(Math.sin(Math.PI * (ph + .5) / b.dur)) * (.9 + rand() * .2);
          cpu += (b.cpu || 0) * k; pio += (b.io || 0) * k; f += (b.hf || 0) * k; madd = (b.mem || 0) * k; } }
      p.mem = Math.max(p.mem0 * .6, p.mem + p.leak * (.4 + rand() * 1.2) + (rand() - .5) * p.mem0 * .004);
      if (p.suspended){ cpu = 0; pio = 0; f = 0; }
      cpu = Math.max(0, cpu * PRIO[p.prio]);
      p.hc[i] = cpu; p.hm[i] = p.mem + madd; p.hi[i] = pio; p.hh[i] = f;
      sum += cpu; hf += f; io += pio; mem += p.mem + madd;
    }
    let dpc = .15 + rand() * .3, dpcMax = dpc * 3 + rand() * 3;
    if ((T + 60) % 170 < 7){ dpc += 3.2 + rand() * 2.2; dpcMax = 28 + rand() * 12; } // GPU driver misbehaving
    hf += rand() * 25;
    sys.cpu[i] = Math.min(100, sum + dpc); sys.dpc[i] = dpc; sys.dpcMax[i] = dpcMax; sys.hf[i] = hf; sys.io[i] = io; sys.mem[i] = mem;
    detect(T);
    while (events.length && events[0].end < oldest()) events.shift();
  }

  function detect(T){
    const i = ix(T);
    diskRun = sys.hf[i] > 2000 ? diskRun + 1 : 0;
    let cause = null, v = 0;
    if (sys.cpu[i] > 90){ cause = 'cpu'; v = sys.cpu[i]; }
    else if (sys.dpc[i] > 3 || sys.dpcMax[i] > 25){ cause = 'dpc'; v = sys.dpcMax[i]; }
    else if (diskRun >= 3){ cause = 'disk'; v = sys.hf[i]; }
    if (!cause) return;
    let e = null;
    for (let k = events.length - 1; k >= 0 && events[k].end >= T - 6; k--) if (events[k].cause === cause){ e = events[k]; break; }
    if (!e){ e = {start:T, end:T, cause, peak:0, peakTick:T, culprit:''}; events.push(e); }
    e.end = T;
    if (v > e.peak){ e.peak = R(v); e.peakTick = T; e.culprit = culprit(T, cause); }
  }
  function culprit(T, cause){
    if (cause === 'dpc') return 'a device driver';
    const arr = cause === 'disk' ? 'hh' : 'hc';
    let best = null, bv = -1;
    for (const a of apps){
      let s = 0, tp = null, tv = -1;
      for (const p of a.procs){ if (!alive(p, T)) continue; const v = p[arr][ix(T)]; s += v; if (v > tv){ tv = v; tp = p; } }
      if (s > bv){ bv = s; best = {a, tp}; }
    }
    return best.a.name + (best.a.procs.length > 1 && best.tp.title ? ' · ' + best.tp.title : '');
  }

  /* ---------- messages (same shapes as src/LagScope.Service/Views.cs) ---------- */
  const avg = (arr, t, n) => { let s = 0, c = 0; for (let k = 0; k < n; k++){ const tt = t - k; if (tt < oldest()) break; s += arr[ix(tt)]; c++; } return c ? s / c : 0; };
  const MB = mb => Math.abs(mb) >= 1024 ? (mb / 1024).toFixed(1) + ' GB' : Math.round(mb) + ' MB';
  const Pct = v => v < 10 ? v.toFixed(1) + '%' : Math.round(v) + '%';
  const short = (s, n) => s.length > n ? s.slice(0, n - 1) + '…' : s;
  const desc = p => p.title ? `“${short(p.title, 60)}”` : `${p.name} (PID ${p.pid})`;

  function hello(){
    const o = oldest(), n = tick - o + 1, s = {start:o, cpu:[], mem:[], hf:[], dpc:[], dpcMax:[]};
    for (let T = o; T <= tick; T++){ const i = ix(T); s.cpu.push(R(sys.cpu[i])); s.mem.push(Math.round(sys.mem[i])); s.hf.push(Math.round(sys.hf[i])); s.dpc.push(R(sys.dpc[i], 2)); s.dpcMax.push(R(sys.dpcMax[i])); }
    return {type:'hello', tick, oldest:o, info:{cores:CORES, memTotal:RAM, commitLimit:LIMIT, elevated:true, interactive:false, port:47800}, series:s, events:events.map(e => ({...e}))};
  }
  function point(){
    const i = ix(tick);
    return {type:'point', tick, oldest:oldest(), tray:true, cpu:R(sys.cpu[i]), mem:Math.round(sys.mem[i]), hf:Math.round(sys.hf[i]), dpc:R(sys.dpc[i], 2), dpcMax:R(sys.dpcMax[i]), events:events.map(e => ({...e}))};
  }
  function view(t, live, requested){
    t = Math.max(oldest(), Math.min(tick, t));
    const i = ix(t), back = Math.max(t - 300, oldest()), groups = [], sus = [];
    for (const a of apps){
      const ps = a.procs.filter(p => alive(p, t));
      if (!ps.length) continue;
      const g = {key:a.key, name:a.name, path:a.path, lockReason:a.lock, cpu:0, mem:0, grow:0, io:0, hf:0, procs:[]};
      let c5 = 0, h5 = 0, top = null, topV = -1, topG = null, topGV = -1e9;
      for (const p of ps){
        const cpu = avg(p.hc, t, 2), grow = back < t && alive(p, back) ? p.hm[i] - p.hm[ix(back)] : 0;
        let trend = [], mx = 0;
        for (let T = t - 59; T <= t; T++){ const v = T >= oldest() ? R(p.hc[ix(T)]) : 0; trend.push(v); mx = Math.max(mx, v); }
        g.procs.push({id:p.id, pid:p.pid, name:p.name, title:p.title, parentId:p.parent && alive(p.parent, t) ? p.parent.id : null,
          cpu:R(cpu), mem:R(p.hm[i]), grow:R(grow), io:R(avg(p.hi, t, 2), 2), hf:Math.round(avg(p.hh, t, 2)), threads:p.threads,
          prio:p.prio, suspended:p.suspended, lockReason:p.lock, trend:mx ? trend : null});
        g.cpu += cpu; g.mem += p.hm[i]; g.grow += grow; g.io += avg(p.hi, t, 2); g.hf += avg(p.hh, t, 2);
        c5 += avg(p.hc, t, 5); h5 += avg(p.hh, t, 5);
        if (cpu > topV){ topV = cpu; top = p; } if (grow > topGV){ topGV = grow; topG = p; }
      }
      if (a.key === 'sys'){
        const tr = []; for (let T = t - 59; T <= t; T++) tr.push(T >= oldest() ? R(sys.dpc[ix(T)], 2) : 0);
        const d = avg(sys.dpc, t, 2);
        g.procs.push({id:'interrupts', pid:0, name:'System interrupts', title:'Device drivers: DPCs and hardware interrupts', parentId:null, cpu:R(d), mem:0, grow:0, io:0, hf:0, threads:0, prio:'', suspended:false, lockReason:'Not a process: time spent in device drivers', trend:tr});
        g.cpu += d;
      }
      const score = c5 + Math.max(0, g.grow) / 50 + h5 / 50 + g.io / 5, why = [];
      if (c5 >= 4) why.push(`Using ${Pct(g.cpu)} of total CPU` + (ps.length > 1 ? `, mostly ${desc(top)}` : ''));
      if (g.grow > 250) why.push(`Memory grew +${MB(g.grow)} in the last 5 min` + (ps.length > 1 ? ` (${desc(topG)})` : '') + ': possible leak');
      if (h5 > 300) why.push(`${Math.round(h5)} hard page faults/s: waiting on disk, which stalls other apps`);
      if (g.io > 20) why.push(`Disk/file I/O at ${Math.round(g.io)} MB/s`);
      if (score >= 6 && why.length) sus.push({kind:'app', key:a.key, title:a.name + (ps.length > 1 ? ` (${ps.length} processes)` : ''), why, score:R(score), lockReason:a.lock});
      for (const k of ['cpu', 'mem', 'grow', 'hf']) g[k] = R(g[k], k === 'hf' ? 0 : 1);
      g.io = R(g.io, 2);
      groups.push(g);
    }
    const d5 = avg(sys.dpc, t, 5), dm5 = avg(sys.dpcMax, t, 5);
    if (d5 > 1 || dm5 > 12) sus.push({kind:'driver', key:null, title:'Device drivers (interrupts and DPCs)', score:R(Math.max(d5 * 18, dm5 * 1.5)), lockReason:null,
      why:[`${d5.toFixed(1)}% of all CPU time is spent in drivers, up to ${Math.round(dm5)}% of one core`, 'This causes stutter, mouse lag and audio crackle even when CPU looks low. Usual suspects: GPU, network, audio or storage drivers']});
    sus.sort((x, y) => y.score - x.score);
    const inUse = sys.mem[i], mod = 450, standby = (RAM - inUse - mod) * .72;
    return {type:'view', tick:t, live, requested:requested ?? null, time:new Date(Date.now() - (tick - t) * 1000).toISOString(),
      sys:{cpu:R(avg(sys.cpu, t, 2)), dpc:R(sys.dpc[i], 2), dpcMax:R(sys.dpcMax[i]), hf:Math.round(sys.hf[i]), io:R(sys.io[i]),
        memTotal:RAM, inUse:Math.round(inUse), modified:mod, standby:Math.round(standby), free:Math.round(RAM - inUse - mod - standby),
        commit:Math.round(inUse * 1.18 + 1800), commitLimit:LIMIT, pagedPool:870, nonPagedPool:410, procCount:procs.filter(p => alive(p, t)).length},
      groups, suspects:sus.slice(0, 5)};
  }

  /* ---------- actions (same rules and messages as src/LagScope.Service/Actions.cs) ---------- */
  function act(req){
    let targets, label, group = null;
    if (req.group){
      group = apps.find(a => a.key === req.group);
      if (!group) return {ok:false, message:'That app is no longer running.'};
      targets = group.procs.filter(p => alive(p, tick)); label = group.name;
    } else {
      const p = procs.find(p => p.id === req.id && alive(p, tick));
      if (!p) return {ok:false, message:req.id === 'interrupts' ? 'System interrupts is not a process.' : 'That process has already exited.'};
      targets = [p]; label = p.title ? `${p.name} (${short(p.title, 40)})` : p.name;
      if (req.action === 'killChildren'){ const st = [p]; while (st.length){ const c = st.pop(); for (const q of procs) if (q.parent === c && alive(q, tick)){ targets.push(q); st.push(q); } } }
    }
    if (['kill', 'killChildren', 'suspend', 'priority'].includes(req.action)){
      if (group && group.lock) return {ok:false, message:`${label}: ${group.lock}`};
      const l = targets.find(p => p.lock); if (l) return {ok:false, message:`${l.name}: ${l.lock}`};
    }
    const what = targets.length > 1 ? `${label} (${targets.length} processes)` : label;
    const denied = targets.filter(p => p.denied).length;
    const fail = (verb) => ({ok:targets.length > denied, message:`${verb} ${targets.length - denied} of ${targets.length} processes in ${label}. ${denied} failed: access denied.`});
    switch (req.action){
      case 'kill': case 'killChildren': {
        let freed = 0; for (const p of targets) if (!p.denied){ freed += p.hm[ix(tick)]; p.killedAt = tick; }
        return denied ? fail('Killed') : {ok:true, message:`Killed ${what}, freed about ${MB(freed)}.`};
      }
      case 'suspend': case 'resume':
        for (const p of targets) if (!p.denied) p.suspended = req.action === 'suspend';
        return denied ? fail(req.action === 'suspend' ? 'Suspended' : 'Resumed') : {ok:true, message:`${req.action === 'suspend' ? 'Suspended' : 'Resumed'} ${what}.`};
      case 'priority':
        for (const p of targets) if (!p.denied) p.prio = req.value;
        return denied ? fail(`Set priority to ${req.value} for`) : {ok:true, message:`Set priority to ${req.value} for ${what}.`};
      case 'locate': return {ok:true, message:'Demo: would open the file in File Explorer.', path:(group || targets[0].app).path, opened:true};
      default: return {ok:false, message:'Unknown action.'};
    }
  }

  /* ---------- fake transport ---------- */
  for (let k = 0; k < HIST; k++) advance();
  const sockets = new Set();
  class DemoSocket {
    constructor(){ this.readyState = 0; this.viewT = null; sockets.add(this);
      setTimeout(() => { this.readyState = 1; this.onopen && this.onopen(); this.emit(hello()); this.emit(view(tick, true)); }, 30); }
    emit(o){ const data = JSON.stringify(o); setTimeout(() => this.onmessage && this.onmessage({data}), 0); }
    send(s){ const m = JSON.parse(s);
      if (m.type === 'view'){ this.viewT = m.t; this.emit(view(m.t, false, m.t)); }
      else if (m.type === 'live'){ this.viewT = null; this.emit(view(tick, true)); } }
    close(){ sockets.delete(this); }
  }
  window.WebSocket = DemoSocket;
  const realFetch = window.fetch.bind(window);
  window.fetch = async (url, opts = {}) => {
    const u = String(url);
    if (u.includes('/api/health')) return new Response('{"ok":true}', {status:200});
    if (u.includes('/api/action')) return new Response(JSON.stringify(act(JSON.parse(opts.body))), {status:200, headers:{'Content-Type':'application/json'}});
    return realFetch(url, opts);
  };
  setInterval(() => {
    advance();
    for (const s of sockets){ s.emit(point()); if (s.viewT == null) s.emit(view(tick, true)); }
  }, 1000);

  /* ---------- screenshot scenes ---------- */
  window.__lagscopeDemoScene = () => {
    const th = param('theme');
    if (th === 'dark' || th === 'light'){ theme = th; applyTheme(); drawTimeline(); renderMeters(); }
    const scene = param('scene');
    const rewindTo = cause => { const e = [...events].reverse().find(e => e.cause === cause); if (e) setView(e.peakTick); };
    if (scene === 'rewind-driver') setTimeout(() => rewindTo('dpc'), 400);
    if (scene === 'rewind-disk') setTimeout(() => rewindTo('disk'), 400);
    if (scene === 'table' || scene === 'kill'){
      setTimeout(() => {
        state.expanded.add('x:google chrome'); state.expanded.add('x:node.js'); renderTable();
        // headless screenshots don't render after scrolling, so bring the table to the top instead
        for (const el of document.querySelectorAll('.meters, .timeline, .grid, .banner')) el.style.display = 'none';
        if (scene === 'table'){
          const btn = document.querySelector('tr[data-key="g|x:google chrome"] [data-cmd="menu"]');
          const r = btn.getBoundingClientRect(); openMenu('g|x:google chrome', r.right - 240, r.bottom + 4);
        } else askKill('g|x:node.js', false);
      }, 400);
    }
  };
})();
