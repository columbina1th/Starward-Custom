'use strict';

const EXCLUDED = new Set([
  'EndfieldGachaAuth', 'PassportUserInfo', 'GameRecordUser', 'GameRecordRole',
  'GameAccount', 'CacheEntry', 'KVT', 'Setting', 'sqlite_sequence'
]);
const PK_FALLBACK = {
  GachaLogUrl: ['GameBiz', 'Uid'],
  GenshinGachaItem: ['Uid', 'Id'],
  StarRailGachaItem: ['Uid', 'Id'],
  ZZZGachaItem: ['Uid', 'Id'],
  EndfieldAccountRecord: ['AccountKey', 'RecordType', 'Id']
};
const GACHA_TABLES = new Set(['GenshinGachaItem', 'StarRailGachaItem', 'ZZZGachaItem', 'EndfieldGachaItem']);
const GAMES = [
  // types 决定卡池按钮与统计的显示顺序（限定池在前）；fetchTypes 保留全量，更新抽卡记录不受显示顺序影响
  // accent 为电脑端从当前游戏背景图取色的结果，bg 为电脑端当前使用的同款背景图，手机端按 AccentColorHelper 同款公式派生各控件颜色
  { key: 'hk4e', label: '原神', fullName: '原神', icon: 'game_ys.png', bg: 'bg_ys.jpg', accent: '#415E83', table: 'GenshinGachaItem', prefix: 'https://public-operation-hk4e.mihoyo.com/gacha_info/api/getGachaLog', types: [301, 302, 500, 200], fetchTypes: [100, 200, 301, 302, 400, 500], keyName: 'gacha_type', site: 'https://ys.mihoyo.com/', packages: ['com.miHoYo.Yuanshen', 'com.miHoYo.GenshinImpact', 'com.miHoYo.ys.bilibili'] },
  { key: 'hkrpg', label: '崩铁', fullName: '崩坏：星穹铁道', icon: 'game_sr.png', bg: 'bg_sr.jpg', accent: '#5864B0', table: 'StarRailGachaItem', prefix: 'https://public-operation-hkrpg.mihoyo.com/common/hkrpg_gacha_record/api/getGachaLog', types: [11, 12, 21, 1], fetchTypes: [1, 2, 11, 12, 21, 22], keyName: 'gacha_type', site: 'https://sr.mihoyo.com/', packages: ['com.miHoYo.hkrpg', 'com.miHoYo.hkrpg.bilibili'] },
  { key: 'nap', label: '绝区零', fullName: '绝区零', icon: 'game_zzz.png', bg: 'bg_zzz.jpg', accent: '#3F557E', table: 'ZZZGachaItem', prefix: 'https://public-operation-nap.mihoyo.com/common/gacha_record/api/getGachaLog', types: [2, 3, 1, 5], fetchTypes: [1, 2, 3, 5, 102, 103], keyName: 'real_gacha_type', site: 'https://zzz.mihoyo.com/', packages: ['com.miHoYo.Nap', 'com.mihoyo.nap.bilibili'] },
  // 终末地由手机端本机登录鹰角账号更新，或由电脑端扫码登录后同步过来；types 为统计卡顺序
  { key: 'endfield', label: '终末地', fullName: '明日方舟：终末地', icon: 'game_endfield.png', bg: 'bg_endfield.jpg', accent: '#AA7D55', table: 'EndfieldGachaItem', prefix: '', types: ['limited_char', 'limited_weapon', 'rerun', 'standard_char', 'standard_weapon', 'beginner'], keyName: '', site: 'https://endfield.hypergryph.com/', packages: ['com.hypergryph.endfield'] }
];
// 与电脑端 GameNoticeClient.GetGameNoticeUrl 同源：官方公告网页地址（lang=zh-cn，无角色 UID 时兜底 100000000）
function noticeUrl(key) {
  const uid = '100000000', lang = 'zh-cn';
  const base = {
    hk4e: `https://sdk.mihoyo.com/hk4e/announcement/index.html?auth_appid=announcement&authkey_ver=1&bundle_id=hk4e_cn&channel_id=1&game=hk4e&game_biz=hk4e_cn&lang=${lang}&level=60&platform=pc&region=cn_gf01&sdk_presentation_style=fullscreen&sdk_screen_transparent=true&sign_type=2&uid=${uid}`,
    hkrpg: `https://sdk.mihoyo.com/hkrpg/announcement/index.html?auth_appid=announcement&authkey_ver=1&bundle_id=hkrpg_cn&channel_id=1&game=hkrpg&game_biz=hkrpg_cn&lang=${lang}&level=70&platform=pc&region=prod_gf_cn&sdk_presentation_style=fullscreen&sdk_screen_transparent=true&sign_type=2&uid=${uid}`,
    nap: `https://sdk.mihoyo.com/nap/announcement/index.html?auth_appid=announcement&authkey_ver=1&bundle_id=nap_cn&channel_id=1&font_option=light&game=nap&game_biz=nap_cn&lang=${lang}&level=60&platform=pc&region=prod_gf_cn&sdk_presentation_style=fullscreen&sdk_screen_transparent=true&sign_type=2&uid=${uid}&version=2.33`,
    endfield: `https://sdk.mihoyo.com/hyg/announcement/index.html?auth_appid=announcement&authkey_ver=1&bundle_id=hyg_cn&channel_id=1&game=hyg&game_biz=hyg_cn&lang=${lang}&level=1&platform=pc&region=prod_gf_cn&sdk_presentation_style=fullscreen&sdk_screen_transparent=true&sign_type=2&uid=${uid}`
  };
  return base[key] || '';
}
// 与电脑端 AccentColorHelper.ColorMix 同源：input*percent + blend*(1-percent)
function mixHex(input, blend, percent) {
  const c = h => [parseInt(h.slice(1, 3), 16), parseInt(h.slice(3, 5), 16), parseInt(h.slice(5, 7), 16)];
  const a = c(input), b = c(blend);
  return '#' + [0, 1, 2].map(i => Math.round(a[i] * percent + b[i] * (1 - percent)).toString(16).padStart(2, '0')).join('').toUpperCase();
}
function hexRgb(h) {
  return [parseInt(h.slice(1, 3), 16), parseInt(h.slice(3, 5), 16), parseInt(h.slice(5, 7), 16)];
}
// 按当前游戏取色，复刻电脑端：侧栏=取色75%+深灰25%，主按钮=取色40%+白60%，卡片/顶栏=取色微染半透明
function applyAccent(gameKey) {
  const g = GAMES.find(x => x.key === gameKey) || GAMES[0];
  const accent = g.accent;
  const s = document.documentElement.style;
  s.setProperty('--accent', accent);
  s.setProperty('--accent-rgb', hexRgb(accent).join(','));
  s.setProperty('--sidebar', mixHex(accent, '#404040', 0.75));
  s.setProperty('--btn-fill', mixHex(accent, '#FFFFFF', 0.4));
  s.setProperty('--btn-ink', (hexRgb(mixHex(accent, '#FFFFFF', 0.4))[0] * 0.299 + hexRgb(mixHex(accent, '#FFFFFF', 0.4))[1] * 0.587 + hexRgb(mixHex(accent, '#FFFFFF', 0.4))[2] * 0.114) > 150 ? '#1B1C20' : '#FFFFFF');
  s.setProperty('--bg', mixHex(mixHex(accent, '#404040', 0.75), '#16181D', 0.72));
  s.setProperty('--bg-img', customBgs[gameKey] ? "url('" + customBgs[gameKey] + "')" : "url('" + g.bg + "')");
  s.setProperty('--card', 'rgba(' + hexRgb(mixHex(accent, '#2C2C2C', 0.35)).join(',') + ',0.52)');
  s.setProperty('--card2', 'rgba(' + hexRgb(mixHex(accent, '#2C2C2C', 0.35)).join(',') + ',0.78)');
  s.setProperty('--chrome', 'rgba(' + hexRgb(mixHex(accent, '#404040', 0.75)).join(',') + ',0.72)');
}
// 与桌面端 CoreLang.zh-CN 完全一致的卡池名称
const GACHA_TYPE_NAMES = {
  hk4e: { 100: '新手祈愿', 200: '常驻祈愿', 301: '角色活动祈愿', 302: '武器活动祈愿', 400: '角色活动祈愿-2', 500: '集录祈愿' },
  hkrpg: { 1: '群星跃迁', 2: '始发跃迁', 11: '角色活动跃迁', 12: '光锥活动跃迁', 21: '角色联动跃迁', 22: '光锥联动跃迁' },
  nap: { 1: '常驻频段', 2: '独家频段', 3: '音擎频段', 5: '邦布频段', 102: '独家重映', 103: '音擎回响' },
  endfield: { limited_char: '特许寻访', limited_weapon: '限定武器申领', rerun: '重构寻访', standard_char: '基础寻访', standard_weapon: '常驻武器申领', beginner: '启程寻访' }
};
const GACHA_INFO = {
  hk4e: { table: 'GenshinGachaInfo', key: 'Id', icon: 'Icon' },
  hkrpg: { table: 'StarRailGachaInfo', key: 'ItemId', icon: 'IconUrl' },
  nap: { table: 'ZZZGachaInfo', key: 'Id', icon: 'Icon' },
  endfield: { table: 'EndfieldGachaInfo', key: 'ItemId', icon: 'Icon', extra: 'RecordType' }
};

const EF = {
  domain: 'hypergryph.com',
  appCode: 'be36d44aa36bfb5b',
  ua: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.6422.112 Safari/537.36',
  poolNames: {
    E_CharacterGachaPoolType_Special: '特许寻访',
    E_CharacterGachaPoolType_Rerun: '重构寻访',
    E_CharacterGachaPoolType_Joint: '辉光庆典',
    E_CharacterGachaPoolType_Standard: '基础寻访',
    E_CharacterGachaPoolType_Beginner: '启程寻访'
  }
};

