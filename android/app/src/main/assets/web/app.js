/* GridDeck 平板版：主控列＋設定＋排程邏輯（這整包可以熱更新，不用重裝 App）
 * 原生那邊用 GDN.xxx() 呼叫；原生通知用 window.onNative(type, data)。
 * 注意：這裡不能用 alert / confirm / <select>（懸浮視窗裡會出錯），一律用自己畫的。 */
'use strict';

// ============================================================ 原生橋（在電腦瀏覽器打開時用假的，方便測試畫面）
// 原生物件不能直接改它的方法，所以包一層：每個方法都轉呼叫原生；沒有原生（在電腦瀏覽器打開）就用假的
const METHODS = ['info','memory','perms','layout','focus','mini','expand','bar','lock','autoplay','engine','windowOpts','zoom','open','close','navigate','reload','back','label','count','mute',
  'cellInfo','evalIn','deleteAccountData','run','stop','stopAll','pause','minGap','tapOnce','markers','hideMarkers','progress','running',
  'toast','log','logs','save','load','exportFile','importFile','openSettings','autoStart','openUrl','checkUpdate','applyUpdate','installApk','reloadUi','exit'];
const FAKE = {
  info: () => JSON.stringify({ version: 'dev', shell: 0, web: 'dev', multiProfile: true, webview: 'browser', android: '-', model: 'PC' }),
  memory: () => JSON.stringify({ totalMB: 12000, availMB: 6000, low: false, live: 0 }),
  perms: () => JSON.stringify({ overlay: true, notify: true, battery: false, autoStart: false }),
  cellInfo: () => '[]', logs: () => '', exportFile: () => '下載/test.json', deleteAccountData: () => true,
  load: (k) => localStorage.getItem('gd_' + k) || '', save: (k, v) => localStorage.setItem('gd_' + k, v),
};
const N = {};
METHODS.forEach(k => {
  N[k] = (...args) => {
    try {
      if (window.GDN && typeof window.GDN[k] === 'function') return window.GDN[k](...args);
      if (!window.GDN && FAKE[k]) return FAKE[k](...args);
    } catch (e) { console.error('GDN.' + k + ' 失敗：' + e.message); }
    return undefined;
  };
});
const INFO = (() => { try { return JSON.parse(N.info()); } catch (e) { return {}; } })();

// ============================================================ 設定（存在 App 裡）
const DEF = {
  v: 1,
  layout: { cols: 2, rows: 2, gap: 2 },
  accounts: [],
  url: '', urls: [],
  desktop: true, muted: false,
  engine: 'gecko',     // 網頁核心：gecko＝Firefox（Google 可以登入）、webview＝Android 內建
  steps: [{ name: '連點', mode: 'repeat', dx: 160, dy: 160, dx2: 160, dy2: 300, count: 300, interval: 0.08, hold: 1, pre: 0, post: 0, enabled: true }],
  mode: 'turn',        // turn＝一格一輪、deal＝發牌、all＝同時
  rounds: 1,           // 每個帳號每次輪到跑幾輪
  roundGap: 0,         // 輪跟輪之間等幾秒
  cycles: 10,          // 全部帳號要輪幾圈（0＝一直跑）
  switchGap: 5,        // 換下一個帳號前等幾秒
  shuffle: true,       // 每圈隨機順序
  autoRotate: true,    // 跑完這一批自動換下一批
  batch: 0,
  memSave: false,      // 只載入正在點和下一個帳號
  settle: 3,           // 網頁載入好之後再等幾秒才開始點
  minGap: 0,           // 全場最小間隔（秒）
  refreshTaps: 2000,   // 每格點滿幾下，下次輪到它、開始點之前先重新整理（0＝不要）
  openGap: 5,          // 一鍵載入：每隔幾秒開一格
  autoPlay: true,      // 網頁裡的影片、聲音可以自己播放
  autoOpen: false,     // 打開 App 就自動一格一格載入
  jitter: 0,           // 隨機偏移（dp）
  hourCap: 0,          // 每個帳號每小時上限（0＝不限）
  keepScreen: true,
  topPad: null,        // 主控列再往下移多少 dp（null＝自動：新版 App 自己會避開狀態列和下面的按鍵列）
  autoUpdate: true,    // 有新版就自動更新介面（沒在跑的時候）
  lockGrid: true,      // 跑的時候鎖住格子（手碰到不會干擾）
  autoResume: true,    // 打開 App 時，上次在跑就自動接著跑
  autoStart: false,    // 開機自動啟動
  schedule: { on: false, start: '', stop: '' },
  wasRunning: false,
  zooms: {},           // 每一格網頁的縮放（格子編號 → 0.8 之類），像瀏覽器的 80%、125%
};
const SHELL = +INFO.shell || 0;   // 外殼代號：舊外殼沒有的功能要避開
let S = load();

function load() {
  let s = {};
  try { s = JSON.parse(N.load('state') || '{}'); } catch (e) { s = {}; }
  s = Object.assign(JSON.parse(JSON.stringify(DEF)), s);
  s.layout = Object.assign({}, DEF.layout, s.layout || {});
  // V1.1.6：每格都有自己的 Firefox 了，預設幾格同時開著（以前預設省記憶體，只開兩格）
  if ((s.v || 1) < 2) { s.v = 2; s.memSave = false; }
  if (!s.zooms || typeof s.zooms !== 'object') s.zooms = {};
  s.schedule = Object.assign({}, DEF.schedule, s.schedule || {});
  if (!Array.isArray(s.accounts) || !s.accounts.length) s.accounts = [1, 2, 3, 4].map(i => newAccount(i));
  if (!Array.isArray(s.steps) || !s.steps.length) s.steps = JSON.parse(JSON.stringify(DEF.steps));
  if (!Array.isArray(s.urls)) s.urls = [];
  s.accounts.forEach(a => { a.count = a.count || 0; if (a.on === undefined) a.on = true; a.hour = a.hour || { h: '', n: 0 }; });
  return s;
}
let saveTimer = 0;
function save() { clearTimeout(saveTimer); saveTimer = setTimeout(() => N.save('state', JSON.stringify(S)), 300); }
function saveNow() { clearTimeout(saveTimer); N.save('state', JSON.stringify(S)); }

function pad3(n) { return String(n).padStart(3, '0'); }
function newAccount(i) { const id = pad3(i); return { id, label: id, profile: 'acc' + id, count: 0, on: true, url: '', hour: { h: '', n: 0 } }; }

// ============================================================ 小工具
const $ = (s) => document.querySelector(s);
const esc = (s) => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const per = () => Math.max(1, S.layout.cols * S.layout.rows);
const batches = () => Math.max(1, Math.ceil(S.accounts.length / per()));
const accOfBatch = (b) => S.accounts.slice(b * per(), b * per() + per());
const slotOf = (acc) => S.accounts.indexOf(acc) % per();
const batchOf = (acc) => Math.floor(S.accounts.indexOf(acc) / per());
const urlOf = (acc) => (acc && acc.url) || S.url;
function fmtSec(sec) {
  if (sec == null || sec < 0 || !isFinite(sec)) return '—';
  sec = Math.round(sec);
  const h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
  return h ? `${h} 小時 ${m} 分` : m ? `${m} 分 ${s} 秒` : `${s} 秒`;
}
function toast(t) {
  if (panelOpen) { const el = $('#toast'); el.textContent = t; el.classList.add('show'); clearTimeout(el._t); el._t = setTimeout(() => el.classList.remove('show'), 2600); }
  else N.toast(t);
}
function log(t) { try { N.log(t); } catch (e) {} }

// 詢問視窗、設定都關了才把主控列縮回一條；晚一點點縮，連續跳兩個視窗時才不會閃
let collapseT = 0;
function collapseSoon() {
  clearTimeout(collapseT);
  collapseT = setTimeout(() => { if (!panelOpen && !$('#modal').classList.contains('show')) N.expand(false); }, 150);
}

// 自己畫的對話框（不能用 alert/confirm）
function ask(text, buttons) {
  return new Promise(res => {
    $('#mText').textContent = text;
    const box = $('#mBtns'); box.innerHTML = '';
    buttons.forEach(([label, val, cls]) => {
      const b = document.createElement('button'); b.textContent = label; if (cls) b.className = cls;
      b.onclick = () => { $('#modal').classList.remove('show'); collapseSoon(); res(val); };
      box.appendChild(b);
    });
    clearTimeout(collapseT);
    N.expand(true);
    $('#modal').classList.add('show');
  });
}
const confirmBox = (t, yes = '好', no = '取消') => ask(t, [[no, false], [yes, true, 'primary']]);

// ============================================================ 原生事件
const waiters = [];   // { type, test, resolve }
function waitFor(type, test, timeoutMs) {
  return new Promise(res => {
    const w = { type, test, resolve: res };
    waiters.push(w);
    if (timeoutMs) setTimeout(() => { const i = waiters.indexOf(w); if (i >= 0) { waiters.splice(i, 1); res(null); } }, timeoutMs);
  });
}
const ready = {};      // slot → 網頁載入好了
let lastProgress = 0;