let store = { schema: 2, tables: {}, hashes: {} };
let dataVersion = 0; // 数据发生变化时递增，用于让抽卡统计缓存失效
let config = null, prefs = {}, auth = {}, serverUrl = '', tab = 'game', view = 'launch', modal = '', curGame = 'hk4e', curPool = 0, cardRanks = {};
let noticeGroup = 0, bannerIdx = 0, settingPage = 1;
let installedGames = {}, customBgs = {}, allApps = [];
const launchCfg = () => {
  prefs.launch = prefs.launch || {};
  return prefs.launch;
};
let efBusy = false;
let updating = false;
let cbSeq = 1;
const pending = new Map();
window.__bridgeCallback = function (id, obj) {
  const p = pending.get(id);
  if (p) { pending.delete(id); p(obj); }
};
function call(name, ...args) {
  return new Promise((resolve, reject) => {
    const id = cbSeq++;
    pending.set(id, r => {
      let obj = r;
      if (typeof obj === 'string') { try { obj = JSON.parse(obj); } catch (_) {} }
      if (obj && obj.ok === false) reject(new Error(obj.error || 'bridge error'));
      else resolve(obj);
    });
    try { NativeBridge[name](id, ...args); }
    catch (e) { pending.delete(id); reject(e); }
  });
}
// 系统栏与手势条避让交给安卓原生窗口完成，网页不再自行加留白
const sha = s => NativeBridge.sha256Hex(s);
const savePrefs = () => NativeBridge.savePrefs(JSON.stringify(prefs));
const esc = s => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
const rowsOf = t => store.tables[t] || [];
// 抽卡记录按 Id 全局唯一；Uid=0 且与真实账号同 Id 的行是链接更新误写的重复行
function cleanGachaRows(name, rows) {
  if (!GACHA_TABLES.has(name) || !Array.isArray(rows)) return rows;
  // 终末地按账号+记录类型+序号去重，表里没有 Uid 列，不能套用米哈游三家的 Uid 过滤
  if (name === 'EndfieldGachaItem') {
    const seen = new Set();
    return rows.filter(r => {
      const k = `${r.AccountKey ?? ''}\u0001${r.RecordType ?? ''}\u0001${r.SeqId ?? ''}`;
      if (seen.has(k)) return false;
      seen.add(k); return true;
    });
  }
  const seen = new Set();
  const out = [];
  for (const r of rows) {
    const u = String(r.Uid ?? '');
    if (!u || u === '0') continue;
    const k = strVal(r.Id);
    if (seen.has(k)) continue;
    seen.add(k); out.push(r);
  }
  for (const r of rows) {
    const u = String(r.Uid ?? '');
    if (u && u !== '0') continue;
    const k = strVal(r.Id);
    if (seen.has(k)) continue;
    seen.add(k); out.push(r);
  }
  return out;
}
// 链接里通常不带 uid，从链接表或已有抽卡记录推断真实账号 Uid
function realUidFor(game) {
  const urlRows = rowsOf('GachaLogUrl').filter(r => String(r.GameBiz) === game.key);
  for (let i = urlRows.length - 1; i >= 0; i--) {
    const u = String(urlRows[i].Uid ?? '');
    if (u && u !== '0') return u;
  }
  const cnt = new Map();
  for (const r of rowsOf(game.table)) {
    const u = String(r.Uid ?? '');
    if (u && u !== '0') cnt.set(u, (cnt.get(u) || 0) + 1);
  }
  let best = '', max = 0;
  for (const [u, c] of cnt) if (c > max) { best = u; max = c; }
  return best || '0';
}
function loadStore() {
  const s = NativeBridge.loadData();
  store = s ? JSON.parse(s) : { schema: 2, tables: {}, hashes: {} };
  store.tables = store.tables || {};
  dataVersion++;
}
function saveStore() { NativeBridge.saveData(JSON.stringify(store)); dataVersion++; }
function computeHashes() {
  const h = {};
  for (const [t, rows] of Object.entries(store.tables)) h[t] = sha(JSON.stringify(rows));
  return h;
}
function buildPayload() {
  return { schema: 2, device: NativeBridge.deviceName(), ts: Date.now(), ddl: {}, hashes: computeHashes(), tables: store.tables };
}
function rowKey(row, pk) {
  if (pk.length) return pk.map(c => String(row[c] ?? '')).join('\u0001');
  return JSON.stringify(row);
}
function applyRemote(remote, baseline) {
  let changed = false;
  for (const [name, remoteRows] of Object.entries(remote.tables || {})) {
    if (EXCLUDED.has(name)) continue;
    const localRows = store.tables[name] || [];
    // 抽卡链接及其入库时间完全以电脑端为准；按每个 (游戏, UID) 独立比对 authkey 变化并清过期标记
    // 游戏 WebCache 截取出的整串链接尾部长度会变动，只比对 authkey 才能避免误判换新链接
    if (name === 'GachaLogUrl') {
      const identityOf = u => {
        const s = String(u || '');
        const ts = s.match(/[?&]timestamp=(\d+)/);
        const gid = s.match(/[?&]gacha_id=([^&\s"\x00]+)/);
        const ak = s.match(/[?&]authkey=([^&\s"\x00]+)/);
        const prefix = ak && ak[1].length >= 32 ? ak[1].slice(0, 96) : '';
        if (!ts && !gid && !prefix) return s;
        return `${ts ? ts[1] : ''}|${gid ? gid[1] : ''}|${prefix}`;
      };
      const urlOf = rows => Object.fromEntries((rows || [])
        .filter(r => r && r.GameBiz != null)
        .map(r => [`${r.GameBiz}:${r.Uid ?? ''}`, identityOf(r.Url)]));
      const before = urlOf(localRows);
      const after = urlOf(remoteRows);
      for (const k of Object.keys({ ...before, ...after })) {
        if (before[k] !== after[k]) {
          const i = k.indexOf(':');
          delete expireCalib[expireKey(k.slice(0, i), k.slice(i + 1))];
        }
      }
      if (JSON.stringify(localRows) !== JSON.stringify(remoteRows)) {
        store.tables[name] = remoteRows; changed = true;
      }
      continue;
    }
    const lh = sha(JSON.stringify(localRows));
    const rh = remote.hashes?.[name] || sha(JSON.stringify(remoteRows));
    const base = baseline[name];
    if (lh === rh) continue;
    if (lh === base) { store.tables[name] = remoteRows; changed = true; continue; }
    if (rh === base) continue;
    const pk = (remote.pk || {})[name] || PK_FALLBACK[name] || [];
    const seen = new Set(localRows.map(r => rowKey(r, pk)));
    const extra = remoteRows.filter(r => !seen.has(rowKey(r, pk)));
    if (extra.length) { store.tables[name] = localRows.concat(extra); changed = true; }
  }
  for (const name of Object.keys(store.tables)) {
    const cleaned = cleanGachaRows(name, store.tables[name]);
    if (cleaned !== store.tables[name]) { store.tables[name] = cleaned; changed = true; }
  }
  saveStore();
  return changed;
}

function toast(msg) {
  document.querySelectorAll('.toast').forEach(x => x.remove());
  const d = document.createElement('div');
  d.className = 'toast'; d.textContent = msg;
  document.body.appendChild(d);
  setTimeout(() => d.remove(), 3200);
}
// 更新记录期间即时改变按钮和状态文字，点击后立刻可见反馈
let updateStatusText = '';
function setUpdateBusy(busy, text) {
  if (busy) updateStatusText = text || '正在读取记录…';
  const btn = document.getElementById('btnUpdateRecords');
  if (btn) {
    btn.disabled = busy;
    btn.textContent = busy ? '更新中…' : '更新记录';
  }
  const st = document.getElementById('expireText');
  if (!st) return;
  if (busy) {
    if (st._originHtml == null) st._originHtml = st.innerHTML;
    st.textContent = text || '正在读取记录…';
  } else if (st._originHtml != null) {
    st.innerHTML = st._originHtml;
    st._originHtml = null;
  }
}
// 链接本身不携带可读的到期时刻：URL 里的 timestamp 不是 authkey 的有效期起点，
// authkey 是服务端加密串，官方接口也不返回到期时间。因此以链接入库时间为起点 + 24 小时估算，
// 报 Authkey Timeout 立即标过期；只有链接内容真正变化时才刷新入库时间，
// 单纯点「更新记录」沿用旧链接不会重置剩余有效期。
const expireCalib = {};
function expireKey(biz, uid) {
  return `${biz || ''}:${uid ?? ''}`;
}
function isAuthkeyInvalid(data) {
  const code = Number(data?.retcode);
  const msg = String(data?.message || '');
  return code === -101 || /authkey.*(timeout|expire|invalid)|authkey\s*超时|链接已过期|登录已过期/i.test(msg);
}
function remainText(timeStr, url, biz, uid) {
  if (biz && expireCalib[expireKey(biz, uid)]) return '链接已过期';
  let start = null;
  if (timeStr) {
    const t = new Date(String(timeStr).replace(' ', 'T')).getTime();
    if (t) start = t;
  }
  if (!start && url) {
    const m = String(url).match(/[?&]timestamp=(\d+)/);
    if (m) { const ts = Number(m[1]); if (ts > 0) start = ts * 1000; }
  }
  if (!start) return '有效期未知';
  const left = start + 24 * 3600 * 1000 - Date.now();
  if (left <= 0) return '链接已过期';
  const days = Math.floor(left / 86400000);
  const hours = Math.floor(left % 86400000 / 3600000);
  const minutes = Math.floor(left % 3600000 / 60000);
  if (days > 0) return `还剩 ${days} 天 ${hours} 小时`;
  if (hours > 0) return `还剩 ${hours} 小时 ${minutes} 分`;
  return `还剩 ${minutes} 分`;
}
function currentGameUrl(g) {
  const rows = rowsOf('GachaLogUrl').filter(r => r.GameBiz === g.key);
  // 多 UID 时链接与抽卡统计必须对应同一个账号
  const uid = realUidFor(g);
  const exact = uid ? rows.find(r => String(r.Uid ?? '') === uid) : null;
  if (exact) return exact;
  rows.sort((a, b) => String(b.Time || '').localeCompare(String(a.Time || '')));
  return rows[0] || null;
}
function expireHtml(g) {
  const r = g.key === 'endfield' ? null : currentGameUrl(g);
  const text = g.key === 'endfield' ? '终末地无需链接' : (r ? remainText(r.Time, r.Url, g.key, r.Uid) : '暂无链接');
  const kind = text === '链接已过期' ? 'err' : (text.startsWith('还剩') ? 'ok' : '');
  return `<div class="status ${kind}" id="expireText">${kind ? `<span class="dot ${kind}"></span>` : ''}${esc(text)}</div>`;
}
function refreshExpireText() {
  if (updating) return;
  const el = document.getElementById('expireText');
  if (!el) return;
  const g = GAMES.find(x => x.key === curGame);
  if (g) el.outerHTML = expireHtml(g);
}

// 地址可能自带访问码查询参数，把 API 路径插在查询串之前
function apiUrl(path) {
  const s = (serverUrl || '').trim().replace(/\/+$/, '');
  const q = s.indexOf('?');
  return q < 0 ? s + path : s.slice(0, q).replace(/\/+$/, '') + path + s.slice(q);
}
// 若地址漏了访问码（网关会返回无说明的 403），自动切回内置公网地址
function ensureServerUrl() {
  const s = (serverUrl || '').trim();
  const def = String(config?.serverUrl || '').trim();
  if (def && (!s || !s.includes('sharecode='))) {
    serverUrl = def;
    if (typeof prefs === 'object' && prefs) { prefs.serverUrl = def; savePrefs(); }
    return true;
  }
  return false;
}
function httpError(status, body, raw) {
  const msg = body?.message || body?.error || '';
  if (status === 403 || status === 404) return '服务地址或访问码不对（HTTP ' + status + '）';
  const detail = msg || String(raw || '').replace(/\s+/g, ' ').slice(0, 80);
  return detail ? detail + '（HTTP ' + status + '）' : 'HTTP ' + status;
}

async function api(method, path, body) {
  const headers = { 'Content-Type': 'application/json' };
  if (prefs.deviceId) {
    headers['X-Device-Id'] = prefs.deviceId;
    headers['X-Device-Token'] = prefs.deviceToken;
  }
  let res = await call('httpRequest', apiUrl(path), method, JSON.stringify(headers), body ? JSON.stringify(body) : '');
  if (res.status === 403 && ensureServerUrl()) {
    res = await call('httpRequest', apiUrl(path), method, JSON.stringify(headers), body ? JSON.stringify(body) : '');
  }
  let parsed = {};
  try { parsed = JSON.parse(res.body || '{}'); } catch (_) {}
  return { status: res.status, body: parsed };
}

// 服务端重启或设备令牌失效时，用本地配对码静默重新登记（保留同步基线）
async function repairDevice() {
  if (!prefs.code) return false;
  ensureServerUrl();
  const headers = { 'Content-Type': 'application/json' };
  let res = await call('httpRequest', apiUrl('/api/pair'), 'POST', JSON.stringify(headers),
    JSON.stringify({ code: prefs.code, deviceName: NativeBridge.deviceName() }));
  if (res.status === 403 && ensureServerUrl()) {
    res = await call('httpRequest', apiUrl('/api/pair'), 'POST', JSON.stringify(headers),
      JSON.stringify({ code: prefs.code, deviceName: NativeBridge.deviceName() }));
  }
  if (res.status !== 200) return false;
  const r = JSON.parse(res.body || '{}');
  if (!r.deviceId || !r.deviceToken) return false;
  prefs.deviceId = r.deviceId;
  prefs.deviceToken = r.deviceToken;
  prefs.version = r.version;
  savePrefs();
  return true;
}

let syncBusy = false;
async function syncNow(silent) {
  if (!prefs.code || syncBusy) return false;
  syncBusy = true;
  try {
    if (!prefs.deviceId && !await repairDevice()) return false;
    let changed = false, repaired = false;
    for (let attempt = 0; attempt < 4; attempt++) {
      const st = await api('GET', '/api/state');
      if (st.status === 401) {
        if (repaired || !await repairDevice()) throw new Error('重新连接失败，请检查配对码');
        repaired = true;
        continue;
      }
      if (st.status !== 200) throw new Error(st.body.message || '拉取状态失败');
      const baseline = prefs.baseline || {};
      if (st.body.blob) {
        const plain = await call('decrypt', prefs.code, st.body.blob);
        const remote = JSON.parse(plain.plain);
        if (applyRemote(remote, baseline)) changed = true;
      }
      const payload = buildPayload();
      const same = !!st.body.blob && Object.keys(payload.hashes).every(k => payload.hashes[k] === (baseline[k] || ''));
      if (!same) {
        const enc = await call('encrypt', prefs.code, JSON.stringify(payload));
        const put = await api('PUT', '/api/state', { baseVersion: st.body.version, blob: enc.blob });
        if (put.status === 409) { await sleep(150); continue; }
        if (put.status !== 200) throw new Error(put.body.message || '上传失败');
        prefs.version = put.body.version;
      } else {
        prefs.version = st.body.version;
      }
      prefs.baseline = payload.hashes;
      prefs.lastSync = Date.now();
      savePrefs();
      if (!silent) toast('同步完成');
      if (!silent || changed) render();
      return true;
    }
    if (!silent) toast('同步冲突，请再点一次同步');
    return false;
  } catch (e) {
    toast('同步失败：' + e.message);
    return false;
  } finally {
    syncBusy = false;
  }
}

async function pair(code) {
  const clean = code.trim().toUpperCase();
  if (clean.length < 4) { toast('配对码至少 4 位'); return; }
  try {
    ensureServerUrl();
    const headers = { 'Content-Type': 'application/json' };
    const doPair = async () => {
      const res = await call('httpRequest', apiUrl('/api/pair'), 'POST', JSON.stringify(headers),
        JSON.stringify({ code: clean, deviceName: NativeBridge.deviceName() }));
      let r = {};
      try { r = JSON.parse(res.body || '{}'); } catch (_) {}
      return { status: res.status, body: r, raw: String(res.body || '') };
    };
    let res = await doPair();
    if (res.status !== 200 && ensureServerUrl()) res = await doPair();
    if (res.status !== 200) throw new Error(httpError(res.status, res.body, res.raw));
    const r = res.body;
    prefs = { code: clean, serverUrl: serverUrl, deviceId: r.deviceId, deviceToken: r.deviceToken, baseline: {}, version: r.version,
      ui: { tab, view, curGame, curPool, settingPage } };
    savePrefs();
    await syncNow(true);
    render();
    toast('配对成功，已开始同步');
  } catch (e) {
    toast('配对失败：' + e.message);
  }
}

function apiForBiz(biz) {
  const g = GAMES.find(x => x.key === biz);
  return g ? g.prefix : '';
}
function authFromUrl(url) {
  const i = url.indexOf('?');
  if (i < 0) return '';
  return url.substring(i).replace('#/log', '');
}
function strVal(v) {
  if (v == null) return null;
  if (typeof v === 'object') return JSON.stringify(v);
  return String(v);
}
// 19 位 Id 用 BigInt 比较，避免 JS Number 丢精度
const idNum = v => { try { return BigInt(String(v ?? '')); } catch (_) { return null; } };
async function updateGachaFromUrl(url, biz) {
  const game = GAMES.find(x => x.key === biz);
  const prefix = game?.prefix || '';
  if (!prefix) { toast('终末地请点「更新记录」按钮登录鹰角账号后更新'); return; }
  const auth = authFromUrl(url);
  let urlUid = '';
  try { urlUid = new URL(url).searchParams.get('uid') || ''; } catch (_) {}
  const uid = (urlUid && urlUid !== '0') ? strVal(urlUid) : realUidFor(game);
  const existing = cleanGachaRows(game.table, rowsOf(game.table));
  let maxLocalId = null;
  for (const r of existing) {
    const n = idNum(r.Id);
    if (n !== null && (maxLocalId === null || n > maxLocalId)) maxLocalId = n;
  }
  const all = [];
  let readCount = 0;
  let authkeyDead = false;
  const fetchPoolType = async gt => {
    let endId = 0n;
    for (let page = 1; page <= 40; page++) {
      const reqUrl = `${prefix}${auth}&${game.keyName}=${gt}&page=${page}&size=20&end_id=${endId}`;
      const res = await call('httpRequest', reqUrl, 'GET', '{}', '');
      let data = {};
      try { data = JSON.parse(res.body || '{}'); } catch (_) {}
      if (data.retcode !== 0) {
        if (isAuthkeyInvalid(data)) { authkeyDead = true; expireCalib[expireKey(biz, uid)] = true; }
        break;
      }
      const list = data.data?.list || [];
      all.push(...list);
      readCount += list.length;
      setUpdateBusy(true, `正在读取… ${readCount} 条`);
      if (list.length < 20) break;
      // 增量停止：整页都是本地已有的旧记录就不再往前翻，避免每次全量拉历史
      const allOld = maxLocalId !== null && list.every(it => {
        const n = idNum(it.id);
        return n !== null && n <= maxLocalId;
      });
      if (allOld) break;
      const lastId = idNum(list[list.length - 1].id);
      if (lastId === null || (endId > 0n && lastId >= endId)) break;
      endId = lastId;
      await sleep(40);
    }
  };
  // 3 路并发拉取各卡池类型（Java 侧 HTTP 线程池为 4）
  const queue = [...(game.fetchTypes || game.types)];
  const errors = [];
  await Promise.all(Array.from({ length: Math.min(3, queue.length) }, async () => {
    while (queue.length) {
      const gt = queue.shift();
      try { await fetchPoolType(gt); } catch (e) { errors.push(e); }
    }
  }));
  if (errors.length) throw errors[0];
  if (authkeyDead) {
    render();
    toast(`${game.label}链接已过期，请在游戏内重开一次祈愿历史记录后更新`);
    return;
  }
  // 服务端确认链接可用时仅清除该账号的内存过期标记，不改写链接入库时间（倒计时起点不变）
  delete expireCalib[expireKey(biz, uid)];
  if (!all.length) { toast('未获取到记录，链接可能已过期或网络不同'); return; }
  setUpdateBusy(true, '正在整理记录…');
  const mapped = all.map(it => {
    const row = {
      Uid: uid, Id: strVal(it.id), Name: strVal(it.name), Time: strVal(it.time),
      ItemId: strVal(it.item_id), ItemType: strVal(it.item_type), RankType: strVal(it.rank_type),
      GachaType: strVal(it[game.keyName] || it.gacha_type), Count: strVal(it.count), Lang: strVal(it.lang || 'zh-cn')
    };
    if (game.table === 'StarRailGachaItem') row.GachaId = strVal(it.gacha_id);
    return row;
  });
  const seen = new Set(existing.map(r => strVal(r.Id)));
  const fresh = [];
  for (const r of mapped) {
    const k = strVal(r.Id);
    if (seen.has(k)) continue;
    seen.add(k); fresh.push(r);
  }
  store.tables[game.table] = existing.concat(fresh);
  saveStore();
  setUpdateBusy(true, '正在同步…');
  toast(`已写入 ${fresh.length} 条${game.label}新记录，正在同步…`);
  await syncNow(true);
  render();
  toast(`${game.label}记录已更新（新增 ${fresh.length} 条）`);
}

// ===== 终末地鹰角账号登录与寻访记录更新（照搬电脑端 EndfieldGachaService 的官方接口链路） =====
async function efHttp(method, url, body) {
  const headers = { 'User-Agent': EF.ua, 'Accept': 'application/json' };
  let text = '';
  if (body !== undefined && body !== null) {
    headers['Content-Type'] = 'application/json';
    text = typeof body === 'string' ? body : JSON.stringify(body);
  }
  const res = await call('httpRequest', url, method, JSON.stringify(headers), text);
  let data = {};
  try { data = JSON.parse(res.body || '{}'); } catch (_) {}
  if (res.status < 200 || res.status >= 300) throw new Error(`官方接口返回 HTTP ${res.status}`);
  return data;
}
function efStr(v, fallback) {
  if (v === undefined || v === null || v === '') return fallback === undefined ? '' : fallback;
  return String(v);
}
function efBool(v) { return v ? 1 : 0; }
function startEndfieldLogin() {
  return new Promise((resolve, reject) => {
    window.__endfieldLoginCallback = (token, err) => {
      window.__endfieldLoginCallback = null;
      if (token) resolve(token);
      else reject(new Error(err || '已取消登录'));
    };
    try { NativeBridge.startEndfieldLogin(); }
    catch (e) { window.__endfieldLoginCallback = null; reject(e); }
  });
}
// 定制增量：按账号 + 记录类型 + 卡池读取本地已入库的最大序号，翻页追上本地记录就停
function buildKnownEndfieldMaxSeq(accountKey) {
  const map = {};
  for (const r of rowsOf('EndfieldGachaItem')) {
    if (String(r.AccountKey) !== String(accountKey)) continue;
    const seq = Number(r.SeqId);
    if (!Number.isFinite(seq)) continue;
    const key = String(r.RecordType) === 'char'
      ? `char\u0001${r.PoolType || ''}` : `weapon\u0001${r.PoolId || ''}`;
    if (!(key in map) || seq > map[key]) map[key] = seq;
  }
  return map;
}
function getKnownEndfieldMaxSeq(map, recordType, param, pool) {
  let max = null;
  for (const pid of (param === 'pool_ids' ? String(pool).split(',') : [pool])) {
    const k = `${recordType}\u0001${String(pid).trim()}`;
    if (Object.prototype.hasOwnProperty.call(map, k) && (max === null || map[k] > max)) max = map[k];
  }
  return max;
}
async function efFetchPool(token, serverId, accountKey, recordType, param, pool, poolName, knownMaxSeqIds) {
  const out = [];
  const seenCursor = new Set();
  const knownMax = getKnownEndfieldMaxSeq(knownMaxSeqIds, recordType, param, pool);
  let cursor = null;
  for (let page = 1; page <= 300; page++) {
    const q = { lang: 'zh-cn', token, server_id: serverId, [param]: pool };
    if (cursor) q.seq_id = cursor;
    const url = `https://ef-webview.${EF.domain}/api/record/${recordType}?` + new URLSearchParams(q).toString();
    const resp = await efHttp('GET', url);
    const data = resp.data || {};
    const list = Array.isArray(data.list) ? data.list : [];
    if (!list.length) break;
    let lastSeq = '';
    let minSeq = null;
    for (const x of list) {
      const seqId = efStr(x.seqId);
      if (!seqId) continue;
      lastSeq = seqId;
      const seqNum = Number(seqId);
      if (Number.isFinite(seqNum)) minSeq = minSeq === null ? seqNum : Math.min(minSeq, seqNum);
      const isChar = recordType === 'char';
      const pid = efStr(x.poolId, param === 'pool_id' ? pool : '');
      const pname = efStr(x.poolName, param === 'pool_ids' ? pid : poolName);
      out.push({
        AccountKey: accountKey,
        RecordType: recordType,
        SeqId: seqId,
        ItemId: efStr(isChar ? x.charId : x.weaponId),
        ItemName: efStr(isChar ? x.charName : x.weaponName),
        ItemType: isChar ? '干员' : efStr(x.weaponType, '武器'),
        Rarity: Number(x.rarity || 0),
        IsNew: efBool(x.isNew),
        IsFree: isChar ? efBool(x.isFree) : 0,
        PoolId: pid,
        PoolName: pname,
        PoolType: isChar ? pool : '',
        GachaTime: efStr(x.gachaTs),
        IsSyntheticSeqId: 0
      });
    }
    // 定制增量：官方序号全局递增，本页最小序号已不超过本地最大序号就停止，后续都是旧记录
    if (!data.hasMore) break;
    if (knownMax !== null && minSeq !== null && minSeq <= knownMax) break;
    if (!lastSeq || seenCursor.has(lastSeq)) throw new Error(`${poolName} 寻访记录分页游标无效`);
    seenCursor.add(lastSeq);
    cursor = lastSeq;
    await sleep(80 + Math.floor(Math.random() * 80));
  }
  return out;
}
async function efFetchAllPools(token, serverId, accountKey) {
  const rows = [];
  const failed = [];
  const knownMaxSeqIds = buildKnownEndfieldMaxSeq(accountKey);
  const base = `https://ef-webview.${EF.domain}/api/record/`;
  const params = { lang: 'zh-cn', token, server_id: serverId };
  const qs = new URLSearchParams(params).toString();
  // 角色池：从官方 char/meta 读取当前全部标签，避免写死版本
  let charPools = [];
  try {
    const meta = await efHttp('GET', base + 'char/meta?' + qs);
    for (const tab of (meta.data?.tabs || [])) {
      const pt = efStr(tab.poolType || tab.pool_type);
      if (pt && !charPools.includes(pt)) charPools.push(pt);
    }
  } catch (_) { failed.push('角色池列表'); }
  if (!charPools.length) charPools = Object.keys(EF.poolNames);
  for (const pt of charPools) {
    const pname = EF.poolNames[pt] || pt;
    try {
      const r = await efFetchPool(token, serverId, accountKey, 'char', 'pool_type', pt, pname, knownMaxSeqIds);
      rows.push(...r);
    } catch (_) { failed.push(pname); }
  }
  // 武器池：从官方 weapon/pool 读取，重构申领合并到 pool_ids 一次翻完
  const weaponPools = [];
  const rerunIds = [];
  try {
    const wp = await efHttp('GET', base + 'weapon/pool?' + qs);
    const list = Array.isArray(wp.data) ? wp.data : (Array.isArray(wp.data?.list) ? wp.data.list : []);
    for (const p of list) {
      const pid = efStr(p.poolId || p.pool_id);
      if (!pid) continue;
      if (efStr(p.poolType || p.pool_type) === 'rerun' || pid.toLowerCase().includes('rerun_')) rerunIds.push(pid);
      else weaponPools.push(['pool_id', pid, efStr(p.poolName, pid)]);
    }
  } catch (_) { failed.push('武器池列表'); }
  if (rerunIds.length) weaponPools.push(['pool_ids', Array.from(new Set(rerunIds)).join(','), '重构申领']);
  for (const [param, pid, pname] of weaponPools) {
    try {
      const r = await efFetchPool(token, serverId, accountKey, 'weapon', param, pid, pname, knownMaxSeqIds);
      rows.push(...r);
    } catch (_) { failed.push(pname); }
  }
  return { rows, failed };
}
async function efUpdate(relLogin) {
  if (efBusy) return;
  efBusy = true;
  setUpdateBusy(true, '正在更新终末地…');
  try {
    let loginToken = auth.loginToken || '';
    if (relLogin || !loginToken) {
      toast('正在打开鹰角账号登录…');
      loginToken = await startEndfieldLogin();
    }
    const oauth = await efHttp('POST', `https://as.${EF.domain}/user/oauth2/v2/grant`,
      { token: loginToken, appCode: EF.appCode, type: 1 });
    if (Number(oauth.status) !== 0 || !oauth.data?.token) throw new Error('鹰角账号登录状态已失效，请重新登录');
    const oauthToken = oauth.data.token;

    const bl = await efHttp('GET',
      `https://binding-api-account-prod.${EF.domain}/account/binding/v1/binding_list?token=${encodeURIComponent(oauthToken)}&appCode=endfield`);
    if (Number(bl.status) !== 0) throw new Error('无法读取该鹰角账号的终末地角色');
    let account = null;
    for (const app of (bl.data?.list || [])) {
      if (efStr(app.appCode).toLowerCase() !== 'endfield') continue;
      for (const binding of (app.bindingList || [])) {
        const channel = efStr(binding.channelName);
        const cid = efStr(binding.channelMasterId);
        const official = !!binding.isOfficial;
        const bilibili = !official && (/bilibili|哔哩哔哩|b服/i.test(channel) || cid === '2');
        if (bilibili) continue;
        const uid = efStr(binding.uid);
        if (!uid) continue;
        for (const role of (binding.roles || [])) {
          const roleId = efStr(role.roleId);
          if (roleId) {
            account = { accountUid: uid, roleId, roleName: efStr(role.nickname || role.nickName), serverId: '1' };
            break;
          }
        }
        if (account) break;
      }
      if (account) break;
    }
    if (!account) throw new Error('该账号下没有可用的国服终末地角色');
    auth = { loginToken, ...account, updatedAt: Date.now() };
    NativeBridge.saveAuth(JSON.stringify(auth));

    const u8 = await efHttp('POST', `https://binding-api-account-prod.${EF.domain}/account/binding/v1/u8_token_by_uid`,
      { uid: account.accountUid, token: oauthToken });
    if (Number(u8.status) !== 0 || !u8.data?.token) throw new Error('无法刷新寻访授权，请重新登录');
    toast('正在拉取终末地寻访记录…');
    const { rows, failed } = await efFetchAllPools(u8.data.token, account.serverId, account.roleId);
    if (!rows.length) throw new Error('没有读取到寻访记录');
    const existing = cleanGachaRows('EndfieldGachaItem', rowsOf('EndfieldGachaItem'));
    const seen = new Set(existing.map(r => `${r.AccountKey}\u0001${r.RecordType}\u0001${r.SeqId}`));
    let fresh = 0;
    for (const r of rows) {
      const k = `${r.AccountKey}\u0001${r.RecordType}\u0001${r.SeqId}`;
      if (seen.has(k)) continue;
      seen.add(k); existing.push(r); fresh++;
    }
    store.tables['EndfieldGachaItem'] = existing;
    saveStore();
    toast(`已读取 ${rows.length} 条记录（新增 ${fresh} 条），正在同步…`);
    await syncNow(true);
    render();
    toast(`终末地记录已更新（新增 ${fresh} 条）${failed.length ? '，未读全：' + failed.join('、') : ''}`);
  } catch (e) {
    toast('终末地更新失败：' + e.message);
  } finally {
    efBusy = false;
    setUpdateBusy(false);
  }
}

// 顶栏外壳本身已是 .top，这里只填内容，避免双层边框和撑高
function renderTop() {
  return '<h1>Starward</h1>' + (prefs.code ? '<button class="btn" id="btnSync">同步</button>' : '');
}
// 顶栏下方：切换抽卡记录和启动界面（外壳已是 .view-switch，这里只填内部按钮）
function renderViewSwitch() {
  return `<button data-view="gacha" class="${view === 'gacha' ? 'active' : ''}">抽卡记录</button><button data-view="launch" class="${view === 'launch' ? 'active' : ''}">启动界面</button>`;
}
// 外壳已是 .nav，这里只填内部按钮
function renderNav() {
  const games = GAMES.map(g => `<button data-game="${g.key}" class="${tab === 'game' && curGame === g.key ? 'active' : ''}"><img class="nav-ic" src="${g.icon}" alt=""><span class="nav-label">${esc(g.fullName)}</span></button>`).join('');
  const setting = `<button data-tab="settings" class="${tab === 'settings' ? 'active' : ''}"><img class="nav-ic" src="icon_setting.png" alt=""><span class="nav-label">设置</span></button>`;
  return games + setting;
}
// 启动界面底部操作区：位置按草图（公告、启动设置、启动游戏），外壳已是 .launch-actions
function renderLaunchActions() {
  const showNotice = curGame !== 'endfield' && launchCfg().showNotice !== false;
  return `${showNotice ? `<button class="launch-square" id="btnNotice" aria-label="公告"><img src="icon_notice.png" alt=""></button>` : ''}
    <button class="launch-gear" id="btnLaunchSetting" aria-label="启动设置"><img src="icon_setting.png" alt=""></button>
    <button class="launch-start" id="btnStartGame">开始游戏</button>`;
}
function noticeGroups() {
  const d = (window.NOTICE_DATA || {})[curGame] || { banners: [], posts: [] };
  const order = ['POST_TYPE_ACTIVITY', 'POST_TYPE_ANNOUNCE', 'POST_TYPE_INFO'];
  const names = { POST_TYPE_ACTIVITY: '活动', POST_TYPE_ANNOUNCE: '公告', POST_TYPE_INFO: '资讯' };
  return order.map(t => ({ key: t, header: names[t], list: (d.posts || []).filter(p => p.type === t) }))
              .filter(g => g.list.length);
}
// 公告卡外形：对应电脑端 GameBannerAndPost（轮播图 + 活动/公告/资讯 + 右侧喇叭）
function renderNoticeModal() {
  const d = (window.NOTICE_DATA || {})[curGame] || { banners: [], posts: [] };
  const banners = d.banners || [];
  const groups = noticeGroups();
  if (!banners.length && !groups.length) return '';
  const gi = Math.min(noticeGroup, groups.length - 1);
  const group = groups[gi];
  const img = banners.length
    ? (bannerIdx === 0 && /^banner_(ys|sr|zzz)\.jpg$/.test((window.NOTICE_DATA || {})[curGame]?.bannerLocal || '')
        ? (window.NOTICE_DATA || {})[curGame].bannerLocal
        : (banners[bannerIdx % banners.length].url || ''))
    : '';
  const localBanners = { hk4e: 'banner_ys.jpg', hkrpg: 'banner_sr.jpg', nap: 'banner_zzz.jpg' };
  const shownImg = bannerIdx === 0 && localBanners[curGame] ? localBanners[curGame] : img;
  const rows = group ? group.list.map(p => `<div class="notice-row" data-open-url="${esc(p.link || '')}"><span class="notice-title">${esc(p.title)}</span><span class="notice-date">${esc(p.date)}</span></div>`).join('') : '';
  const bannerLink = banners.length ? (banners[bannerIdx % banners.length].link || '') : '';
  return `<div class="modal-mask"><div class="notice-card">
    ${banners.length ? `<div class="notice-banner"><img src="${esc(shownImg)}" alt="" data-open-url="${esc(bannerLink)}"><span class="notice-pips">${bannerIdx + 1}/${banners.length}</span></div>` : ''}
    <div class="notice-head"><div class="notice-tabs">${groups.map((g, i) => `<button data-ngroup="${i}" class="${i === gi ? 'active' : ''}">${g.header}</button>`).join('')}</div>
      <button class="dlg-close" id="btnCloseModal" aria-label="关闭">✕</button></div>
    <div class="notice-list">${rows || '<div class="empty">暂无公告</div>'}</div>
  </div></div>`;
}
function openExternal(url) {
  if (!url) return;
  if (window.NativeBridge && typeof NativeBridge.openUrl === 'function') NativeBridge.openUrl(url);
  else if (window.NativeBridge && typeof NativeBridge.openNotice === 'function') NativeBridge.openNotice(url);
}
// 读取本机应用列表；四个游戏的官服与渠道服包名优先级与原生端一致
// 同时加载完整第三方应用列表，供启动设置里挑包名直接使用，无需手动触发检测
async function refreshInstalledGames() {
  try {
    if (!window.NativeBridge || typeof NativeBridge.installedGames !== 'function') return installedGames;
    const obj = JSON.parse(NativeBridge.installedGames() || '{}');
    installedGames = obj && typeof obj === 'object' ? obj : {};
  } catch (_) { installedGames = {}; }
  try {
    const arr = JSON.parse(NativeBridge.allInstalledApps?.() || '[]');
    allApps = Array.isArray(arr) ? arr : [];
  } catch (_) { allApps = []; }
  return installedGames;
}
function currentLaunchTarget() {
  const g = GAMES.find(x => x.key === curGame) || {};
  const cfg = launchCfg();
  const info = installedGames[curGame] || {};
  const can = p => p && window.NativeBridge && typeof NativeBridge.isInstalled === 'function' ? !!NativeBridge.isInstalled(p) : !!p;
  const custom = cfg.customPkg && cfg.customPkg[curGame];
  if (custom && can(custom)) {
    const all = allApps.find(a => a.packageName === custom) || {};
    return { installed: true, packageName: custom, appName: all.appName || custom, versionName: all.versionName || '', custom: true, candidates: info.candidates || [] };
  }
  const cands = (info.candidates || []).filter(c => can(c.packageName));
  if (cands.length) {
    const best = cands[0];
    return { installed: true, packageName: best.packageName, appName: best.appName, versionName: best.versionName, custom: false, candidates: cands };
  }
  return { installed: false, packageName: '', appName: '', versionName: '', custom: false, candidates: [] };
}
async function startGame() {
  const g = GAMES.find(x => x.key === curGame) || {};
  await refreshInstalledGames();
  const t = currentLaunchTarget();
  const cfg = launchCfg();
  if (t.installed && t.packageName) {
    toast('正在启动 ' + (t.appName || g.fullName));
    NativeBridge.launchApp(t.packageName);
    if (Number(cfg.afterLaunch || 0) === 1 && NativeBridge.closeApp) {
      setTimeout(() => NativeBridge.closeApp(), 800);
    }
    return;
  }
  const mode = Number(cfg.notInstalled || 0);
  if (mode === 1) { toast('正在打开官网…'); openExternal(g.site); return; }
  if (mode === 2) { toast('当前未安装' + g.fullName); return; }
  modal = 'notInstalled'; render();
}
function renderNotInstalledModal() {
  const g = GAMES.find(x => x.key === curGame) || {};
  return `<div class="modal-mask"><div class="confirm-card">
    <div class="confirm-title">当前未安装游戏</div>
    <div class="muted">手机上还没有安装「${esc(g.fullName)}」，是否前往官网安装？</div>
    <div class="confirm-btns"><button class="set-btn" id="btnNotInstallNo">否</button><button class="set-btn accent" id="btnNotInstallYes">是，前往安装</button></div>
  </div></div>`;
}
function renderPickPackageModal() {
  const t = currentLaunchTarget();
  const list = allApps.map(a => `<button class="pkg-row ${a.packageName === t.packageName ? 'active' : ''}" data-pkg="${esc(a.packageName)}"><span>${esc(a.appName)}</span><small>${esc(a.packageName)}</small></button>`).join('');
  return `<div class="modal-mask"><div class="confirm-card">
    <div class="confirm-title">选择启动应用</div>
    <div class="muted">选择手机上要启动的游戏客户端</div>
    <div class="pkg-list">${list || '<div class="empty">未找到应用</div>'}</div>
    <div class="confirm-btns"><button class="set-btn" id="btnCloseModal">关闭</button></div>
  </div></div>`;
}
// 启动设置弹窗外形：按电脑端 GameLauncherSettingDialog 的 WinUI 3 视觉语言适配手机
// 亚克力圆角容器 + 左侧 NavigationView 竖排菜单 + 右上角 32×32 关闭钮 + 原生控件样式
function renderLauncherSettingModal() {
  const titles = ['基本信息', '启动设置', '自定义背景', '图形设置', '资源管理'];
  const g = GAMES.find(x => x.key === curGame) || {};
  const cfg = launchCfg();
  const t = currentLaunchTarget();
  const sw = (key, def) => `<button class="set-switch ${cfg[key] == null ? (def ? 'on' : '') : (cfg[key] ? 'on' : '')}" data-toggle="${key}" aria-label="开关"></button>`;
  const sel = (key, opts, def) => `<select class="set-field" data-setting="${key}">${opts.map((o, i) => `<option value="${i}" ${Number(cfg[key] == null ? def : cfg[key]) === i ? 'selected' : ''}>${o}</option>`).join('')}</select>`;
  const statusText = t.installed
    ? `已安装 · ${t.versionName || '版本未知'} · ${t.packageName}`
    : '当前未安装 · 点击「开始游戏」可前往官网安装';
  const permOk = NativeBridge.hasAppListPermission ? !!NativeBridge.hasAppListPermission() : true;
  const body = [
    `<div class="set-app"><img src="${esc(g.icon || 'game_ys.png')}" alt=""><span>${esc(g.fullName || '')}</span></div>
     <div class="set-path"><span>${esc(statusText)}</span></div>
     <div class="set-meta"><button class="set-btn link" data-action="redetect">重新检测</button><button class="set-btn link" data-action="open-site">前往官网</button>${t.installed ? '<button class="set-btn link" data-action="launch-now">启动游戏</button>' : ''}</div>
     <div class="set-line"><span>读取应用列表权限</span><button class="set-btn link" data-action="app-perm">${permOk ? '已开启' : '未开启 · 去开启'}</button></div>
     <div class="set-line"><span>显示游戏公告</span>${sw('showNotice', true)}</div>
     <div class="set-line"><span>禁用通知红点提醒</span>${sw('redDot', false)}</div>
     <div class="set-hint">命令行参数、重新定位与修复游戏属于电脑端启动设置，请在电脑上的 Starward 中调整。</div>`,
    `<label class="set-label">游戏启动后</label>
     ${sel('afterLaunch', ['不执行操作', '退出 Starward'], 0)}
     <label class="set-label">未安装游戏时</label>
     ${sel('notInstalled', ['询问是否前往安装', '直接打开官网', '仅提示未安装'], 0)}
     <label class="set-label">启动目标应用</label>
     <div class="set-path"><span>${esc(t.installed ? (t.appName + ' · ' + t.packageName) : '自动检测（当前未找到）')}</span></div>
     <div class="set-btns"><button class="set-btn accent" data-action="pick-package">选择应用</button>${t.custom ? '<button class="set-btn" data-action="reset-package">恢复自动</button>' : ''}</div>
     <div class="set-hint">使用 CMD 启动、自定义启动程序属于电脑端功能，手机端直接调用系统已安装的游戏应用。</div>`,
    `<div class="set-h2">自定义游戏背景</div>
     <div class="set-hint">从手机相册选一张图片，作为当前游戏的启动界面背景。</div>
     <div class="set-btns"><button class="set-btn accent" data-action="pick-bg">选择图片</button><button class="set-btn" data-action="reset-bg">恢复默认</button></div>
     <div class="set-hint">当前：${customBgs[curGame] ? '已使用自定义背景' : '默认官方背景'}</div>`,
    `<div class="set-h2">图形设置</div>
     <div class="set-hint">渲染模式（自动 / DX11 / DX12）、HDR 与帧率属于电脑端图形设置，需要修改电脑上的 Starward。</div>`,
    `<div class="set-h2">资源管理</div>
     <div class="set-hint">过场动画资源管理属于电脑端功能，手机端无需设置。</div>`
  ];
  return `<div class="modal-mask"><div class="setting-card">
    <button class="dlg-close" id="btnCloseModal" aria-label="关闭">✕</button>
    <div class="dlg-nav">
      <div class="dlg-pane-head">游戏设置</div>
      <div class="dlg-menu">${titles.map((t, i) => `<button data-spage="${i}" class="${i === settingPage ? 'active' : ''}">${t}</button>`).join('')}</div>
    </div>
    <div class="dlg-content">${body[settingPage]}</div>
  </div></div>`;
}
// 19 位 Id 只做字符串数值比较，避免 JS Number 丢精度
const cmpId = (x, y) => {
  const a = String(x ?? ''), b = String(y ?? '');
  return a.length !== b.length ? a.length - b.length : (a < b ? -1 : a > b ? 1 : 0);
};
// 绝区零数据库 RankType 为 2/3/4（B/A/S），桌面端 ZZZGachaService 按 4→5★、3→4★、2→3★ 统计
const rankOf = (gameKey, r) => {
  const v = Number(r.RankType ?? r.Rarity) || 3;
  return gameKey === 'nap' ? v + 1 : v;
};

function iconMapOf(game) {
  const meta = GACHA_INFO[game.key];
  const map = new Map();
  if (meta) {
    for (const info of rowsOf(meta.table)) {
      const k = meta.extra ? `${info[meta.extra]}|${info[meta.key]}` : String(info[meta.key]);
      if (info[meta.icon]) map.set(k, info[meta.icon]);
    }
  }
  return map;
}
function iconFinder(game, iconMap) {
  const meta = GACHA_INFO[game.key];
  return r => {
    if (!meta) return '';
    const k = meta.extra ? `${r[meta.extra]}|${r.ItemId}` : String(r.ItemId);
    return iconMap.get(k) || '';
  };
}
// 与桌面端 GachaLogService.GetGachaLogItemEx / GetGachaTypeStats 逐行一致
function buildGachaStats(game) {
  if (game.key === 'endfield') return buildEndfieldStats(game);
  const uid = realUidFor(game);
  const all = cleanGachaRows(game.table, rowsOf(game.table))
    .filter(r => String(r.Uid ?? '') === uid)
    .sort((a, b) => cmpId(a.Id, b.Id));

  const iconOf = iconFinder(game, iconMapOf(game));

  const stats = [];
  for (const type of game.types) {
    // GenshinGachaService.GetGachaLogItemsByQueryType：301 组包含 301 与 400
    const list = (game.key === 'hk4e' && type === 301)
      ? all.filter(x => Number(x.GachaType) === 301 || Number(x.GachaType) === 400)
      : all.filter(x => Number(x.GachaType) === type);
    if (!list.length) continue;

    // GetGachaLogItemEx：Index 与初始 Pity 按 5★ 重置
    let index = 0, pity = 0;
    for (const it of list) {
      it.Index = ++index;
      it.Pity = ++pity;
      if (rankOf(game.key, it) === 5) pity = 0;
    }
    const count = list.length;
    const count5 = list.filter(x => rankOf(game.key, x) === 5).length;
    const count4 = list.filter(x => rankOf(game.key, x) === 4).length;
    const count3 = list.filter(x => rankOf(game.key, x) === 3).length;
    let pity5 = list[count - 1].Pity;
    if (rankOf(game.key, list[count - 1]) === 5) pity5 = 0;
    const average5 = count5 ? (count - pity5) / count5 : 0;

    // GetGachaTypeStats：4★ 行的 Pity 按 4★ 重置覆盖
    let pity4 = 0;
    for (const it of list) {
      pity4++;
      if (rankOf(game.key, it) === 4) { it.Pity = pity4; pity4 = 0; }
    }
    let last4 = -1;
    for (let i = count - 1; i >= 0; i--) if (rankOf(game.key, list[i]) === 4) { last4 = i; break; }
    const pity4Now = count - 1 - last4;

    const list5 = list.filter(x => rankOf(game.key, x) === 5).reverse();
    const list4 = list.filter(x => rankOf(game.key, x) === 4).reverse();
    const skipPityRow = (game.key === 'hk4e' && type === 100 && count === 20)
      || (game.key === 'hkrpg' && type === 2 && count === 50);
    if (!skipPityRow) {
      list5.unshift({ Name: '已垫', Pity: pity5, GachaType: type, isPity: true });
      list4.unshift({ Name: '已垫', Pity: pity4Now, GachaType: type, isPity: true });
    }
    for (const it of list5.concat(list4)) it.Icon = iconOf(it);
    stats.push({
      type, text: GACHA_TYPE_NAMES[game.key]?.[type] || '', count,
      rankHi: 5, rankLo: 4, rankLowest: 3,
      count5, count4, count3, pity5, pity4: pity4Now, average5,
      countHi: count5, countLo: count4, countLowest: count3, avgHi: average5,
      startTime: list[0].Time || '', endTime: list[count - 1].Time || '',
      list5, list4, listHi: list5, listLo: list4
    });
  }
  return stats;
}

// 终末地：与桌面端 EndfieldGachaPage.BuildGachaStats / CreatePoolStats 逐行一致
function fmtMs(ms) {
  const n = Number(ms || 0);
  if (!n) return '';
  const d = new Date(n);
  if (isNaN(d.getTime())) return String(ms);
  const p = x => String(x).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
}
function endfieldWeaponCategory(r) {
  const id = String(r.PoolId ?? '').toLowerCase();
  const name = String(r.PoolName ?? '');
  if (id.includes('rerun') || name.includes('重构')) return 'rerun';
  if (id.includes('constant')) return 'constant';
  return 'limited';
}
function sortEndfieldAsc(rows) {
  return rows.slice().sort((a, b) => {
    const ta = Number(a.GachaTime || 0), tb = Number(b.GachaTime || 0);
    if (ta !== tb) return ta - tb;
    const sa = String(a.SeqId ?? ''), sb = String(b.SeqId ?? '');
    if (sa.length !== sb.length) return sa.length - sb.length;
    return sa < sb ? -1 : sa > sb ? 1 : 0;
  });
}
function createEndfieldPoolStats(type, name, source, excludeFree, iconOf) {
  const items = sortEndfieldAsc(source);
  const stats = {
    type, text: name, count: items.length, rankHi: 6, rankLo: 5, rankLowest: 4,
    countHi: 0, countLo: 0, countLowest: 0, avgHi: 0, pityHi: 0, pityLo: 0,
    listHi: [], listLo: [], startTime: '', endTime: ''
  };
  if (!items.length) return stats;
  let pity6 = 0, pity5 = 0;
  for (const it of items) {
    const counts = !excludeFree || !Number(it.IsFree || 0);
    if (counts) { pity6++; pity5++; }
    const rarity = Number(it.Rarity || 0);
    if (rarity === 6) { it.Pity = counts ? pity6 : 0; if (counts) pity6 = 0; }
    else if (rarity === 5) { it.Pity = counts ? pity5 : 0; if (counts) pity5 = 0; }
    else it.Pity = 0;
  }
  const list6 = items.filter(x => Number(x.Rarity) === 6).reverse();
  const list5 = items.filter(x => Number(x.Rarity) === 5).reverse();
  const freeList6 = list6.filter(x => !Number(x.IsFree || 0));
  const avg6 = freeList6.length ? freeList6.reduce((s, x) => s + x.Pity, 0) / freeList6.length : 0;
  const latest = items[items.length - 1];
  const pityItem = (rarity, pity) => ({ Name: '已垫', Rarity: rarity, Pity: pity, isPity: true, GachaType: type,
    RecordType: latest.RecordType, PoolType: latest.PoolType, IsFree: 0, Icon: '' });
  list6.unshift(pityItem(6, pity6));
  list5.unshift(pityItem(5, pity5));
  for (const it of list6.concat(list5)) {
    it.Name = it.isPity ? '已垫' : (it.ItemName || it.Name || '');
    it.Icon = it.isPity ? '' : iconOf(it);
  }
  stats.countHi = list6.length - 1;
  stats.countLo = list5.length - 1;
  stats.countLowest = items.filter(x => Number(x.Rarity) === 4).length;
  stats.avgHi = avg6;
  stats.pityHi = pity6; stats.pityLo = pity5;
  stats.listHi = list6; stats.listLo = list5;
  stats.startTime = fmtMs(items[0].GachaTime);
  stats.endTime = fmtMs(items[items.length - 1].GachaTime);
  return stats;
}
function buildEndfieldStats(game) {
  const all = cleanGachaRows(game.table, rowsOf(game.table));
  const iconOf = iconFinder(game, iconMapOf(game));
  const names = GACHA_TYPE_NAMES.endfield;
  const groups = [
    ['limited_char', names.limited_char, all.filter(x => x.RecordType === 'char'
      && (x.PoolType === 'E_CharacterGachaPoolType_Special' || x.PoolType === 'E_CharacterGachaPoolType_Joint')), true],
    ['limited_weapon', names.limited_weapon, all.filter(x => x.RecordType === 'weapon' && endfieldWeaponCategory(x) === 'limited'), false],
    ['rerun', names.rerun, all.filter(x => x.RecordType === 'char' && x.PoolType === 'E_CharacterGachaPoolType_Rerun'), false],
    ['standard_char', names.standard_char, all.filter(x => x.RecordType === 'char' && x.PoolType === 'E_CharacterGachaPoolType_Standard'), false],
    ['standard_weapon', names.standard_weapon, all.filter(x => x.RecordType === 'weapon' && endfieldWeaponCategory(x) === 'constant'), false],
    ['beginner', names.beginner, all.filter(x => x.RecordType === 'char' && x.PoolType === 'E_CharacterGachaPoolType_Beginner'), false]
  ];
  return groups.map(([type, name, rows, excludeFree]) => createEndfieldPoolStats(type, name, rows, excludeFree, iconOf));
}

// 与桌面端 GachaPityProgressBackgroundBrushConverter 逐项一致：按各卡池保底上限与警戒线换算
function pityGradient(pity, gachaType, gameKey, item) {
  let point = 74, guarantee = 90;
  if (gameKey === 'endfield') {
    const shortPool = String(item?.RecordType ?? '') === 'weapon'
      || String(item?.PoolType ?? '') === 'E_CharacterGachaPoolType_Beginner';
    guarantee = shortPool ? 40 : 80;
    point = shortPool ? 40 : 66;
  } else {
    const gt = Number(gachaType || 0);
    if (gt === 302 || gt === 12 || gt === 22) { point = 63; guarantee = 80; }
    else if (gt === 3 || gt === 5 || gt === 103) { point = 65; guarantee = 80; }
  }
  const offset = Math.max(0, Math.min(1, pity / guarantee));
  const color = pity < point ? '#00E079' : '#C83C23';
  return `linear-gradient(90deg,${color}66 0%,${color}66 ${offset * 100}%,transparent ${offset * 100}%,transparent 100%)`;
}

function renderGachaCard(g, s) {
  const key = `${g.key}:${s.type}`;
  const hi = s.rankHi || 5, lo = s.rankLo || 4, lowest = s.rankLowest || 3;
  const rk = cardRanks[key] === lo ? lo : hi;
  const rowCls = rk === lo ? 'r4' : 'r5';
  const rows = rk === hi ? s.listHi : s.listLo;
  const pct = n => (s.count ? (n / s.count * 100).toFixed(2) : '0.00') + '%';
  const bar = rows.map(it => {
    const ico = it.Icon
      ? `<img class="gicon" src="${esc(it.Icon)}" loading="lazy" onerror="this.replaceWith(Object.assign(document.createElement('span'),{className:'gicon ph'}))">`
      : '<span class="gicon ph"></span>';
    const bg = rk === hi && it.Pity > 0
      ? `<div class="gbar-bg" style="background:${pityGradient(it.Pity, it.GachaType, g.key, it)}"></div>`
      : '';
    return `<div class="gitem ${rowCls}">${ico}${bg}<span class="gname">${esc(it.Name)}</span><span class="gpity">${it.Pity || ''}</span></div>`;
  }).join('');
  const seg = `<div class="seg"><button data-card="${key}" data-rank="${hi}" class="hi ${rk === hi ? 'active' : ''}">${hi}★</button><button data-card="${key}" data-rank="${lo}" class="lo ${rk === lo ? 'active' : ''}">${lo}★</button></div>`;
  return `<div class="gcard"><div class="gc-head"><span>${esc(s.text)}</span><span>${s.count}</span></div>
    <div class="gc-range">${esc(String(s.startTime).slice(0, 19).replace('T', ' '))} - ${esc(String(s.endTime).slice(0, 19).replace('T', ' '))}</div>
    <div class="gc-sep"></div>
    <div class="gc-line avg"><span>${hi}★平均</span><span>${s.avgHi.toFixed(2)}</span></div>
    <div class="gc-line r5"><span>${hi}★统计</span><span>${s.countHi} [${pct(s.countHi)}]</span></div>
    <div class="gc-line r4"><span>${lo}★统计</span><span>${s.countLo} [${pct(s.countLo)}]</span></div>
    <div class="gc-line r3"><span>${lowest}★统计</span><span>${s.countLowest} [${pct(s.countLowest)}]</span></div>
    ${seg}<div class="glist">${bar}</div></div>`;
}
async function updateCurrentGame() {
  if (updating || efBusy) return;
  const g = GAMES.find(x => x.key === curGame);
  if (!g) return;
  if (g.key === 'endfield') { await efUpdate(false); return; }
  const r = currentGameUrl(g);
  if (!r) { toast(`还没有${g.label}的抽卡链接，请先在电脑上更新一次`); return; }
  updating = true;
  setUpdateBusy(true, '正在读取记录…');
  try {
    await updateGachaFromUrl(r.Url, g.key);
  } catch (e) {
    toast('更新失败：' + (e?.message || '网络异常，请稍后重试'));
  } finally {
    updating = false;
    setUpdateBusy(false);
  }
}
// 切换界面时避免重复遍历排序全部抽卡记录；只有数据真正变化才重算
let statsCache = { key: '', stats: null };
function cachedGachaStats(g) {
  const key = g.key + '|' + dataVersion;
  if (statsCache.key !== key) statsCache = { key, stats: buildGachaStats(g) };
  return statsCache.stats;
}
function renderGacha() {
  const g = GAMES.find(x => x.key === curGame);
  const stats = cachedGachaStats(g);
  const activeIdx = Math.max(0, Math.min(curPool, stats.length - 1));
  // 上方第一排：卡池切换；第二排：左侧链接剩余有效期、右侧更新记录按钮；下方：4 个游戏与设置
  const poolChips = stats.length > 1
    ? `<div class="chips sub-chips">${stats.map((s, i) => `<button class="chip ${i === activeIdx ? 'active' : ''}" data-pool="${i}">${esc(s.text)}</button>`).join('')}</div>`
    : '';
  const card = stats[activeIdx] ? renderGachaCard(g, stats[activeIdx]) : '';
  return `${poolChips}<div class="update-row">${expireHtml(g)}<button class="btn primary" id="btnUpdateRecords">更新记录</button></div><div class="gcards">${card || '<div class="card"><div class="empty">还没有同步到抽卡记录</div></div>'}</div>`;
}
function renderSettings() {
  return `<div class="card"><h2>鹰角账号${auth.roleName ? ' · ' + esc(auth.roleName) : ''}</h2>
    <div class="muted">登录只在手机本机保存，凭据不会上传；更新后的寻访记录会自动同步回电脑。</div>
    <div style="margin-top:10px;display:flex;gap:8px">
      <button class="btn primary" style="flex:1" id="btnEfUpdate">${auth.loginToken ? '更新终末地记录' : '登录鹰角账号并更新记录'}</button>
      ${auth.loginToken ? '<button class="btn" id="btnEfRelogin">切换账号</button>' : ''}
    </div></div>
  <div class="card"><h2>同步设置</h2>
    <div style="margin-bottom:12px"><button class="btn primary" style="width:100%" id="btnScan2">扫码配对（推荐）</button></div>
    <label>同步服务地址</label><input id="cfgServer" value="${esc(serverUrl)}" placeholder="https://...">
    <label>配对码（与电脑保持一致）</label><input id="cfgCode" value="${esc(prefs.code || '')}" placeholder="输入电脑上的配对码">
    <div style="margin-top:14px;display:flex;gap:8px"><button class="btn" id="btnRepair">手动重新配对</button><button class="btn" id="btnSync2">立即同步</button></div>
    <div class="muted" style="margin-top:12px">设备：${esc(NativeBridge.deviceName())}<br>上次同步：${prefs.lastSync ? esc(new Date(prefs.lastSync).toLocaleString('zh-CN')) : '未同步'}<br>数据为端到端加密传输，登录凭据不会上传。</div>
  </div>`;
}
// ===== 增量渲染：固定外壳，只更新真正变化的区域；快速连点用一帧合并 =====
let shell = null, shellPaired = null, shellAccent = '', shellContentKey = '';
let renderQueued = false;
function ensureShell() {
  const app = document.getElementById('app');
  if (app.dataset.shell === '1' && shell) return app;
  app.dataset.shell = '1';
  app.innerHTML = '<div class="top" id="shellTop"></div>'
    + '<div class="view-switch" id="shellViewSwitch"></div>'
    + '<div class="content" id="shellContent"></div>'
    + '<div class="launch-actions" id="shellActions"></div>'
    + '<div class="nav" id="shellNav"></div>'
    + '<div id="shellModal"></div>';
  shell = {
    app,
    top: document.getElementById('shellTop'),
    viewSwitch: document.getElementById('shellViewSwitch'),
    content: document.getElementById('shellContent'),
    actions: document.getElementById('shellActions'),
    nav: document.getElementById('shellNav'),
    modal: document.getElementById('shellModal')
  };
  shellPaired = null; shellAccent = ''; shellContentKey = '';
  // 视图切换栏与底部导航只建一次，之后仅靠 class 切换选中态
  patchHtml(shell.viewSwitch, renderViewSwitch());
  patchHtml(shell.nav, renderNav());
  return app;
}
// 界面状态即时落盘，杀掉后台后重进仍回到上次所在界面
function saveUiState() {
  prefs.ui = { tab, view, curGame, curPool, settingPage };
  savePrefs();
}
window.__saveUiState = saveUiState;
function patchHtml(el, html) {
  if (!el || el._html === html) return;
  el.innerHTML = html;
  el._html = html;
}
function markActive(root, sel, predicate) {
  root.querySelectorAll(sel).forEach(b => b.classList.toggle('active', !!predicate(b)));
}
function renderNow() {
  ensureShell();
  const paired = !!prefs.code;
  const isLaunch = tab === 'game' && view === 'launch';
  shell.app.dataset.mode = isLaunch ? 'launch' : 'gacha';
  // 背景图与强调色只在切换游戏时重设，避免无谓的全屏背景重绘
  if (shellAccent !== curGame) { applyAccent(curGame); shellAccent = curGame; }
  if (shellPaired !== paired) {
    patchHtml(shell.top, renderTop());
    shellPaired = paired;
  }
  shell.viewSwitch.style.display = (paired && tab === 'game') ? '' : 'none';
  shell.nav.style.display = paired ? '' : 'none';
  // 选中态用 class 切换，不重建图标与按钮
  markActive(shell.viewSwitch, '[data-view]', b => b.dataset.view === view);
  markActive(shell.nav, '[data-game]', b => tab === 'game' && curGame === b.dataset.game);
  markActive(shell.nav, '[data-tab]', b => tab === b.dataset.tab);

  const showActions = paired && isLaunch;
  shell.actions.style.display = showActions ? '' : 'none';
  const actionsKey = curGame + '|' + (launchCfg().showNotice !== false);
  if (showActions && shell.actions._game !== actionsKey) {
    patchHtml(shell.actions, renderLaunchActions());
    shell.actions._game = actionsKey;
  }
  const body = !paired ? '' : (tab === 'settings' ? renderSettings() : (isLaunch ? '' : renderGacha()));
  const cKey = paired ? `${tab}|${view}|${curGame}` : '';
  // 后台同步刷新时若正在设置页输入，不重建输入框以免丢失焦点
  const editing = tab === 'settings' && shell.content.contains(document.activeElement)
    && /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement.tagName);
  if (!editing && shell.content._html !== body) {
    const top = shellContentKey === cKey ? shell.content.scrollTop : 0;
    patchHtml(shell.content, body);
    shell.content.scrollTop = top;
  }
  shellContentKey = cKey;
  // 弹窗单独一层：开关弹窗、切换弹窗页签完全不重建主界面和抽卡统计
  const modalHtml = !paired ? '' : (
    modal === 'notice' ? renderNoticeModal()
    : modal === 'launcherSetting' ? renderLauncherSettingModal()
    : modal === 'notInstalled' ? renderNotInstalledModal()
    : modal === 'pickPackage' ? renderPickPackageModal()
    : ''
  );
  patchHtml(shell.modal, modalHtml);
  if (updating || efBusy) setUpdateBusy(true, updateStatusText || '正在读取记录…');
}
function render() {
  // 一帧内多次状态变化合并为一次绘制，快速切换时不堆积渲染任务
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(() => { renderQueued = false; renderNow(); });
}
// 点击瞬间先切换选中态，内容在下一帧跟上，避免连点时出现迟滞感
function highlightImmediate(el) {
  const parent = el.parentElement;
  if (!parent) return;
  if (el.hasAttribute('data-game')) {
    parent.querySelectorAll('[data-game]').forEach(b => b.classList.toggle('active', b === el));
    parent.querySelectorAll('[data-tab]').forEach(b => b.classList.remove('active'));
  } else if (el.hasAttribute('data-tab')) {
    parent.querySelectorAll('[data-tab]').forEach(b => b.classList.toggle('active', b === el));
    parent.querySelectorAll('[data-game]').forEach(b => b.classList.remove('active'));
  } else if (el.hasAttribute('data-view')) {
    parent.querySelectorAll('[data-view]').forEach(b => b.classList.toggle('active', b === el));
  }
}
// 事件委托只安装一次；只认被点按钮自身的 id / data-*，绝不用祖先匹配，避免外壳属性吞掉任何按键
function bind() {
  const app = document.getElementById('app');
  if (app.dataset.bound === '1') return;
  app.dataset.bound = '1';
  app.addEventListener('click', e => {
    if (app.dataset.shell !== '1' || !shell) return;
    const t = e.target;
    if (!(t instanceof Element)) return;
    const btn = t.closest('button');
    const has = a => !!(btn && btn.hasAttribute(a));
    const val = a => btn.getAttribute(a);
    // 1. 固定 id 的按钮
    if (btn) {
      switch (btn.id) {
        case 'btnSync':
        case 'btnSync2':
          syncNow(false); return;
        case 'btnScan':
        case 'btnScan2':
          NativeBridge.startScan(); return;
        case 'btnUpdateRecords':
          updateCurrentGame(); return;
        case 'btnEfUpdate':
          efUpdate(false); return;
        case 'btnEfRelogin':
          efUpdate(true); return;
        case 'btnRepair': {
          const s = document.getElementById('cfgServer').value.trim();
          const c = document.getElementById('cfgCode').value.trim();
          if (s) { serverUrl = s.replace(/\/$/, ''); prefs.serverUrl = serverUrl; savePrefs(); }
          pair(c); return;
        }
        case 'btnNotice': {
          const u = noticeUrl(curGame);
          if (u && window.NativeBridge && typeof NativeBridge.openNotice === 'function') {
            toast('正在打开公告…');
            NativeBridge.openNotice(u);
          } else { modal = 'notice'; noticeGroup = 0; bannerIdx = 0; render(); }
          return;
        }
        case 'btnLaunchSetting':
          refreshInstalledGames().then(() => { modal = 'launcherSetting'; render(); }); return;
        case 'btnStartGame':
          startGame(); return;
        case 'btnNotInstallYes':
          modal = ''; render(); openExternal((GAMES.find(x => x.key === curGame) || {}).site); return;
        case 'btnNotInstallNo':
          modal = ''; render(); return;
        case 'btnCloseModal':
          modal = ''; render(); return;
      }
    }
    if (t.closest('.notice-pips')) {
      const n = ((window.NOTICE_DATA || {})[curGame]?.banners || []).length;
      if (n) { bannerIdx = (bannerIdx + 1) % n; render(); }
      return;
    }
    // 公告条目/轮播图：点击在系统浏览器打开详情
    const openEl = t.closest('[data-open-url]');
    if (openEl && openEl !== app && !(openEl instanceof HTMLButtonElement)) {
      const u = openEl.getAttribute('data-open-url');
      if (u) openExternal(u);
      return;
    }
    // 2. data-* 按钮（底部游戏/设置、顶部视图切换、卡池与弹窗页签）
    if (has('data-game')) {
      // 切换游戏时保持当前所在的启动界面/抽卡记录界面，不强行跳走
      curGame = val('data-game'); curPool = 0; noticeGroup = 0; bannerIdx = 0;
      tab = 'game'; modal = '';
      highlightImmediate(btn); saveUiState(); render(); return;
    }
    if (has('data-tab')) {
      tab = val('data-tab'); modal = '';
      highlightImmediate(btn); saveUiState(); render(); return;
    }
    if (has('data-view')) {
      view = val('data-view');
      highlightImmediate(btn); saveUiState(); render(); return;
    }
    if (has('data-ngroup')) { noticeGroup = Number(val('data-ngroup')); render(); return; }
    if (has('data-spage')) { settingPage = Number(val('data-spage')); saveUiState(); render(); return; }
    if (has('data-toggle')) {
      const key = val('data-toggle'), cfg = launchCfg();
      const def = key === 'showNotice';
      cfg[key] = !(cfg[key] == null ? def : !!cfg[key]);
      savePrefs(); render(); return;
    }
    if (has('data-action')) {
      const act = val('data-action'), cfg = launchCfg(), g = GAMES.find(x => x.key === curGame) || {};
      if (act === 'redetect') { refreshInstalledGames().then(() => { toast('已重新检测'); render(); }); }
      else if (act === 'app-perm') {
        if (NativeBridge.requestAppListPermission) NativeBridge.requestAppListPermission();
        else toast('当前版本不支持权限申请');
      }
      else if (act === 'open-site') openExternal(g.site);
      else if (act === 'launch-now') startGame();
      else if (act === 'pick-package') {
        try { allApps = JSON.parse(NativeBridge.allInstalledApps?.() || '[]'); } catch (_) { allApps = []; }
        modal = 'pickPackage'; render();
      } else if (act === 'reset-package') {
        if (cfg.customPkg) delete cfg.customPkg[curGame];
        savePrefs(); toast('已恢复自动检测'); render();
      } else if (act === 'pick-bg') {
        if (NativeBridge.pickBackground) { toast('正在打开相册…'); NativeBridge.pickBackground(curGame); }
        else toast('当前版本不支持更换背景');
      } else if (act === 'reset-bg') {
        delete customBgs[curGame];
        if (NativeBridge.deleteCustomBackground) NativeBridge.deleteCustomBackground(curGame);
        shellAccent = ''; toast('已恢复默认背景'); render();
      }
      return;
    }
    if (has('data-pkg')) {
      const cfg = launchCfg();
      cfg.customPkg = cfg.customPkg || {};
      cfg.customPkg[curGame] = val('data-pkg');
      savePrefs(); modal = ''; toast('已设置启动应用'); render(); return;
    }
    if (has('data-pool')) { curPool = Number(val('data-pool')); saveUiState(); render(); return; }
    if (has('data-rank')) { cardRanks[val('data-card')] = Number(val('data-rank')); render(); return; }
    // 3. 公告轮播图与弹窗遮罩
    const banner = t.closest('.notice-banner');
    if (banner) {
      const n = ((window.NOTICE_DATA || {})[curGame]?.banners || []).length;
      if (n) { bannerIdx = (bannerIdx + 1) % n; render(); }
      return;
    }
    const mask = t.closest('.modal-mask');
    if (mask && t === mask) { modal = ''; render(); }
  });
  app.addEventListener('change', e => {
    const s = e.target;
    if (s instanceof HTMLSelectElement && s.hasAttribute('data-setting')) {
      launchCfg()[s.getAttribute('data-setting')] = Number(s.value);
      savePrefs();
      toast('已保存设置');
    }
  });
}
window.__launchError = function (msg) { toast(msg || '无法启动游戏'); };
window.__bgPicked = function (key, dataUrl) {
  if (dataUrl) {
    customBgs[key] = dataUrl;
    shellAccent = '';
    toast('已更换背景');
    render();
  } else toast('未选择图片');
};
function renderPair() {
  applyAccent('hk4e');
  shellAccent = 'hk4e';
  const app = document.getElementById('app');
  app.dataset.shell = '0';
  app.innerHTML = `<div class="pair"><div class="card">
    <h2>连接电脑上的 Starward</h2>
    <div class="muted">打开电脑上的 Starward →「设置」→「手机同步」→「显示配对二维码」，在这里扫码即可自动连上，地址和配对码都不用手输。</div>
    <div style="margin-top:16px"><button class="btn primary" style="width:100%" id="btnScan">扫码配对（推荐）</button></div>
    <details style="margin-top:14px"><summary class="muted" style="cursor:pointer">手动输入配对码</summary>
      <label>配对码</label><input id="pairCode" placeholder="例如 SW7K3M9Q2P" autocomplete="off">
      <label>同步服务地址</label><input id="pairServer" value="${esc(serverUrl)}">
      <div style="margin-top:10px"><button class="btn" style="width:100%" id="btnPair">配对并开始同步</button></div>
    </details>
  </div></div>`;
  document.getElementById('btnScan')?.addEventListener('click', () => NativeBridge.startScan());
  document.getElementById('btnPair').addEventListener('click', () => {
    const s = document.getElementById('pairServer').value.trim();
    if (s) { serverUrl = s.replace(/\/$/, ''); }
    pair(document.getElementById('pairCode').value);
  });
}

window.__scanError = function (msg) {
  toast('扫码失败：' + msg);
};
window.__scanCallback = async function (text) {
  try {
    let parsed = null;
    if (text.startsWith('starward-sync://')) {
      const q = text.substring(text.indexOf('?') + 1);
      parsed = Object.fromEntries(new URLSearchParams(q));
    } else if (text.trim().startsWith('{')) {
      parsed = JSON.parse(text);
    }
    const s = String(parsed?.server || '').trim().replace(/\/$/, '');
    const c = String(parsed?.code || text).trim().toUpperCase();
    if (s) {
      const finalServer = (!s.includes('sharecode=') && String(config?.serverUrl || '').includes('sharecode='))
        ? String(config.serverUrl) : s;
      serverUrl = finalServer;
      prefs.serverUrl = finalServer;
      savePrefs();
    }
    toast('已识别二维码，正在配对…');
    await pair(c);
  } catch (e) {
    toast('二维码无法识别：' + e.message);
  }
};
async function init() {
  try {
    bind();
    // 原生授予/开启读取应用列表权限后，立刻重新检测并刷新界面
    window.__appListChanged = () => { refreshInstalledGames().then(() => render()); };
    const st = document.documentElement.style;
    st.setProperty('--safe-top', (Number(NativeBridge.safeTop?.() || 0)) + 'px');
    st.setProperty('--safe-bottom', (Number(NativeBridge.safeBottom?.() || 0)) + 'px');
    config = JSON.parse(NativeBridge.serverUrl() || '{}');
    prefs = JSON.parse(NativeBridge.loadPrefs() || '{}');
    auth = JSON.parse(NativeBridge.loadAuth() || '{}');
    serverUrl = prefs.serverUrl || config.serverUrl;
    loadStore();
    // 首次进入默认启动界面；之后恢复上次退出时所在的界面（即时落盘，杀后台也保留）
    const ui = prefs.ui || {};
    if (ui.tab === 'game' || ui.tab === 'settings') tab = ui.tab;
    if (ui.view === 'gacha' || ui.view === 'launch') view = ui.view;
    if (GAMES.some(g => g.key === ui.curGame)) curGame = ui.curGame;
    if (Number.isFinite(Number(ui.curPool))) curPool = Math.max(0, Number(ui.curPool) || 0);
    if (Number.isFinite(Number(ui.settingPage))) settingPage = Math.max(0, Math.min(4, Number(ui.settingPage) || 0));
    if (prefs.code) {
      // 打开应用即自动读取本机已安装游戏与应用列表，不用进设置手动点重新检测
      const detected = refreshInstalledGames();
      // 先用本地数据立刻出界面，再在后台同步，避免启动时等待网络而出现长时间黑屏
      render();
      for (const g of GAMES) {
        try { const d = NativeBridge.customBackground?.(g.key); if (d) customBgs[g.key] = d; } catch (_) {}
      }
      if (Object.keys(customBgs).length) { shellAccent = ''; render(); }
      detected.then(() => render());
      syncNow(true);
      setInterval(refreshExpireText, 60000);
      setInterval(() => { if (!document.hidden) syncNow(true); }, 30000);
    } else {
      renderPair();
    }
    // 四个游戏的安装状态通过已声明的包名静默精确查询，不弹权限申请框；
    // 整机应用列表权限仅在启动设置里手动申请，用于挑选任意应用包名
  } catch (e) {
    const app = document.getElementById('app');
    app.dataset.shell = '0';
    app.innerHTML = `<div class="pair"><div class="card"><h2>启动失败</h2><div class="muted">${esc(e.message)}</div></div></div>`;
  }
}
init();