window.onNative = function (type, d) {
  for (let i = waiters.length - 1; i >= 0; i--) {
    const w = waiters[i];
    if (w.type === type && (!w.test || w.test(d))) { waiters.splice(i, 1); w.resolve(d); }
  }
  switch (type) {
    case 'page': ready[d.slot] = !!d.ok; break;
    case 'crash': ready[d.slot] = false; log(`第 ${d.slot + 1} 格網頁當掉，已重建`); break;
    case 'round': if (cur) { cur.round = d.round; updateProgress(true); } break;
    case 'step': if (cur) { cur.step = stepMap[d.step] === undefined ? d.step : stepMap[d.step]; updateProgress(false); } break;
    case 'marker': onMarker(d); break;
    case 'cmd': onCmd(d.cmd); break;
    case 'lowmem': onLowMem(d.level >= 15); break;
    case 'gaveup': ready[d.slot] = false; delete live[d.slot]; toast(`第 ${d.slot + 1} 格一直被系統關掉，先停下來`); break;
    case 'update': onUpdateInfo(d); break;
    case 'updated': toast(d.msg); break;
    case 'apkprog': { const el = $('#uOut'); if (el) el.textContent = `下載新版 App 中… ${d.pct}%`; else if (d.pct % 20 === 0) N.progress(`下載新版 App ${d.pct}%`); break; }
    case 'apk': { const el = $('#uOut'); if (el) el.textContent = d.msg; toast(d.msg); break; }
    case 'import': doImport(d.text); break;
    case 'eval': if (evalCb[d.id]) { evalCb[d.id](d.result); delete evalCb[d.id]; } break;
    case 'mini': break;
    case 'back': if ($('#modal').classList.contains('show')) { $('#mBtns button') && $('#mBtns button').click(); } else closePanel(); break;
    case 'cellmenu':
      if (running && !paused && S.lockGrid) { if (Date.now() - lockTip > 2500) { lockTip = Date.now(); toast('🔒 鎖住中，要操作先按「⏸ 暫停」'); } }
      else cellMenu(d.slot);
      break;
    case 'noback': toast('這格沒有上一頁了'); break;
    case 'ime': document.documentElement.style.setProperty('--ime', (d.h || 0) + 'px'); if (d.h && document.activeElement && document.activeElement.scrollIntoView) setTimeout(() => document.activeElement.scrollIntoView({ block: 'center' }), 60); break;
    case 'unfocus': focused = -1; $('#bUnfocus').style.display = 'none'; break;
    case 'exitAsk': exitAsk(); break;
  }
};
const evalCb = {};
let lockTip = 0;

/** 點格子左上角編號：這一格的選單 */
let focused = -1;
async function cellMenu(slot) {
  const a = accOfBatch(S.batch)[slot];
  const name = a ? a.label : `第 ${slot + 1} 格`;
  const isLive = live[slot] !== undefined;
  const opts = [['取消', '']];
  if (!isLive && a) opts.push(['開啟', 'open']);
  if (isLive && SHELL >= 14) opts.push(['← 上一頁', 'back', 'primary']);
  opts.push([`🔍 縮放（${Math.round((+(S.zooms[slot] || 1)) * 100)}%）`, 'zoom']);
  if (isLive) opts.push([focused === slot ? '⤡ 還原' : '⤢ 放大', 'focus'], ['⟳ 重新整理', 'reload'], ['🔇 靜音／取消', 'mute'], ['✕ 關閉這格', 'close', 'danger']);
  const r = await ask(`${name}`, opts);
  if (r === 'open') openAcc(a);
  if (r === 'zoom') zoomMenu(slot);
  if (r === 'focus') { focused = focused === slot ? -1 : slot; N.focus(focused); $('#bUnfocus').style.display = focused >= 0 ? '' : 'none'; }
  if (r === 'back') N.back(slot);
  if (r === 'reload') reloadCell(slot);
  if (r === 'mute') { cellMuted[slot] = !cellMuted[slot]; N.mute(slot, !!cellMuted[slot]); toast(cellMuted[slot] ? '已靜音' : '已取消靜音'); }
  if (r === 'close') { if (running && cur && slotOf(cur.a) === slot) { toast('這格正在點，先停止'); return; } closeSlot(slot); }
}
const cellMuted = {};

/** 縮放：像瀏覽器那樣選幾 %，每一格自己記住；可以一直選，按「完成」才關 */
const ZOOM_STEPS = [50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200];
async function zoomMenu(slot) {
  for (;;) {
    const cur = Math.round((+(S.zooms[slot] || 1)) * 100);
    const btns = ZOOM_STEPS.map(z => [`${z === cur ? '✔ ' : ''}${z}%`, z, z === cur ? 'on' : '']);
    btns.push(['全部格子都用這個', 'all']);
    btns.push(['完成', 'done', 'primary']);
    const r = await ask(`第 ${slot + 1} 格的縮放（現在 ${cur}%）`, btns);
    if (!r || r === 'done') return;
    if (r === 'all') { for (let i = 0; i < per(); i++) { S.zooms[i] = cur / 100; N.zoom(i, cur / 100); } save(); toast(`全部格子都是 ${cur}%`); continue; }
    S.zooms[slot] = r / 100; save();
    N.zoom(slot, r / 100);
  }
}

/** 一直按返回到最後：問要縮成迷你浮窗，還是結束 GridDeck */
let exitAsking = false;
async function exitAsk() {
  if (exitAsking) return;
  exitAsking = true;
  const r = await ask(running ? '要離開嗎？（自動點擊正在跑）' : '要離開嗎？', [['取消', ''], ['➖ 縮成迷你浮窗（照樣在跑）', 'mini', 'primary'], ['結束 GridDeck', 'exit', 'danger']]);
  exitAsking = false;
  if (r === 'mini') N.mini(true);
  if (r === 'exit') { if (running) await stop(); saveNow(); N.exit(); }
}

function onCmd(c) {
  if (c === 'start') { if (!running) start(); }
  else if (c === 'pause') { if (running) togglePause(); }
  else if (c === 'stop') { if (running) stop(); }
  else if (c === 'test') { openPanel('test'); }
  else if (c === 'boot') { if (S.autoResume && S.wasRunning) setTimeout(start, 8000); }
}

// ============================================================ 版面、格子
function applyZooms() { for (let i = 0; i < per(); i++) N.zoom(i, +(S.zooms[i] || 1)); }

const MAX_CELLS = 12;
function fixLayout(keep) {   // 一次最多 12 格：超過就把另一邊縮小
  const l = S.layout, other = keep === 'cols' ? 'rows' : 'cols';
  if (l.cols * l.rows > MAX_CELLS) { l[other] = Math.floor(MAX_CELLS / l[keep]); toast(`一次最多 ${MAX_CELLS} 格，改成橫 ${l.cols} × 直 ${l.rows}`); }
}
function applyLayout(open) {   // open：要不要把沒開的格子也打開（沒指定＝本來就有開著的才補開）
  if (open === undefined) open = Object.keys(live).length > 0;
  fixLayout(S.layout.cols > S.layout.rows ? 'cols' : 'rows');
  const n = per(); Object.keys(live).forEach(k => { if (+k >= n || (accOfBatch(S.batch)[+k] || {}).id !== live[k]) closeSlot(+k); });
  N.layout(S.layout.cols, S.layout.rows, S.layout.gap);
  applyZooms();
  if (S.batch >= batches()) S.batch = 0;
  showBatch(S.batch, open && !S.memSave);
}

/** 把第 b 批帳號擺到格子上；openAll＝全部打開（手動看、登入用），不然只標編號 */
function showBatch(b, openAll) {
  S.batch = b; save();
  const list = accOfBatch(b);
  loadRun++; loading = false;
  for (let i = 0; i < per(); i++) {
    const a = list[i];
    N.label(i, a ? a.label : '');
    N.count(i, a ? a.count % 100000 : 0);
    if (!a) closeSlot(i); else if (live[i] !== undefined && live[i] !== a.id) closeSlot(i);   // 這一批沒有這麼多帳號：真的關掉，下次輪回來才會重開
  }
  $('#batchChip').textContent = `第 ${b + 1} 批／共 ${batches()} 批`;
  refreshLoad();
  if (openAll) loadAll();
}

/** ⚡ 一鍵載入：一格一格開，每隔 S.openGap 秒開一格（同時全開會卡、也會吃光記憶體） */
let loadRun = 0, loading = false;
const notOpen = () => accOfBatch(S.batch).filter(a => a.on && urlOf(a) && live[slotOf(a)] !== a.id);
function refreshLoad() {
  const el = $('#bLoad'); if (!el) return;
  const n = notOpen().length;
  el.style.display = n || loading ? '' : 'none';
  el.classList.toggle('primary', !loading); el.classList.toggle('on', loading);
  el.textContent = loading ? `⏳ 載入中，還有 ${n} 格（按一下停）` : `⚡ 一鍵載入（${n} 格）`;
}
async function loadAll() {
  const my = ++loadRun;
  loading = true;
  while (my === loadRun) {
    const a = notOpen()[0];
    if (!a) break;
    openAcc(a);
    refreshLoad();
    if (!notOpen().length) break;
    await new Promise(r => setTimeout(r, Math.max(0.7, +S.openGap || 0) * 1000));
  }
  if (my === loadRun) { loading = false; refreshLoad(); }
}

const live = {};   // slot → 帳號 id（目前那格開的是誰）
function openAcc(a) {
  const slot = slotOf(a);
  if (live[slot] === a.id) return slot;
  N.label(slot, a.label); N.count(slot, a.count % 100000);
  ready[slot] = false;
  N.open(slot, a.profile, urlOf(a) || 'about:blank', !!S.desktop);
  live[slot] = a.id; sinceLoad[slot] = 0; refreshLoad();
  if (S.muted) setTimeout(() => N.mute(slot, true), 3000);
  return slot;
}
function closeSlot(slot) { N.close(slot); ready[slot] = false; delete live[slot]; refreshLoad(); }

/** 換網址：開著的格子換過去，還沒開的（待命）也一起打開 */
function applyUrlAll() {
  accOfBatch(S.batch).forEach(a => {
    if (!a.on || !urlOf(a)) return;
    const slot = slotOf(a);
    if (live[slot] === a.id) { ready[slot] = false; sinceLoad[slot] = 0; N.navigate(slot, urlOf(a)); }
  });
  loadAll();
}

/**
 * 遊戲網頁開太久會卡住，所以點滿 S.refreshTaps 下就要重新整理。
 * ★ 不可以點完就重新整理：遊戲的數字是慢慢傳到伺服器的，馬上重整等於白點。
 *   所以點完的那格留著不動，等「下次輪到它、開始點之前」才重新整理，用換帳號等的那段時間載入。
 */
const sinceLoad = {}, lastTap = {};
const UPLOAD_SEC = 10;   // 剛點完的格子，至少留這麼久給它傳數字，才可以重新整理
function reloadCell(slot) { sinceLoad[slot] = 0; ready[slot] = false; N.reload(slot); }
const refreshDue = (a) => { const s = slotOf(a); return +S.refreshTaps > 0 && live[s] === a.id && (sinceLoad[s] || 0) >= +S.refreshTaps; };
/** 輪到這些帳號之前：該重新整理的先重整 */
async function refreshBefore(list) {
  const my = runId, due = list.filter(refreshDue);
  if (!due.length) return;
  const wait = Math.max(...due.map(a => Math.max(UPLOAD_SEC, +S.switchGap || 0) - (Date.now() - (lastTap[slotOf(a)] || 0)) / 1000));
  if (wait > 0) { setStatus(`等數字傳完，${Math.ceil(wait)} 秒`); await sleep(wait); }
  if (!running || my !== runId) return;
  due.forEach(a => { log(`輪到 ${a.label}，已經點了 ${sinceLoad[slotOf(a)]} 下，先重新整理再點`); reloadCell(slotOf(a)); });
}

async function ensureReady(a) {
  const slot = openAcc(a);
  if (!ready[slot]) {
    setStatus(`載入 ${a.label}…`);
    if (!(await waitFor('page', d => d.slot === slot && d.ok, 45000)) && !ready[slot] && live[slot] === a.id && running) {
      log(`${a.label} 45 秒還沒載入好，再重新整理一次`);
      reloadCell(slot);
      await waitFor('page', d => d.slot === slot && d.ok, 45000);
    }
  }
  if (S.settle > 0) await sleep(S.settle);
  return slot;
}

// ============================================================ 排程主迴圈
let resumeTimer = 0;
let running = false, paused = false, cur = null, runId = 0, startedAt = 0, pausedMs = 0, pauseAt = 0;
let lastRan = null;

function sleep(sec) {   // 暫停中不算時間；停止就提早結束
  const my = runId;
  return new Promise(res => {
    let left = sec * 1000;
    const tick = () => {
      if (!running || my !== runId) return res();
      if (!paused) left -= 200;
      if (left <= 0) return res();
      setTimeout(tick, Math.min(200, Math.max(10, left)));
    };
    if (left <= 0) return res();
    setTimeout(tick, Math.min(200, left));
  });
}

function shuffled(list, avoidFirst) {
  const a = list.slice();
  for (let i = a.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [a[i], a[j]] = [a[j], a[i]]; }
  if (avoidFirst && a.length > 1 && a[0] === avoidFirst) { const j = 1 + Math.floor(Math.random() * (a.length - 1)); [a[0], a[j]] = [a[j], a[0]]; }
  return a;
}

function hourKey() { const d = new Date(); return `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()} ${d.getHours()}`; }
function capLeft(a) {
  if (!S.hourCap) return Infinity;
  if (a.hour.h !== hourKey()) return S.hourCap;
  return S.hourCap - a.hour.n;
}
function addTaps(a, n) {
  a.count = (a.count + n) % 100000;
  if (a.hour.h !== hourKey()) a.hour = { h: hourKey(), n: 0 };
  a.hour.n += n;
  save();
}

/** 這一步在某一格的位置：那一格自己調過就用自己的，不然用共用的 */
const posOf = (s, slot) => Object.assign({ dx: +s.dx, dy: +s.dy, dx2: +s.dx2, dy2: +s.dy2 }, (s.per && s.per[slot]) || {});
/** 位置是照設定當時的格子大小（S.posRef）存的；換排法、格子變大變小時照比例換算 */
const kx = () => (S.posRef ? cellDp.w / S.posRef.w : 1), ky = () => (S.posRef ? cellDp.h / S.posRef.h : 1);
const r1 = (v) => Math.round(v * 10) / 10;
const posNow = (s, slot) => { const p = posOf(s, slot); return { dx: r1(p.dx * kx()), dy: r1(p.dy * ky()), dx2: r1(p.dx2 * kx()), dy2: r1(p.dy2 * ky()) }; };

/** 舊外殼不會隨機間隔：把連點拆成 3 下一小段，每段用不同的間隔 */
let stepMap = [];
function splitRandom(list) {
  stepMap = [];
  if (SHELL >= 14) return list;
  const out = [];
  list.forEach((s, i) => {
    if (s.mode !== 'repeat' || !(+s.irand > 0)) { out.push(s); stepMap.push(i); return; }
    const gap = () => Math.max(0.02, +s.interval + (Math.random() * 2 - 1) * s.irand);
    for (let left = Math.max(1, +s.count || 1), first = true; left > 0; first = false) {
      const n = Math.min(3, left); left -= n;
      out.push(Object.assign({}, s, { count: n, interval: gap(), pre: first ? s.pre : 0, post: left > 0 ? gap() : s.post })); stepMap.push(i);
    }
  });
  return out;
}

function jobSpec(slot, tag) {
  return JSON.stringify({ slot, tag, rounds: S.rounds, roundGap: S.roundGap, jitter: S.jitter,
    steps: splitRandom(S.steps.filter(s => s.enabled)).map(s => { const o = Object.assign({}, s, posNow(s, slot)); delete o.per; return o; }) });
}

async function runJob(a, slot) {
  const tag = 'j' + (++jobSeq);
  N.run(jobSpec(slot, tag));
  const d = await waitFor('done', x => x.tag === tag);
  addTaps(a, d ? d.taps : 0);
  log(`${a.label}（第 ${slot + 1} 格）送出 ${d ? d.taps : 0} 下`);
  sinceLoad[slot] = (sinceLoad[slot] || 0) + (d ? d.taps : 0); lastTap[slot] = Date.now();
  return d;
}
let jobSeq = 0;

/** 全部帳號的 COUNT 歸零（每小時上限、自動重新整理是另外算的，不受影響） */
function zeroCounts() {
  S.accounts.forEach(a => { a.count = 0; });
  Object.keys(live).forEach(k => N.count(+k, 0));
}

/** resumed：App 重開後自動接著跑，COUNT 不歸零 */
async function start(resumed) {
  if (running) return;
  if (!S.url && !S.accounts.some(a => a.url)) { openPanel('urls'); toast('先填遊戲網址'); return; }
  if (!S.steps.some(s => s.enabled)) { openPanel('click'); toast('先設定點擊步驟'); return; }
  if (posOn) togglePos();
  if (!resumed) zeroCounts();
  running = true; paused = false; runId++; startedAt = Date.now(); pausedMs = 0; cur = null;
  S.wasRunning = true; saveNow();
  N.minGap(S.mode === 'deal' ? dealGap() : S.minGap);
  N.running(true, !!S.keepScreen);
  N.lock(!!S.lockGrid);
  refreshBar();
  log(`開始（${modeName()}，${S.accounts.filter(a => a.on).length} 個帳號）`);
  const my = runId;
  try {
    if (S.mode === 'turn') await loopTurn(my); else await loopTogether(my);
  } catch (e) { log('排程錯誤：' + e.message); }
  if (my === runId) finish(true);
}

function finish(natural) {
  running = false; paused = false; cur = null;
  N.stopAll(); N.pause(false); N.running(false, false); N.minGap(0); N.lock(false);
  refreshBar();
  if (natural) { S.wasRunning = false; saveNow(); setStatus('全部跑完 ✅'); N.progress('全部跑完 ✅'); log('全部跑完'); }
}

async function stop() {
  runId++;
  S.wasRunning = false; saveNow();
  finish(false);
  refreshBar();
  setStatus('已停止'); N.progress('已停止');
  log('停止');
}

function togglePause() {
  if (paused && posOn) togglePos();
  paused = !paused;
  N.pause(paused);
  N.lock(!paused && !!S.lockGrid);   // 暫停＝介入：手可以操作網頁
  if (paused) pauseAt = Date.now(); else pausedMs += Date.now() - pauseAt;
  refreshBar(); updateProgress(true);
}

function activeAccounts(b) { return accOfBatch(b).filter(a => a.on); }
function batchOrder() {
  if (!S.autoRotate) return [S.batch];
  const r = []; for (let b = 0; b < batches(); b++) if (activeAccounts(b).length) r.push(b);
  return r;
}

async function waitCapReset(my) {
  const d = new Date(); const next = new Date(d.getFullYear(), d.getMonth(), d.getDate(), d.getHours() + 1, 0, 5);
  const sec = (next - d) / 1000;
  setStatus(`每小時上限到了，等到 ${next.getHours()}:00`); N.progress(`每小時上限到了，等到 ${next.getHours()}:00`);
  await sleep(sec);
  return my === runId;
}

/** 🔁 一格一輪：一次只有一個帳號在點；只載入「正在點」和「下一個」 */
async function loopTurn(my) {
  let gap = false, shown = -1;   // gap：上一個剛點完，換下一個之前要等
  const doGap = async (t) => { gap = false; if (S.switchGap > 0) { setStatus(`${t}，等 ${S.switchGap} 秒`); await sleep(S.switchGap); } };
  for (let cyc = 1; running && my === runId && (S.cycles <= 0 || cyc <= S.cycles); cyc++) {
    let didAny = false;
    const order = batchOrder();
    for (let bi = 0; bi < order.length && running && my === runId; bi++) {
      const b = order[bi];
      // 換批會把上一批關掉，先等它把數字傳完
      if (gap && b !== shown) { await doGap('換下一批'); if (!running || my !== runId) break; }
      shown = b;
      showBatch(b, !S.memSave);
      if (S.memSave) Object.keys(live).forEach(s => { if (!accOfBatch(b).some(a => a.id === live[s])) closeSlot(+s); });
      let list = activeAccounts(b);
      if (S.shuffle) list = shuffled(list, lastRan);
      for (let k = 0; k < list.length && running && my === runId; k++) {
        const a = list[k];
        if (capLeft(a) <= 0) continue;
        didAny = true;
        cur = { a, k, n: list.length, cyc, b, round: 0, step: 0, t0: Date.now() };
        updateProgress(true);
        const re = refreshDue(a);
        await refreshBefore([a]);
        if (gap && running && my === runId) await doGap(re ? `換 ${a.label}，先重新整理` : `換 ${a.label}`);
        if (!running || my !== runId) break;
        const slot = await ensureReady(a);
        if (!running || my !== runId) break;
        // 下一個帳號先載入（用這一個在點的時間來載入）；其他格子清空
        const next = list[k + 1] || (order[bi + 1] !== undefined ? activeAccounts(order[bi + 1])[0] : null);
        if (S.memSave) {
          Object.keys(live).forEach(s => { s = +s; if (s !== slot && !(lastRan && slotOf(lastRan) === s && live[s] === lastRan.id) && !(next && batchOf(next) === b && slotOf(next) === s)) closeSlot(s); });
          if (next && batchOf(next) === b && slotOf(next) !== slot) openAcc(next);
        }
        await runJob(a, slot);
        lastRan = a; gap = true;
      }
    }
    if (!didAny && running && S.hourCap) { if (!(await waitCapReset(my))) return; cyc--; }
  }
}

/** 🃏 發牌／🖱 同時：這一批全部一起點（發牌＝全場間隔＝每格間隔 ÷ 格數） */
function dealGap() {
  const s = S.steps.find(x => x.enabled && x.mode === 'repeat');
  const n = Math.max(1, Math.min(per(), S.accounts.filter(a => a.on).length));
  return s ? Math.max(0.02, s.interval / n) : 0.1;
}
async function loopTogether(my) {
  for (let cyc = 1; running && my === runId && (S.cycles <= 0 || cyc <= S.cycles); cyc++) {
    for (const b of batchOrder()) {
      if (!running || my !== runId) break;
      showBatch(b, !S.memSave);
      const list = activeAccounts(b).filter(a => capLeft(a) > 0);
      if (!list.length) continue;
      cur = { a: list[0], k: 0, n: list.length, cyc, b, round: 0, step: 0, t0: Date.now(), together: true };
      await refreshBefore(list);
      if (!running || my !== runId) break;
      const slots = [];
      for (const a of list) slots.push(await ensureReady(a));
      if (!running || my !== runId) break;
      await Promise.all(list.map((a, i) => runJob(a, slots[i])));
      if (running && S.switchGap > 0) await sleep(S.switchGap);
    }
  }
}

// ============================================================ 預估時間、進度
function estRound() {
  let t = 0;
  S.steps.filter(s => s.enabled).forEach(s => {
    t += (+s.pre || 0) + (+s.post || 0);
    if (s.mode === 'repeat') t += Math.max(1, +s.count || 1) * Math.max(0.012, +s.interval || 0) + 0.012;
    else if (s.mode === 'hold' || s.mode === 'swipe') t += +s.hold || 0;
    else t += 0.02;
  });
  return t;
}
function estAccount() { return estRound() * S.rounds + S.roundGap * Math.max(0, S.rounds - 1) + S.settle + S.switchGap; }
function estTotal() {
  const n = S.accounts.filter(a => a.on && (S.autoRotate || batchOf(a) === S.batch)).length;
  if (S.cycles <= 0) return -1;
  if (S.mode === 'turn') return estAccount() * n * S.cycles;
  const nb = S.autoRotate ? batches() : 1;
  const r = S.mode === 'deal' ? estRound() * Math.min(per(), n) : estRound();
  return (r * S.rounds + S.settle + S.switchGap) * nb * S.cycles;
}
function remaining() {
  if (!cur || S.cycles <= 0) return -1;
  const total = estTotal();
  const elapsed = (Date.now() - startedAt - pausedMs - (paused ? Date.now() - pauseAt : 0)) / 1000;
  return Math.max(0, total - elapsed);
}
function updateProgress(force) {
  if (!cur) return;
  const now = Date.now();
  if (!force && now - lastProgress < 900) return;
  lastProgress = now;
  const st = S.steps.filter(s => s.enabled)[cur.step];
  const who = cur.together ? `這一批 ${cur.n} 個帳號` : `${cur.a.label}（${cur.k + 1}/${cur.n}）`;
  const t = `${paused ? '⏸ 暫停中｜' : ''}第 ${cur.cyc}${S.cycles > 0 ? '/' + S.cycles : ''} 圈｜第 ${cur.b + 1} 批｜${who}｜第 ${cur.round || 1}/${S.rounds} 輪｜${st ? (st.name || '步驟 ' + (cur.step + 1)) : ''}｜預計還要 ${fmtSec(remaining())}`;
  setStatus(t);
  // 迷你浮窗、通知列：分兩行比較好讀
  N.progress(`${paused ? '⏸ ' : ''}${who}｜第 ${cur.round || 1}/${S.rounds} 輪｜${st ? (st.name || '步驟 ' + (cur.step + 1)) : ''}\n第 ${cur.cyc}${S.cycles > 0 ? '/' + S.cycles : ''} 圈・第 ${cur.b + 1}/${batches()} 批｜還要約 ${fmtSec(remaining())}`);
}
function setStatus(t) { $('#status').innerHTML = esc(t).replace(/^(.*?)｜/, '<b>$1</b>｜'); }

// ============================================================ 主控列
function modeName() { return { turn: '🔁 一格一輪', deal: '🃏 發牌', all: '🖱 同時' }[S.mode] || S.mode; }
function refreshBar() {
  $('#bStart').disabled = running;
  $('#bPause').disabled = !running;
  $('#bStop').disabled = !running && !resumeTimer;
  $('#bPause').textContent = paused ? '▶ 繼續' : '⏸ 暫停';
  $('#bPause').classList.toggle('on', paused);
  $('#bMode').textContent = modeName();
  $('#bMode').disabled = running;
  $('#bPrev').disabled = running; $('#bNext').disabled = running;
  $('#batchChip').textContent = `第 ${S.batch + 1} 批／共 ${batches()} 批`;
  if (!running && !cur) setStatus(`${S.accounts.filter(a => a.on).length} 個帳號｜${modeName()}｜預計 ${fmtSec(estTotal())}`);
}

$('#bStart').onclick = () => start();
$('#bPause').onclick = () => togglePause();
$('#bStop').onclick = async () => {
  if (!running && resumeTimer) { clearTimeout(resumeTimer); resumeTimer = 0; S.wasRunning = false; saveNow(); refreshBar(); toast('已取消自動接著跑'); return; }
  if (await confirmBox('停止自動點擊？', '停止')) stop();
};
$('#bMode').onclick = () => { const m = ['turn', 'deal', 'all']; S.mode = m[(m.indexOf(S.mode) + 1) % m.length]; save(); refreshBar(); toast(modeName()); };
$('#bPrev').onclick = () => { showBatch((S.batch - 1 + batches()) % batches(), true); refreshBar(); };
$('#bNext').onclick = () => { showBatch((S.batch + 1) % batches(), true); refreshBar(); };
$('#bSettings').onclick = () => panelOpen ? closePanel() : openPanel(lastTab || 'accounts');
$('#bTest').onclick = () => panelOpen && lastTab === 'test' ? closePanel() : openPanel('test');
$('#bMini').onclick = () => { closePanel(); N.mini(true); };
$('#bUnfocus').onclick = () => { focused = -1; N.focus(-1); $('#bUnfocus').style.display = 'none'; };
$('#bPos').onclick = () => togglePos();
$('#bLoad').onclick = () => { if (loading) { loadRun++; loading = false; refreshLoad(); } else loadAll(); };

// 記憶體
function refreshMem() {
  try {
    const m = JSON.parse(N.memory());
    const el = $('#memChip');
    el.textContent = `可用 ${(m.availMB / 1024).toFixed(1)}／${(m.totalMB / 1024).toFixed(0)} GB｜開著 ${m.live} 格`;
    el.style.color = m.low || m.availMB < 1200 ? '#F43F5E' : m.availMB < 2500 ? '#F59E0B' : '';
    if ((m.low || m.availMB < 900) && running) onLowMem(m.low);
  } catch (e) {}
}
let lowMemAt = 0;
function onLowMem(critical) {
  const keep = cur ? slotOf(cur.a) : -1;
  if (S.memSave && running && !cur?.together) {
    // 省記憶體模式：把沒在點的格子關掉
    let n = 0;
    Object.keys(live).forEach(s => { if (+s !== keep) { closeSlot(+s); n++; } });
    if (n) log(`記憶體偏低，關掉 ${n} 格閒置的`);
    return;
  }
  // 要全部開著的話不要亂關（以前會整批關掉）；只提醒
  if (!critical || Date.now() - lowMemAt < 120000) return;
  lowMemAt = Date.now();
  log('記憶體快不夠了');
  toast('平板記憶體快不夠了，開少幾格會比較穩');
}

// 卡住偵測：開著、但很久沒載入完成 → 重新載入
function watchdog() {
  try {
    JSON.parse(N.cellInfo()).forEach(c => {
      if (c.live && !c.ready && c.idleSec > 50) { log(`第 ${c.slot + 1} 格卡住 ${c.idleSec} 秒，重新載入`); N.reload(c.slot); }
    });
  } catch (e) {}
}

// 排程：時間到自動開始／停止
function scheduleTick() {
  if (!S.schedule.on) return;
  const d = new Date(); const hm = `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
  if (S.schedule.start === hm && !running && scheduleTick.last !== 'start' + hm) { scheduleTick.last = 'start' + hm; log('排程時間到，自動開始'); start(); }
  if (S.schedule.stop === hm && running && scheduleTick.last !== 'stop' + hm) { scheduleTick.last = 'stop' + hm; log('排程時間到，自動停止'); stop(); }
}

// ============================================================ 🎯 點擊位置（拖曳圓點）
// 四格都會出現圓點。「四格一起」＝拖哪一格，四格一起動同樣的距離；「各自調」＝只動那一格。
let posOn = false, posEach = false;
function markerList(slot) {   // 圓點編號 → 哪一步、是不是滑動終點
  const r = [];
  S.steps.forEach((s, i) => {
    const p = posNow(s, slot); const own = s.per && s.per[slot];
    r.push({ s, a: 'dx', b: 'dy', dx: p.dx, dy: p.dy, name: String(i + 1), color: own ? '#F59E0B' : '' });
    if (s.mode === 'swipe') r.push({ s, a: 'dx2', b: 'dy2', dx: p.dx2, dy: p.dy2, name: (i + 1) + '′', color: '' });
  });
  return r;
}
function drawMarkers() {
  Object.keys(live).forEach(k => N.markers(+k, JSON.stringify(markerList(+k).map(m => ({ dx: m.dx, dy: m.dy, name: m.name, color: m.color })))));
}
function refreshPos() {
  document.body.classList.toggle('pos', posOn);
  $('#bPos').classList.toggle('on', posOn); $('#bPos').textContent = posOn ? '✔ 位置設好了' : '🎯 位置';
  $('#bPosAll').classList.toggle('on', !posEach); $('#bPosEach').classList.toggle('on', posEach);
}
function togglePos() {
  if (posOn) { N.hideMarkers(); posOn = false; refreshPos(); saveNow(); refreshBar(); toast('位置已存好'); return; }
  if (running && !paused) { toast('先按「⏸ 暫停」再設定位置'); return; }
  if (!Object.keys(live).length) { const a = accOfBatch(S.batch)[0]; if (a) openAcc(a); }
  if (focused >= 0) $('#bUnfocus').onclick();
  closePanel();
  posOn = true; posEach = false; refreshPos(); drawMarkers();
  toast(SHELL >= 14 ? '按住圓點往旁邊拉開約 2 公分，圓點就會隔著距離跟著手指走' : '拖圓點到要點的地方；「各自調」可以只動一格');
}
function onMarker(d) {
  const m = markerList(d.slot)[d.i]; if (!m) return;
  const X = d.dx / kx(), Y = d.dy / ky();
  const s = m.s, mx = X - m.dx / kx(), my = Y - m.dy / ky();
  if (posEach) {
    s.per = s.per || {};
    s.per[d.slot] = Object.assign(posOf(s, d.slot), { [m.a]: r1(X), [m.b]: r1(Y) });
  } else {
    s[m.a] = r1(+s[m.a] + mx); s[m.b] = r1(+s[m.b] + my);
    Object.values(s.per || {}).forEach(p => { p[m.a] = r1(p[m.a] + mx); p[m.b] = r1(p[m.b] + my); });
  }
  save();
  if (posOn) drawMarkers();
}
$('#bPosAll').onclick = () => { posEach = false; refreshPos(); toast('拖任何一格，四格一起動'); };
$('#bPosEach').onclick = () => { posEach = true; refreshPos(); toast('只動你拖的那一格（調過的圓點會變橘色）'); };
$('#bPosSame').onclick = async () => {
  if (!(await confirmBox('四格都改回同一個位置？（各自調過的會清掉）', '都一樣'))) return;
  S.steps.forEach(s => { delete s.per; }); save(); drawMarkers();
};

// ============================================================ 設定面板
let panelOpen = false, lastTab = '';
const TABS = [
  ['accounts', '👥 帳號'], ['click', '🖱 點擊'], ['urls', '🌐 網址與排版'], ['perf', '⚡ 效能與排程'],
  ['test', '🧪 測試工具'], ['update', '☁ 更新與備份'], ['help', '❓ 說明'],
];
function openPanel(tab) {
  panelOpen = true; lastTab = tab;
  clearTimeout(collapseT);
  N.expand(true);
  $('#panel').classList.add('show');
  $('#tabs').innerHTML = TABS.map(([k, t]) => `<button data-k="${k}" class="${k === tab ? 'on' : ''}">${t}</button>`).join('') +
    '<button data-k="close" class="primary">✕ 關閉</button>';
  $('#tabs').querySelectorAll('button').forEach(b => b.onclick = () => b.dataset.k === 'close' ? closePanel() : openPanel(b.dataset.k));
  render(tab);
}
function closePanel() {
  if (!panelOpen) return;
  panelOpen = false;
  $('#panel').classList.remove('show');
  collapseSoon();
  saveNow(); refreshBar();
}
function render(tab) {
  const body = $('#body');
  body.innerHTML = (VIEWS[tab] || (() => ''))();
  (BIND[tab] || (() => {}))(body);
  bindCommon(body);
}

// 共用：data-set="路徑" 的輸入框／開關／分段按鈕，改了直接存
function getPath(p) { return p.split('.').reduce((o, k) => o == null ? o : o[k], S); }
function setPath(p, v) { const ks = p.split('.'); const last = ks.pop(); const o = ks.reduce((o, k) => o[k], S); o[last] = v; save(); refreshBar(); }
function bindCommon(root) {
  root.querySelectorAll('input[data-set]').forEach(el => {
    el.oninput = () => {
      const v = el.type === 'number' ? (el.value === '' ? 0 : parseFloat(el.value)) : el.value;
      setPath(el.dataset.set, v);
      if (el.dataset.after) AFTER[el.dataset.after]();
    };
  });
  root.querySelectorAll('.sw[data-set]').forEach(el => {
    el.onclick = () => { const v = !getPath(el.dataset.set); setPath(el.dataset.set, v); el.classList.toggle('on', v); if (el.dataset.after) AFTER[el.dataset.after](); };
  });
  root.querySelectorAll('.seg[data-set] button').forEach(b => {
    b.onclick = () => {
      const seg = b.parentElement; let v = b.dataset.v; if (seg.dataset.num) v = parseFloat(v);
      setPath(seg.dataset.set, v);
      seg.querySelectorAll('button').forEach(x => x.classList.toggle('on', x === b));
      if (seg.dataset.after) AFTER[seg.dataset.after]();
    };
  });
}
const AFTER = {
  layout: () => { applyLayout(); refreshBar(); if (lastTab === 'urls') render('urls'); },
  est: () => {
    const el = $('#est'); if (el) el.innerHTML = estHtml();
    const h = $('#rfHint'); if (h) h.textContent = refreshHint();
    document.querySelectorAll('.seg[data-set="refreshTaps"] button').forEach(b => b.classList.toggle('on', +b.dataset.v === +S.refreshTaps));
  },
  refresh: () => { const i = $('input[data-set="refreshTaps"]'); if (i) i.value = S.refreshTaps; AFTER.est(); },
  autoStart: () => N.autoStart(!!S.autoStart),
  desktop: () => toast('之後開的格子會用' + (S.desktop ? '電腦版' : '手機版') + '網頁'),
  autoPlay: () => {
    N.autoplay(!!S.autoPlay);
    if (running) { toast('下次重新整理時生效'); return; }
    toast('重新整理開著的格子…');
    setTimeout(() => Object.keys(live).forEach(k => reloadCell(+k)), 600);   // 等設定送到每一格
  },
  topPad: () => applyTopPad(),
  engine: () => { N.engine(S.engine); toast('之後開的格子會用' + (S.engine === 'webview' ? 'Android 內建' : 'Firefox') + '核心'); },
};
const num = (path, label, step = 'any', after = 'est') =>
  `<label class="field"><span>${label}</span><input type="number" inputmode="decimal" step="${step}" data-set="${path}" data-after="${after}" value="${esc(getPath(path))}"></label>`;
const sw = (path, title, sub, after = '') =>
  `<div class="toggle"><div><div class="t">${title}</div>${sub ? `<div class="s">${sub}</div>` : ''}</div><div class="sw ${getPath(path) ? 'on' : ''}" data-set="${path}" ${after ? `data-after="${after}"` : ''}></div></div>`;
const seg = (path, opts, after = '', isNum = false) =>
  `<div class="seg" data-set="${path}" ${after ? `data-after="${after}"` : ''} ${isNum ? 'data-num="1"' : ''}>${opts.map(([v, t]) => `<button data-v="${v}" class="${String(getPath(path)) === String(v) ? 'on' : ''}">${t}</button>`).join('')}</div>`;

/** 照現在的設定，每格第幾圈點完會重新整理 */
function refreshHint() {
  const r = +S.refreshTaps || 0;
  if (r <= 0) return '現在是關的：網頁開很久可能會卡住，要自己重新整理。';
  const n = S.steps.filter(s => s.enabled).reduce((t, s) => t + (s.mode === 'repeat' ? Math.max(1, +s.count || 1) : 1), 0) * (+S.rounds || 0);
  if (n <= 0) return '點滿之後，下次輪到它、開始點之前才重新整理。';
  const k = Math.ceil(r / n);
  const end = S.cycles > 0 && k >= S.cycles ? `（現在只跑 ${S.cycles} 圈，還沒到就跑完了）` : '';
  return `照現在的設定，每格輪到一次點 ${n} 下，點完 ${n * k} 下之後先不動，讓數字傳完；第 ${k + 1} 次輪到它時，先重新整理再點${end}。`;
}
function estHtml() {
  return `一個帳號跑一次約 <b class="num">${fmtSec(estAccount())}</b>｜全部跑完約 <b class="num">${fmtSec(estTotal())}</b>（${S.cycles > 0 ? S.cycles + ' 圈' : '一直跑'}）`;
}

const VIEWS = {
  accounts() {
    const rows = S.accounts.map((a, i) => `
      <tr data-i="${i}">
        <td><span class="chip">第 ${Math.floor(i / per()) + 1} 批・${i % per() + 1} 格</span></td>
        <td style="width:110px"><input data-f="label" value="${esc(a.label)}"></td>
        <td class="num">${String(a.count).padStart(5, '0')}</td>
        <td><div class="sw ${a.on ? 'on' : ''}" data-f="on"></div></td>
        <td style="white-space:nowrap">
          <button data-act="login">🔑 登入</button>
          <button data-act="zero">歸零</button>
          <button data-act="up">↑</button><button data-act="down">↓</button>
          <button data-act="del" class="danger">刪除</button>
        </td>
      </tr>`).join('');
    return `
      <h3>帳號（${S.accounts.length} 個，每批 ${per()} 個，共 ${batches()} 批）</h3>
      <div class="hint">每個帳號有自己的登入資料，互不影響。第一次要按「🔑 登入」把那個帳號登進去，之後就會記住。<br>
      左邊編號會顯示在格子左上角；COUNT 是這個帳號被點的總次數。關掉的帳號輪到時會跳過。</div>
      <div class="row"><button id="addAcc" class="primary">＋ 新增帳號</button>
        <span class="chip">一次加到</span><input id="addTo" type="number" inputmode="numeric" style="width:90px" value="${S.accounts.length + 4}"><button id="addMany">個</button>
        <button id="zeroAll">全部 COUNT 歸零</button></div>
      <div class="card"><table><tr><th>位置</th><th>編號</th><th>COUNT</th><th>輪到</th><th></th></tr>${rows}</table></div>`;
  },
  click() {
    const steps = S.steps.map((s, i) => `
      <div class="card stepcard ${s.enabled ? '' : 'off'}" data-i="${i}">
        <div class="head"><b>步驟 ${i + 1}</b><input data-f="name" value="${esc(s.name)}" placeholder="名稱" style="max-width:200px">
          <div class="sw ${s.enabled ? 'on' : ''}" data-f="enabled"></div>
          <span style="flex:1"></span><button data-act="up">↑</button><button data-act="down">↓</button><button data-act="del" class="danger">刪除</button></div>
        <div class="seg" data-f="mode">${[['click', '點一下'], ['repeat', '連點'], ['double', '雙擊'], ['hold', '長按'], ['swipe', '滑動']].map(([v, t]) => `<button data-v="${v}" class="${s.mode === v ? 'on' : ''}">${t}</button>`).join('')}</div>
        <div class="grid2" style="margin-top:8px">
          ${s.mode === 'repeat' ? stepNum(s, 'count', '連點幾下') + stepNum(s, 'interval', '每下間隔（秒）') + stepNum(s, 'irand', '隨機間隔（± 秒，0＝固定）') : ''}
          ${s.mode === 'hold' || s.mode === 'swipe' ? stepNum(s, 'hold', s.mode === 'hold' ? '按住幾秒' : '滑動花幾秒') : ''}
          ${stepNum(s, 'pre', '點之前等（秒）')}${stepNum(s, 'post', '點完再等（秒）')}
          ${stepNum(s, 'dx', '離右邊（dp）')}${stepNum(s, 'dy', '離下面（dp）')}
          ${s.mode === 'swipe' ? stepNum(s, 'dx2', '終點離右邊') + stepNum(s, 'dy2', '終點離下面') : ''}
        </div>
      </div>`).join('');
    return `
      <h3>怎麼輪</h3>
      <div class="row">${seg('mode', [['turn', '🔁 一格一輪（推薦）'], ['deal', '🃏 發牌'], ['all', '🖱 同時']], 'est')}</div>
      <div class="hint">一格一輪：一次只有一個帳號在點，電腦版實測最準（0.08 秒 300 下一下不漏）。發牌：這一批輪流一下一下點。同時：這一批一起點（同一個網路容易被吃掉）。</div>
      <div class="grid2">
        ${num('rounds', '每個帳號輪到時跑幾輪', 1)}${num('roundGap', '輪跟輪之間等（秒）')}
        ${num('switchGap', '換下一個帳號前等（秒）')}${num('cycles', '全部帳號輪幾圈（0＝一直跑）', 1)}
        ${num('jitter', '隨機偏移（dp，0＝不偏）')}${num('minGap', '全場最小間隔（秒，防漏點）')}
      </div>
      ${sw('shuffle', '每圈隨機順序', '每一圈每個帳號都會輪到，但順序打亂；剛跑完的不會排下一圈第一個', 'est')}
      ${sw('autoRotate', '自動換批', '這一批跑完自動換下一批（例如 7 批 × 4 格＝28 個帳號），全部輪完才算一圈', 'est')}
      <div class="card" id="est">${estHtml()}</div>
      <h3>🔄 自動重新整理</h3>
      <div class="card rf">
        <div class="row"><span class="t">每格點滿</span><input type="number" inputmode="numeric" step="1" data-set="refreshTaps" data-after="est" value="${esc(S.refreshTaps)}"><span class="t">下就重新整理</span></div>
        <div class="row">${seg('refreshTaps', [[0, '不要'], [1, '每次輪到都重整'], [1000, '1000'], [1800, '1800'], [2000, '2000'], [3000, '3000']], 'refresh', true)}</div>
        <div class="hint" id="rfHint">${refreshHint()}</div>
      </div>
      <h3>點擊步驟</h3>
      <div class="hint">隨機間隔：例如每下間隔 0.08、隨機 0.03，每一下就會在 0.05～0.11 秒之間變。</div>
      <div class="hint">位置是「離格子右下角多遠」，格子大小變了也跟著。按主控列「🎯 位置」可以直接拖圓點設定，也可以每一格各自微調（這裡的數字是四格共用的位置）。自動點擊送的是真的觸控，遊戲中間的大畫面也點得到。</div>
      ${steps}
      <button id="addStep" class="primary">＋ 新增步驟</button>`;
  },
  urls() {
    const list = S.urls.map((u, i) => `
      <tr data-i="${i}"><td style="width:160px"><input data-f="title" value="${esc(u.title)}" placeholder="標題（例如：湯姆熊）"></td>
        <td><input data-f="url" value="${esc(u.url)}" placeholder="https://"></td>
        <td style="white-space:nowrap"><button data-act="use" class="${u.url === S.url ? 'on' : ''}">用這個</button><button data-act="del" class="danger">刪除</button></td></tr>`).join('');
    return `
      <h3>遊戲網址</h3>
      <div class="row"><input id="curUrl" value="${esc(S.url)}" placeholder="https://..."><button id="applyUrl" class="primary">套用到全部格子</button></div>
      <div class="hint">所有帳號都開這個網址。改了按「套用」，開著的格子會一起換過去。</div>
      ${sw('desktop', '電腦版網頁（建議打開）', '跟 Chrome 的「要求電腦版網站」一樣，網頁才不會一直叫你下載 App。改了之後新開的格子才會生效。', 'desktop')}
      ${sw('muted', '全部靜音', '（Android 內建核心才有效）')}
      <h3>網頁核心</h3>
      <div class="row">${seg('engine', [['gecko', '🦊 Firefox（推薦）'], ['webview', 'Android 內建']], 'engine')}</div>
      <div class="hint">Google 不讓「Android 內建」核心登入，所以預設用 Firefox 核心。改了之後，新開的格子才會用新的核心（可以按格子左上角編號→關閉，再開一次）。</div>
      <h3>常用網址</h3>
      <div class="card"><table>${list || '<tr><td class="hint">還沒有。按下面新增。</td></tr>'}</table>
      <div class="row"><button id="addUrl">＋ 新增</button><button id="addCur">＋ 把目前網址加進來</button></div></div>
      <h3>排版（一次顯示幾格）</h3>
      <div class="row"><label>常用排法</label>${[[2, 2], [3, 2], [2, 3], [4, 2], [2, 4], [3, 3], [5, 2], [2, 5], [4, 3], [3, 4], [6, 2], [2, 6]].map(([c, r]) => `<button data-grid="${c}x${r}" class="${S.layout.cols === c && S.layout.rows === r ? 'on' : ''}">${c}×${r}（${c * r} 格）</button>`).join('')}</div>
      <div class="hint">前面的數字是橫的幾格，後面是直的幾格：5×2 ＝ 橫 5 格、直 2 排。一次最多 12 格；格子越多越吃記憶體。</div>
      <div class="row"><label>橫的幾格</label>${seg('layout.cols', [1, 2, 3, 4, 5, 6].map(n => [n, String(n)]), 'layout', true)}<label>直的幾排</label>${seg('layout.rows', [1, 2, 3, 4, 5, 6].map(n => [n, String(n)]), 'layout', true)}</div>
      <div class="row"><label>格子間距</label>${seg('layout.gap', [[0, '0'], [2, '2'], [4, '4'], [8, '8']], 'layout', true)}</div>
      <div class="hint">現在每批 ${per()} 個帳號。橫拿、直拿都會自動重新排。</div>`;
  },
  perf() {
    let m = {}; try { m = JSON.parse(N.memory()); } catch (e) {}
    let p = {}; try { p = JSON.parse(N.perms()); } catch (e) {}
    return `
      <h3>記憶體</h3>
      <div class="card"><div class="big num">可用 ${((m.availMB || 0) / 1024).toFixed(1)} GB ／ 共 ${((m.totalMB || 0) / 1024).toFixed(1)} GB</div>
      <div class="hint">現在開著 ${m.live || 0} 格網頁。${m.low ? '<span class="bad">系統說記憶體不夠了</span>' : ''}</div></div>
      ${sw('memSave', '省記憶體模式', '一格一輪時，只載入「正在點」和「下一個」帳號，其他格子清空；輪到前先載入好。記憶體不夠時也會自動關掉閒置的格子。', 'layout')}
      <div class="grid2">${num('openGap', '一鍵載入：每隔幾秒開一格')}${num('settle', '網頁載入好之後再等（秒）')}${num('hourCap', '每個帳號每小時上限（0＝不限）', 1)}</div>
      <div class="hint">每小時上限：例如遊戲每小時最多算 3000 下，填 3000，到了就跳過，全部到了就等到下一個整點再繼續。</div>
      <h3>效能</h3>
      <div class="row">
        <button id="pSave">🔋 省電</button><button id="pBal">⚖ 平衡</button><button id="pFast">🚀 效能</button>
      </div>
      <div class="hint">省電：省記憶體模式＋跑完讓螢幕可以關。平衡：省記憶體模式＋跑的時候螢幕不關。效能：全部格子都開著（切換最快，最吃記憶體）。</div>
      ${sw('autoPlay', '🎬 影片自動播放', '關掉：網頁裡的影片會停著，要你自己按才播，比較省記憶體和電。如果遊戲跟著停住不動，再打開就好。', 'autoPlay')}
      ${sw('keepScreen', '跑的時候螢幕不關', '螢幕關掉時，有些遊戲會停住不動，建議打開')}
      <div class="grid2">${num('topPad', '主控列再往下移（dp，空白＝自動）', 1, 'topPad')}</div>
      <div class="hint">按上面的按鈕常常按到平板的狀態列（時間、電量）時，把這個數字加大。</div>
      ${sw('lockGrid', '跑的時候鎖住格子', '手碰到格子不會干擾自動點擊；按格子完全沒反應，只有上面的按鈕能按。按「⏸ 暫停」就解開，可以自己操作。')}
      <h3>排程</h3>
      ${sw('schedule.on', '照時間自動開始／停止', '')}
      <div class="grid2">
        <label class="field"><span>幾點開始（例如 09:00）</span><input data-set="schedule.start" value="${esc(S.schedule.start)}" placeholder="HH:MM"></label>
        <label class="field"><span>幾點停止（例如 23:30）</span><input data-set="schedule.stop" value="${esc(S.schedule.stop)}" placeholder="HH:MM"></label>
      </div>
      <h3>設定一次就好</h3>
      ${sw('autoResume', '上次在跑，打開就自動接著跑', '平板重開、App 被關掉再打開，都會自動接著跑')}
      ${sw('autoOpen', '打開 App 就自動一格一格載入', '關掉的話，要自己按上面的「⚡ 一鍵載入」')}
      ${sw('autoStart', '開機自動啟動 GridDeck', '', 'autoStart')}
      ${sw('autoUpdate', '自動更新介面', '有新版、而且沒在跑自動點擊時，自動下載更新（不用重裝，登入不會掉）')}
      <h3>權限</h3>
      <div class="card">
        <div class="toggle"><div class="t">顯示在其他應用程式上層 ${p.overlay ? '<span class="ok">✔</span>' : '<span class="bad">✘</span>'}</div><button data-open="overlay">設定</button></div>
        <div class="toggle"><div class="t">通知 ${p.notify ? '<span class="ok">✔</span>' : '<span class="bad">✘</span>'}</div><button data-open="notify">設定</button></div>
        <div class="toggle"><div class="t">不受省電限制 ${p.battery ? '<span class="ok">✔</span>' : '<span class="warn">建議打開</span>'}</div><button data-open="battery">設定</button></div>
      </div>
      <button id="exitApp" class="danger">結束 GridDeck</button>`;
  },
  test() {
    return `
      <h3>🧪 測試工具</h3>
      <div class="hint">先在這裡試：能不能登入、網頁會不會叫你下載 App、點遊戲大畫面有沒有反應。不用等全部設定好。</div>
      <div class="card">
        <div class="grid2">
          <label class="field"><span>帳號代號（每個代號自己一份登入）</span><input id="tProf" value="${esc(S.accounts[0] ? S.accounts[0].profile : 'test')}"></label>
          <label class="field"><span>放在第幾格</span><input id="tSlot" type="number" inputmode="numeric" value="1"></label>
        </div>
        <label class="field" style="margin-top:8px"><span>網址</span><input id="tUrl" value="${esc(S.url || 'https://accounts.google.com/')}"></label>
        <div class="row" style="margin-top:10px">
          <button id="tOpen" class="primary">開啟</button><button id="tFocus">⤢ 放大這格（登入用）</button>
          <button id="tReload">重新整理</button><button id="tClose">關閉這格</button>
        </div>
        <div class="row">
          <button id="tTap">點中間一下</button><button id="tTap20">連點中間 20 下（0.1 秒）</button>
          <button id="tUA">看網頁收到的瀏覽器資訊</button><button id="tTitle">看網頁標題</button>
        </div>
      </div>
      <h3>這台平板</h3>
      <pre id="tInfo">${esc(JSON.stringify(INFO, null, 2))}</pre>
      <div class="hint">${INFO.multiProfile ? '<span class="ok">✔ 支援多帳號分開登入</span>' : '<span class="bad">✘ 這台的 Android System WebView 太舊，多帳號會共用登入。請到 Play 商店更新「Android System WebView」。</span>'}</div>
      <h3>結果</h3>
      <pre id="tOut">（按上面的按鈕）</pre>
      <h3>記錄檔（今天）</h3>
      <div class="row"><button id="tLog">重新讀取</button><button id="tLogSave" class="primary">💾 存成檔案（到「下載」，可以傳給 Claude）</button></div>
      <div class="hint">「【上次結束】」那幾行是 App 或某一格突然不見的原因。</div>
      <pre id="tLogs"></pre>`;
  },
  update() {
    return `
      <h3>版本</h3>
      <div class="card"><div class="big">V${esc(INFO.web || INFO.version)}</div>
        <div class="hint">外殼代號 ${esc(INFO.shell)}｜${esc(INFO.model)}｜Android ${esc(INFO.android)}</div>
        <div class="row"><button id="uCheck" class="primary">☁ 檢查更新</button></div>
        <div id="uOut" class="hint">更新會從 GitHub 下載。大部分更新只換介面和邏輯，不用重裝 App，登入也不會掉。</div></div>
      <h3>備份與匯入</h3>
      <div class="hint">備份會存成一個檔案到「下載」資料夾（只有設定、帳號編號、點擊步驟、網址，不含任何登入資料或密碼）。換平板時在新的平板按「匯入」。</div>
      <div class="row"><button id="bkExport">💾 備份設定</button><button id="bkImport">📂 匯入備份</button></div>`;
  },
  help() {
    return `
      <h3>怎麼用</h3>
      <div class="card hint" style="color:var(--text)">
      1. 「👥 帳號」：加帳號（001、002…），每個按「🔑 登入」登一次。<br>
      2. 「🌐 網址」：填遊戲網址，按「套用」。<br>
      3. 「🖱 點擊」：設定步驟（例如連點 300 下、間隔 0.08 秒），再按主控列「🎯 位置」拖圓點到要點的地方：按住圓點往旁邊拉開約 2 公分，圓點就會隔著距離跟著手指走，不會被擋住。某一格對不準，按「各自調」單獨拖那一格。<br>
      4. 按「▶ 開始」。一格一輪會自動：載入 → 點 → 換下一個帳號 → 換下一批 → 下一圈。<br>
      5. 想做別的事：按「➖ 迷你」縮成小浮窗，照樣在跑。浮窗可以拖、可以用 ＋／－ 調大小；也可以拖到螢幕邊邊收起來，只留一小條，按住那一條往回拖就回來。<br>
      6. 想自己操作一下：按「⏸ 暫停」（通知列、迷你浮窗也有），好了再按繼續。</div>
      <h3>小提醒</h3>
      <div class="card hint">
      ・左上角大字是帳號編號，右上角 COUNT 是這個帳號被點的總次數。<br>
      ・上緣色條：綠＝正常、黃＝載入中、紅＝載入失敗（15 秒後自動重試）。<br>
      ・通知列一直有 GridDeck，是為了不被系統關掉；可以從通知列開始／暫停／停止。<br>
      ・記錄檔在「🧪 測試工具」最下面，不會記任何密碼或登入資料。</div>`;
  },
};
function stepNum(s, f, label) { if (s[f] === undefined) s[f] = 0; return `<label class="field"><span>${label}</span><input type="number" inputmode="decimal" step="any" data-sf="${f}" value="${esc(s[f])}"></label>`; }

const BIND = {
  accounts(root) {
    root.querySelectorAll('tr[data-i]').forEach(tr => {
      const i = +tr.dataset.i; const a = S.accounts[i];
      tr.querySelector('input[data-f="label"]').oninput = (e) => { a.label = e.target.value.trim(); save(); if (batchOf(a) === S.batch) N.label(slotOf(a), a.label); };
      tr.querySelector('.sw[data-f="on"]').onclick = (e) => { a.on = !a.on; e.target.classList.toggle('on', a.on); save(); };
      tr.querySelectorAll('button[data-act]').forEach(b => b.onclick = async () => {
        const act = b.dataset.act;
        if (act === 'login') {
          if (running) { toast('先停止自動點擊再登入'); return; }
          showBatch(batchOf(a), false);
          const slot = slotOf(a);
          if (!urlOf(a)) { closeSlot(slot); N.open(slot, a.profile, 'https://accounts.google.com/', !!S.desktop); live[slot] = a.id; }
          else openAcc(a);
          closePanel(); focused = slot; N.focus(slot); $('#bUnfocus').style.display = '';
          toast(`${a.label}：在這格登入，好了按「⤡ 回到全部格子」`);
          return;
        }
        if (act === 'zero') { a.count = 0; save(); if (batchOf(a) === S.batch) N.count(slotOf(a), 0); }
        if (act === 'up' && i > 0) { [S.accounts[i - 1], S.accounts[i]] = [S.accounts[i], S.accounts[i - 1]]; save(); applyLayout(); }
        if (act === 'down' && i < S.accounts.length - 1) { [S.accounts[i + 1], S.accounts[i]] = [S.accounts[i], S.accounts[i + 1]]; save(); applyLayout(); }
        if (act === 'del') {
          const r = await ask(`刪除帳號 ${a.label}？`, [['取消', 0], ['只從清單拿掉', 1], ['連登入資料一起刪', 2, 'danger']]);
          if (!r) return;
          if (batchOf(a) === S.batch) closeSlot(slotOf(a));
          S.accounts.splice(i, 1); save();
          if (r === 2) setTimeout(() => N.deleteAccountData(a.profile), 800);
          applyLayout();
        }
        render('accounts');
      });
    });
    const nextNo = () => { let n = 0; S.accounts.forEach(a => { const v = parseInt(a.id, 10); if (v > n) n = v; }); return n + 1; };
    $('#addAcc').onclick = () => { S.accounts.push(newAccount(nextNo())); save(); showBatch(S.batch, false); render('accounts'); };
    $('#addMany').onclick = () => { const to = Math.min(200, parseInt($('#addTo').value, 10) || 0); while (S.accounts.length < to) S.accounts.push(newAccount(nextNo())); save(); showBatch(S.batch, false); render('accounts'); };
    $('#zeroAll').onclick = async () => { if (!(await confirmBox('全部帳號的 COUNT 歸零？', '歸零'))) return; S.accounts.forEach(a => a.count = 0); save(); showBatch(S.batch, false); render('accounts'); };
  },
  click(root) {
    root.querySelectorAll('.stepcard').forEach(card => {
      const i = +card.dataset.i; const s = S.steps[i];
      card.querySelector('input[data-f="name"]').oninput = (e) => { s.name = e.target.value; save(); };
      card.querySelector('.sw[data-f="enabled"]').onclick = () => { s.enabled = !s.enabled; save(); render('click'); };
      card.querySelectorAll('.seg[data-f="mode"] button').forEach(b => b.onclick = () => { s.mode = b.dataset.v; save(); render('click'); });
      card.querySelectorAll('input[data-sf]').forEach(el => el.oninput = () => { s[el.dataset.sf] = el.value === '' ? 0 : parseFloat(el.value); save(); AFTER.est(); });
      card.querySelectorAll('button[data-act]').forEach(b => b.onclick = () => {
        const act = b.dataset.act;
        if (act === 'up' && i > 0) [S.steps[i - 1], S.steps[i]] = [S.steps[i], S.steps[i - 1]];
        if (act === 'down' && i < S.steps.length - 1) [S.steps[i + 1], S.steps[i]] = [S.steps[i], S.steps[i + 1]];
        if (act === 'del') { if (S.steps.length <= 1) { toast('至少要留一個步驟'); return; } S.steps.splice(i, 1); }
        save(); render('click');
      });
    });
    $('#addStep').onclick = () => { S.steps.push({ name: '', mode: 'click', dx: 160, dy: 160, dx2: 160, dy2: 300, count: 10, interval: 0.1, hold: 1, pre: 0, post: 0.5, enabled: true }); save(); render('click'); };
  },
  urls(root) {
    root.querySelectorAll('button[data-grid]').forEach(b => b.onclick = () => { const [c, r] = b.dataset.grid.split('x').map(Number); S.layout.cols = c; S.layout.rows = r; save(); applyLayout(); refreshBar(); render('urls'); });
    $('#applyUrl').onclick = () => {
      S.url = $('#curUrl').value.trim(); save();
      applyUrlAll();
      toast('已套用'); render('urls');
    };
    root.querySelectorAll('tr[data-i]').forEach(tr => {
      const i = +tr.dataset.i; const u = S.urls[i];
      tr.querySelectorAll('input[data-f]').forEach(el => el.oninput = () => { u[el.dataset.f] = el.value.trim(); save(); });
      tr.querySelector('[data-act="use"]').onclick = () => { S.url = u.url; save(); applyUrlAll(); toast(`換成「${u.title || u.url}」`); render('urls'); };
      tr.querySelector('[data-act="del"]').onclick = () => { S.urls.splice(i, 1); save(); render('urls'); };
    });
    $('#addUrl').onclick = () => { S.urls.push({ title: '', url: '' }); save(); render('urls'); };
    $('#addCur').onclick = () => { const u = $('#curUrl').value.trim(); if (!u) return; S.urls.push({ title: '', url: u }); save(); render('urls'); };
  },
  perf(root) {
    root.querySelectorAll('button[data-open]').forEach(b => b.onclick = () => N.openSettings(b.dataset.open));
    const preset = (memSave, keepScreen) => { S.memSave = memSave; S.keepScreen = keepScreen; save(); render('perf'); applyLayout(); toast('已套用'); };
    $('#pSave').onclick = () => preset(true, false);
    $('#pBal').onclick = () => preset(true, true);
    $('#pFast').onclick = () => preset(false, true);
    $('#exitApp').onclick = async () => { if (await confirmBox('結束 GridDeck？（自動點擊會停止）', '結束')) { if (running) await stop(); saveNow(); N.exit(); } };
  },
  test() {
    const slot = () => Math.max(0, (parseInt($('#tSlot').value, 10) || 1) - 1);
    const out = (t) => { $('#tOut').textContent = t; };
    $('#tOpen').onclick = () => { const s = slot(); N.open(s, $('#tProf').value.trim() || 'test', $('#tUrl').value.trim(), !!S.desktop); live[s] = '(測試)'; out(`第 ${s + 1} 格開啟中…（${S.desktop ? '電腦版' : '手機版'}網頁）`); };
    $('#tFocus').onclick = () => { focused = slot(); N.focus(focused); closePanel(); $('#bUnfocus').style.display = ''; };
    $('#tReload').onclick = () => N.reload(slot());
    $('#tClose').onclick = () => closeSlot(slot());
    $('#tTap').onclick = () => { N.tapOnce(slot(), -1, -1); out('已送出點擊（格子正中間）'); };
    $('#tTap20').onclick = () => {
      N.run(JSON.stringify({ slot: slot(), tag: 'test', rounds: 1, steps: [{ mode: 'repeat', dx: -1, dy: -1, count: 20, interval: 0.1, enabled: true }] }));
      out('連點 20 下中…看右上角 COUNT 有沒有加 20、遊戲有沒有反應');
    };
    const ev = (js) => { const id = 'e' + Date.now(); evalCb[id] = (r) => out(r); N.evalIn(slot(), js, id); };
    $('#tUA').onclick = () => ev('navigator.userAgent + "  ｜ 寬 " + innerWidth + " × 高 " + innerHeight');
    $('#tTitle').onclick = () => ev('document.title + "  ｜ " + location.host');
    const rl = () => { $('#tLogs').textContent = N.logs() || '（今天還沒有記錄）'; };
    $('#tLog').onclick = rl; rl();
    $('#tLogSave').onclick = () => {
      const d = new Date(); const name = `GridDeck記錄_${d.getMonth() + 1}${String(d.getDate()).padStart(2, '0')}_${String(d.getHours()).padStart(2, '0')}${String(d.getMinutes()).padStart(2, '0')}.txt`;
      const where = N.exportFile(name, N.logs() || '');
      toast(where ? `已存到 ${where}` : '存檔失敗');
    };
  },
  update() {
    $('#uCheck').onclick = () => { $('#uOut').textContent = '檢查中…'; N.checkUpdate(); };
    $('#bkExport').onclick = () => {
      const data = JSON.parse(JSON.stringify(S)); data.wasRunning = false;
      const name = `GridDeck平板備份_${new Date().toISOString().slice(0, 10)}.json`;
      const where = N.exportFile(name, JSON.stringify(data, null, 2));
      toast(where ? `已存到 ${where}` : '備份失敗');
    };
    $('#bkImport').onclick = () => N.importFile();
  },
};

// 「位置」為 -1 的點＝格子正中間（測試工具用）：原生那邊照右下角算，這裡換算
// （原生不知道格子大小，所以中間點用一個大約值：格子寬高一半）
let cellDp = { w: 400, h: 300 };
window.addEventListener('message', () => {});
const _run = N.run.bind(N);
N.run = function (spec) {
  try {
    const o = JSON.parse(spec);
    (o.steps || []).forEach(s => { if (s.dx < 0) s.dx = cellDp.w / 2; if (s.dy < 0) s.dy = cellDp.h / 2; });
    spec = JSON.stringify(o);
  } catch (e) {}
  return _run(spec);
};
const _tap = N.tapOnce.bind(N);
N.tapOnce = (slot, dx, dy) => _tap(slot, dx < 0 ? cellDp.w / 2 : dx, dy < 0 ? cellDp.h / 2 : dy);
const _on = window.onNative;
window.onNative = function (type, d) { if (type === 'layout' && d.w > 0 && d.h > 0) { cellDp = { w: d.w, h: d.h }; if (!S.posRef) { S.posRef = cellDp; save(); } else if (posOn) drawMarkers(); } return _on(type, d); };

function onUpdateInfo(d) {
  const el = $('#uOut');
  if (!el) {
    if (d.ok && d.newer) {
      // 設定一次就好：沒在跑、而且不用換 App 的更新，就自動更新介面
      if (!d.needApk && S.autoUpdate && !running && d.web) { toast(`自動更新到 V${d.version}…`); saveNow(); N.applyUpdate(d.web); }
      else toast(`有新版 V${d.version}，到「⚙ 設定 → ☁ 更新與備份」更新`);
    }
    return;
  }
  if (!d.ok) { el.textContent = d.msg; return; }
  if (!d.newer) { el.innerHTML = `已經是最新版（V${esc(d.current)}）`; return; }
  if (d.needApk) {
    el.innerHTML = `有新版 V${esc(d.version)}，這次要換新的 App（直接蓋過去，設定和登入都不會掉）。<div class="row"><button id="uApk" class="primary">⬇ 下載並安裝</button></div>`;
    $('#uApk').onclick = async () => {
      if (!d.apk) { N.openUrl(d.page); return; }
      if (running && !(await confirmBox('自動點擊會停止，裝好再按開始。要更新嗎？', '更新'))) return;
      if (running) await stop();
      saveNow(); el.textContent = '準備下載…';
      if (typeof window.GDN !== 'undefined' && typeof window.GDN.installApk === 'function') N.installApk(d.apk); else N.openUrl(d.apk);
    };
  } else {
    el.innerHTML = `有新版 V${esc(d.version)}，可以直接更新（不用重裝）。<div class="row"><button id="uWeb" class="primary">立刻更新</button></div>`;
    $('#uWeb').onclick = async () => {
      if (running && !(await confirmBox('自動點擊會停止，更新完再按開始。要更新嗎？', '更新'))) return;
      if (running) await stop();
      saveNow(); el.textContent = '下載中…'; N.applyUpdate(d.web);
    };
  }
}

async function doImport(text) {
  let o; try { o = JSON.parse(text); } catch (e) { toast('這個檔案不是 GridDeck 備份'); return; }
  if (!o || !Array.isArray(o.accounts)) { toast('這個檔案不是 GridDeck 備份'); return; }
  if (!(await confirmBox(`匯入備份？（${o.accounts.length} 個帳號）目前的設定會被取代。`, '匯入'))) return;
  if (running) await stop();
  N.save('state', JSON.stringify(o));
  S = load(); applyLayout(); refreshBar(); toast('已匯入');
  if (panelOpen) render(lastTab);
}

/** 主控列往下移，避開平板的狀態列（時間、電量那一條），才按得到按鈕 */
function applyTopPad() {
  const auto = (+INFO.shell || 0) >= 5 ? 0 : 32;   // 舊版 App（外殼 4 以前）會被狀態列壓到，先往下移 32
  const pad = Math.max(0, Math.min(80, S.topPad == null || S.topPad === '' ? auto : +S.topPad || 0));
  document.documentElement.style.setProperty('--top', pad + 'px');
  N.bar(52 + pad);
}

// ============================================================ 啟動
function boot() {
  applyTopPad();
  N.engine(S.engine || 'gecko');
  N.autoplay(S.autoPlay !== false);
  applyLayout(!!S.autoOpen);
  refreshBar();
  refreshMem();
  setInterval(refreshMem, 5000);
  setInterval(watchdog, 20000);
  setInterval(scheduleTick, 20000);
  setInterval(() => { if (running) updateProgress(true); }, 5000);
  N.autoStart(!!S.autoStart);
  setTimeout(() => N.checkUpdate(), 15000);
  setInterval(() => { if (!running) N.checkUpdate(); }, 6 * 3600 * 1000);
  log(`介面啟動 V${INFO.web}`);
  if (S.autoResume && S.wasRunning) {
    toast('上次還在跑，10 秒後自動接著跑（按 ■ 取消）');
    resumeTimer = setTimeout(() => { resumeTimer = 0; refreshBar(); if (S.wasRunning && !running) start(true); }, 10000);
    refreshBar();
  }
  else if (!S.url) setTimeout(() => openPanel('help'), 600);
}
boot();

// 點視窗外面（淡化的地方）＝關掉
$('#panel').onclick = (e) => { if (e.target.id === 'panel') closePanel(); };
$('#modal').onclick = (e) => { if (e.target.id === 'modal') { const b = $('#mBtns button'); if (b) b.click(); } };
