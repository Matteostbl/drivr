/* =========================================================================
   DRIVR V1.2 — Native Desktop Controller
   Features: Live Scan Progress, Dark Mode, Cleaner (Temp + Unused Drivers),
   Settings, Plain-French Explanations, Previous Driver Versions / Rollback
   ========================================================================= */

const state = {
  view: 'overview',          // 'overview' | 'all' | 'detail' | 'cleaner' | 'backup' | 'settings'
  selectedCategory: null,
  selectedDriverId: null,
  filter: 'all',
  search: '',
  proMode: localStorage.getItem('drivr_pro') === '1',
  darkMode: localStorage.getItem('drivr_dark') === '1',
  autoRestorePoint: localStorage.getItem('drivr_autorestore') !== '0',
  includeWindowsUpdate: localStorage.getItem('drivr_wu') !== '0',
  scanning: false,
  scanProgress: { percent: 0, stage: 'Prêt', detail: '' },
  busyAction: null,
  backupPath: localStorage.getItem('drivr_backup_path') || '',
  scan: null,
  cleaner: null,
  cleanerLoading: false,
  selectedCleanerIds: new Set(['user_temp', 'win_temp', 'gpu_cache', 'wu_cache']),
  selectedObsoleteInfs: new Set(),
  showAllObsoleteDrivers: false,
  ignoredDriverIds: new Set(JSON.parse(localStorage.getItem('drivr_ignored') || '[]')),
  health: null,
  healthLoading: false,
  apps: null,
  appsLoading: false,
  upgradingAppId: null,
  opt: null,
  optLoading: false,
  optFilter: 'all',
  downloadState: null,
  catalogCache: {},
  catalogLoading: false,
};

// ==================== WEBVIEW2 RPC & LIVE EVENTS ====================
let reqCounter = 0;
const pending = new Map();

function rpc(action, payload = {}) {
  return new Promise((resolve, reject) => {
    if (!window.chrome || !window.chrome.webview) {
      reject(new Error('Bridge WebView2 indisponible.'));
      return;
    }
    const id = String(++reqCounter);
    pending.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, action, payload });
  });
}

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', (ev) => {
    const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
    if (msg.event === 'scanProgress') {
      state.scanProgress = msg.data;
      updateLiveProgressBar();
      return;
    }
    if (msg.event === 'downloadProgress') {
      state.downloadState = msg.data;
      updateLiveDownloadBar();
      return;
    }
    const entry = pending.get(msg.id);
    if (!entry) return;
    pending.delete(msg.id);
    if (msg.ok) entry.resolve(msg.data);
    else entry.reject(new Error(msg.error || 'Erreur'));
  });
}

// ==================== ICONS ====================
const ICONS = {
  home: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1h-5.5v-6h-5v6H4a1 1 0 0 1-1-1v-9.5Z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/></svg>`,
  list: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M4 6h16M4 12h16M4 18h10" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>`,
  broom: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M19 4 9.5 13.5M6 12l6 6-4 3-5-5 3-4Z" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  shield: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M12 3 4 6v6c0 5 3.5 8.5 8 9 4.5-.5 8-4 8-9V6l-8-3Z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="m9 12 2 2 4-4" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  settings: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><circle cx="12" cy="12" r="3" stroke="currentColor" stroke-width="1.8"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33h.01a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82v.01a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1Z" stroke="currentColor" stroke-width="1.6"/></svg>`,
  sun: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><circle cx="12" cy="12" r="4" stroke="currentColor" stroke-width="1.9"/><path d="M12 2v2.5M12 19.5V22M4.93 4.93l1.77 1.77M17.3 17.3l1.77 1.77M2 12h2.5M19.5 12H22M4.93 19.07l1.77-1.77M17.3 6.7l1.77-1.77" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"/></svg>`,
  moon: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8Z" stroke="currentColor" stroke-width="1.9" stroke-linejoin="round"/></svg>`,
  scan: `<svg width="17" height="17" viewBox="0 0 24 24" fill="none"><circle cx="12" cy="12" r="9" stroke="currentColor" stroke-width="2"/><circle cx="12" cy="12" r="4" stroke="currentColor" stroke-width="2"/><path d="M12 3v3M12 18v3M3 12h3M18 12h3" stroke="currentColor" stroke-width="2" stroke-linecap="round"/></svg>`,
  download: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M12 3v12m0 0-4-4m4 4 4-4M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  upload: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M12 15V3m0 0-4 4m4-4 4 4M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  history: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M3 12a9 9 0 1 0 3-6.7L3 8m0 0V3m0 5h5M12 7v5l3 2" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  arrow: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M5 12h14m-6-6 6 6-6 6" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  back: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M19 12H5m6-6-6 6 6 6" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  search: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><circle cx="11" cy="11" r="7" stroke="currentColor" stroke-width="1.9"/><path d="m20 20-3.5-3.5" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"/></svg>`,
  folder: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z" stroke="currentColor" stroke-width="1.9" stroke-linejoin="round"/></svg>`,
  ext: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none"><path d="M15 3h6v6M10 14 21 3M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  trash: `<svg width="15" height="15" viewBox="0 0 24 24" fill="none"><path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v3" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  gpu: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><rect x="3" y="6" width="18" height="12" rx="2.5" stroke="currentColor" stroke-width="1.8"/><circle cx="9.5" cy="12" r="2.5" stroke="currentColor" stroke-width="1.8"/><circle cx="16" cy="12" r="1.5" stroke="currentColor" stroke-width="1.8"/></svg>`,
  cpu: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><rect x="6" y="6" width="12" height="12" rx="2" stroke="currentColor" stroke-width="1.8"/><rect x="9.5" y="9.5" width="5" height="5" stroke="currentColor" stroke-width="1.6"/><path d="M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>`,
  ram: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><rect x="3" y="7" width="18" height="9" rx="2" stroke="currentColor" stroke-width="1.8"/><path d="M7 16v3M11 16v3M15 16v3M19 16v3M7 10v3M12 10v3M17 10v3" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/></svg>`,
  mb: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><rect x="4" y="4" width="16" height="16" rx="2.5" stroke="currentColor" stroke-width="1.8"/><rect x="8" y="8" width="5" height="5" rx="1" stroke="currentColor" stroke-width="1.6"/><path d="M16 8v4M16 15v1M8 16h5" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/></svg>`,
  net: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><path d="M5 12.55a11 11 0 0 1 14 0M8.5 16.05a6 6 0 0 1 7 0M12 19.5h.01" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>`,
  sto: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><rect x="4" y="4" width="16" height="16" rx="2.5" stroke="currentColor" stroke-width="1.8"/><path d="M4 14h16M8 17h2" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>`,
  aud: `<svg width="18" height="18" viewBox="0 0 24 24" fill="none"><path d="M11 5 6 9H3v6h3l5 4V5Z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="M15.5 8.5a5 5 0 0 1 0 7M18.5 6a9 9 0 0 1 0 12" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>`,
  heart: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M3 12h4l2.5-6 4 12 2.5-6H21" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
  apps: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><rect x="3" y="3" width="7.5" height="7.5" rx="2" stroke="currentColor" stroke-width="1.8"/><rect x="13.5" y="3" width="7.5" height="7.5" rx="2" stroke="currentColor" stroke-width="1.8"/><rect x="3" y="13.5" width="7.5" height="7.5" rx="2" stroke="currentColor" stroke-width="1.8"/><rect x="13.5" y="13.5" width="7.5" height="7.5" rx="2" stroke="currentColor" stroke-width="1.8"/></svg>`,
  copy: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none"><rect x="9" y="9" width="11" height="11" rx="2" stroke="currentColor" stroke-width="1.8"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1" stroke="currentColor" stroke-width="1.8"/></svg>`,
  eyeOff: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none"><path d="M3 3l18 18M10.6 10.6a2 2 0 0 0 2.8 2.8M9.9 5.1A10.7 10.7 0 0 1 12 5c5 0 9.3 3.1 10.8 7-.5 1.3-1.4 2.6-2.5 3.6M6.5 6.5C4.5 7.9 3 9.8 2.2 12c1.5 3.9 5.8 7 9.8 7 1.6 0 3.1-.4 4.5-1.1" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>`,
  zap: `<svg width="16" height="16" viewBox="0 0 24 24" fill="none"><path d="M13 2 4.5 13.5H12L11 22l8.5-11.5H12L13 2Z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/></svg>`,
  reset: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none"><path d="M3 12a9 9 0 1 0 3-6.7L3 8m0 0V3m0 5h5" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
};

function esc(str) {
  return String(str ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

function toast(message, type = 'info') {
  const stack = document.getElementById('toastStack');
  const el = document.createElement('div');
  el.className = `toast ${type}`;
  el.textContent = message;
  stack.appendChild(el);
  setTimeout(() => {
    el.style.opacity = '0';
    el.style.transform = 'translateY(6px)';
    el.style.transition = 'all 0.25s ease';
    setTimeout(() => el.remove(), 260);
  }, 4200);
}

// ==================== THEME & SIMPLE/PRO MODE ====================
function applyTheme(dark, notifyNative = true) {
  state.darkMode = !!dark;
  localStorage.setItem('drivr_dark', state.darkMode ? '1' : '0');
  document.documentElement.setAttribute('data-theme', state.darkMode ? 'dark' : 'light');

  // Force WebView2 Chromium compositor to repaint every surface atomically on theme switch
  const main = document.getElementById('mainScroll');
  if (main) {
    main.style.backgroundColor = state.darkMode ? '#0F0F0F' : '#F7F7F7';
    void main.offsetHeight;
    main.style.backgroundColor = '';
  }

  const btn = document.getElementById('btnThemeQuick');
  if (btn) btn.innerHTML = state.darkMode ? ICONS.sun : ICONS.moon;
  document.querySelectorAll('#setDarkMode').forEach(el => { el.checked = state.darkMode; });
  if (notifyNative) rpc('setTheme', { dark: state.darkMode }).catch(() => {});
}

function syncModeSwitch() {
  document.querySelectorAll('#modeSwitch .mode-btn').forEach(b => {
    b.classList.toggle('active', (b.dataset.mode === 'pro') === state.proMode);
  });
}

function setProMode(isPro) {
  const next = !!isPro;
  if (next === state.proMode) return;
  navigateWithTransition(() => {
    state.proMode = next;
    localStorage.setItem('drivr_pro', state.proMode ? '1' : '0');
    syncModeSwitch();
  });
}

function displayDriverName(d) {
  if (!d) return '';
  return state.proMode ? d.name : (d.simpleName || d.name);
}

function getVisibleDrivers() {
  const all = state.scan?.drivers || [];
  if (state.proMode) return all;
  const essential = all.filter(d => d.isEssential || hasActiveUpdate(d) || d.hasError);
  return essential.length > 0 ? essential : all;
}

function isDriverIgnored(d) {
  return !!d && state.ignoredDriverIds.has(d.id);
}

function hasActiveUpdate(d) {
  return !!d && (d.hasUpdate || d.hasVendorUpdate) && !state.ignoredDriverIds.has(d.id);
}

function toggleIgnoreDriver(driverId) {
  if (state.ignoredDriverIds.has(driverId)) {
    state.ignoredDriverIds.delete(driverId);
    toast('Mise à jour réactivée pour ce composant.', 'info');
  } else {
    state.ignoredDriverIds.add(driverId);
    toast('Mise à jour ignorée. Tu pourras la réactiver dans Paramètres.', 'info');
  }
  localStorage.setItem('drivr_ignored', JSON.stringify([...state.ignoredDriverIds]));
  render();
}

function clearIgnoredDrivers() {
  state.ignoredDriverIds.clear();
  localStorage.setItem('drivr_ignored', '[]');
  toast('Toutes les mises à jour ignorées ont été réactivées.', 'success');
  render();
}

// ==================== LIVE PROGRESS BAR UPDATE ====================
function updateLiveProgressBar() {
  const bar = document.getElementById('liveProgressFill');
  const stageEl = document.getElementById('liveProgressStage');
  const detailEl = document.getElementById('liveProgressDetail');
  const pctEl = document.getElementById('liveProgressPct');
  if (bar) bar.style.width = `${state.scanProgress.percent}%`;
  if (stageEl) stageEl.textContent = state.scanProgress.stage;
  if (detailEl) detailEl.textContent = state.scanProgress.detail;
  if (pctEl) pctEl.textContent = `${state.scanProgress.percent}%`;
}

function updateLiveDownloadBar() {
  const dl = state.downloadState;
  if (!dl) return;
  const fill = document.getElementById('liveDlFill');
  const pct = document.getElementById('liveDlPct');
  const meta = document.getElementById('liveDlMeta');
  if (fill) fill.style.width = `${dl.percent}%`;
  if (pct) pct.textContent = `${dl.percent}%`;
  if (meta) {
    meta.textContent = dl.totalMb > 0
      ? `${dl.downloadedMb} / ${dl.totalMb} Mo · ${dl.speedMbSec} Mo/s`
      : (dl.stage || 'Téléchargement...');
  }
}

async function downloadAndInstallVendor(drv) {
  if (!drv || !drv.latestVendorDownloadUrl || state.busyAction) return;
  state.busyAction = `dl-${drv.id}`;
  state.downloadState = { driverId: drv.id, percent: 2, downloadedMb: 0, totalMb: 0, speedMbSec: 0, stage: 'Connexion au serveur officiel...' };
  render();
  try {
    const res = await rpc('downloadAndInstallVendor', {
      driverId: drv.id,
      url: drv.latestVendorDownloadUrl,
      version: drv.latestVendorVersion || ''
    });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
  } catch (err) {
    toast(`Erreur téléchargement : ${err.message}`, 'error');
  } finally {
    state.busyAction = null;
    state.downloadState = null;
    render();
  }
}

// ==================== CORE ACTIONS ====================
async function runScan(includeWU = state.includeWindowsUpdate) {
  if (state.scanning) return;
  state.scanning = true;
  state.scanProgress = { percent: 6, stage: 'Initialisation du scan', detail: 'Préparation de l\'analyse matérielle...' };
  render();
  try {
    const res = await rpc('scan', { includeWindowsUpdate: includeWU });
    state.scan = res;
    try {
      const compact = { ...res, logs: (res.logs || []).slice(0, 30) };
      localStorage.setItem('drivr_cached_scan_v1', JSON.stringify(compact));
    } catch {}
    if (!state.backupPath) state.backupPath = res.defaultBackupPath;
    // Preload cleaner + health stats quietly in background so sidebar badges stay live
    rpc('scanCleaner').then(cl => {
      state.cleaner = cl;
      updateCleanerBadge();
    }).catch(() => {});
    rpc('scanHealth').then(h => {
      state.health = h;
      updateHealthBadge();
    }).catch(() => {});
    const visLen = state.proMode ? res.totalDrivers : getVisibleDrivers().length;
    toast(state.proMode
      ? `Scan terminé : ${res.totalDrivers} pilotes vérifiés, ${res.updatesAvailableCount} MAJ officielle(s).`
      : `Scan terminé : ${visLen} composants vérifiés, ${res.updatesAvailableCount} mise(s) à jour.`, 'success');
  } catch (err) {
    toast(`Erreur lors du scan : ${err.message}`, 'error');
  } finally {
    state.scanning = false;
    render();
  }
}

function updateCleanerBadge() {
  const pill = document.getElementById('navCleanerPill');
  if (!pill || !state.cleaner) return;
  if (state.cleaner.totalReclaimableBytes > 50 * 1024 * 1024) {
    pill.textContent = state.cleaner.totalReclaimableFormatted;
    pill.style.display = 'inline-flex';
  } else {
    pill.style.display = 'none';
  }
}

function updateHealthBadge() {
  const pill = document.getElementById('navHealthPill');
  if (!pill || !state.health) return;
  const errCount = (state.health.crashes || []).filter(c => c.severity === 'error').length;
  if (errCount > 0) {
    pill.textContent = String(errCount);
    pill.style.display = 'inline-flex';
  } else {
    pill.style.display = 'none';
  }
}

function updateAppsBadge() {
  const pill = document.getElementById('navAppsPill');
  if (!pill || !state.apps) return;
  const cnt = (state.apps.updates || []).length;
  if (cnt > 0) {
    pill.textContent = String(cnt);
    pill.style.display = 'inline-flex';
  } else {
    pill.style.display = 'none';
  }
}

async function refreshHealth() {
  state.healthLoading = true;
  render();
  try {
    state.health = await rpc('scanHealth');
    updateHealthBadge();
  } catch (err) {
    toast(`Erreur analyse santé : ${err.message}`, 'error');
  } finally {
    state.healthLoading = false;
    render();
  }
}

async function refreshApps() {
  state.appsLoading = true;
  render();
  try {
    state.apps = await rpc('scanApps');
    updateAppsBadge();
  } catch (err) {
    toast(`Erreur analyse applications : ${err.message}`, 'error');
  } finally {
    state.appsLoading = false;
    render();
  }
}

async function upgradeSingleApp(pkg) {
  if (!pkg || state.upgradingAppId) return;
  state.upgradingAppId = pkg.packageId;
  render();
  try {
    const res = await rpc('upgradeApp', { packageId: pkg.packageId, name: pkg.name });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    if (res.success) await refreshApps();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.upgradingAppId = null;
    render();
  }
}

async function upgradeAllApps() {
  const list = state.apps?.updates || [];
  if (list.length === 0 || state.upgradingAppId) return;
  state.upgradingAppId = '__all__';
  render();
  let okCount = 0;
  try {
    for (const pkg of list) {
      const res = await rpc('upgradeApp', { packageId: pkg.packageId, name: pkg.name });
      if (state.scan && res.logs) state.scan.logs = res.logs;
      if (res.success) okCount++;
    }
    toast(`${okCount}/${list.length} application(s) mises à jour.`, okCount > 0 ? 'success' : 'info');
    await refreshApps();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.upgradingAppId = null;
    render();
  }
}

async function refreshCleaner() {
  state.cleanerLoading = true;
  render();
  try {
    const res = await rpc('scanCleaner');
    state.cleaner = res;
    state.selectedObsoleteInfs = new Set(res.obsoleteDrivers.filter(d => d.isSuperseded).map(d => d.publishedName));
    updateCleanerBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.cleanerLoading = false;
    render();
  }
}

async function runFileCleaner() {
  const ids = [...state.selectedCleanerIds];
  if (ids.length === 0) {
    toast('Coche au moins une catégorie à nettoyer.', 'info');
    return;
  }
  state.busyAction = 'clean-files';
  render();
  try {
    const res = await rpc('runCleaner', { ids });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    await refreshCleaner();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function removeSelectedObsoleteDrivers() {
  const infs = [...state.selectedObsoleteInfs];
  if (infs.length === 0) {
    toast('Sélectionne au moins un ancien pilote inutilisé.', 'info');
    return;
  }
  state.busyAction = 'clean-drivers';
  render();
  try {
    const res = await rpc('removeObsoleteDrivers', { infs });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    await refreshCleaner();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function cleanEverything() {
  const cl = state.cleaner;
  if (!cl) return;
  const ids = [...state.selectedCleanerIds].filter(id => {
    const c = cl.categories.find(x => x.id === id);
    return c && c.sizeBytes > 0;
  });
  const infs = [...state.selectedObsoleteInfs];

  if (ids.length === 0 && infs.length === 0) {
    toast('Tout est déjà propre, rien à supprimer.', 'info');
    return;
  }

  state.busyAction = 'clean-all';
  render();
  try {
    const msgs = [];
    if (ids.length > 0) {
      const r1 = await rpc('runCleaner', { ids });
      if (state.scan && r1.logs) state.scan.logs = r1.logs;
      msgs.push(r1.message);
    }
    if (infs.length > 0) {
      const r2 = await rpc('removeObsoleteDrivers', { infs });
      if (state.scan && r2.logs) state.scan.logs = r2.logs;
      msgs.push(r2.message);
    }
    toast(msgs.join(' '), 'success');
    await refreshCleaner();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

function formatBytesShort(bytes) {
  if (!bytes || bytes <= 0) return '0 Mo';
  if (bytes >= 1073741824) return (bytes / 1073741824).toFixed(2).replace('.', ',') + ' Go';
  if (bytes >= 1048576) return (bytes / 1048576).toFixed(1).replace('.', ',') + ' Mo';
  if (bytes >= 1024) return Math.round(bytes / 1024) + ' Ko';
  return bytes + ' o';
}

async function installSingleUpdate(driver) {
  if (!driver.updateId) return;
  state.busyAction = `install-${driver.id}`;
  render();
  try {
    const res = await rpc('installUpdate', { updateId: driver.updateId, createRestorePoint: state.autoRestorePoint });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    if (res.success) await runScan(true);
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function installAllUpdates() {
  state.busyAction = 'install-all';
  render();
  try {
    const res = await rpc('installAllUpdates', { createRestorePoint: state.autoRestorePoint });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    if (res.success) await runScan(true);
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function rollbackToLocal(publishedInf) {
  state.busyAction = `rollback-${publishedInf}`;
  render();
  try {
    const res = await rpc('rollbackLocalDriver', { publishedInf });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    if (res.success) await runScan(false);
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function searchCatalogForDriver(driver) {
  state.catalogLoading = true;
  render();
  try {
    const cleanQuery = driver.hardwareId && !driver.hardwareId.includes('Windows Update')
      ? driver.hardwareId.split('&').slice(0, 2).join('&')
      : driver.name;
    const entries = await rpc('searchCatalog', { query: cleanQuery, currentVersion: driver.driverVersion });
    state.catalogCache[driver.id] = entries || [];
    if (state.scan) state.scan.logs = await rpc('getLogs');
    toast(entries.length > 0 ? `${entries.length} version(s) trouvée(s) dans Microsoft Update Catalog.` : 'Aucune autre version trouvée dans le catalogue.', entries.length > 0 ? 'success' : 'info');
  } catch (err) {
    toast(`Erreur Catalog : ${err.message}`, 'error');
  } finally {
    state.catalogLoading = false;
    render();
  }
}

async function pickBackupFolder() {
  const selected = await rpc('pickFolder', { initialPath: state.backupPath });
  if (selected) {
    state.backupPath = selected;
    localStorage.setItem('drivr_backup_path', selected);
    render();
  }
}

async function exportAllDrivers() {
  state.busyAction = 'export-all'; render();
  try {
    const res = await rpc('exportAllDrivers', { folder: state.backupPath });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
  } catch (e) { toast(e.message, 'error'); }
  finally { state.busyAction = null; render(); }
}

async function exportSingleDriver(drv) {
  state.busyAction = `export-${drv.id}`; render();
  try {
    const res = await rpc('exportSingleDriver', { infName: drv.infName, folder: '' });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
  } catch (e) { toast(e.message, 'error'); }
  finally { state.busyAction = null; render(); }
}

async function restoreDrivers() {
  state.busyAction = 'restore'; render();
  try {
    const res = await rpc('restoreDrivers', { folder: '' });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
  } catch (e) { toast(e.message, 'error'); }
  finally { state.busyAction = null; render(); }
}

async function createRestorePoint() {
  state.busyAction = 'restore-point'; render();
  try {
    const res = await rpc('createRestorePoint');
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
  } catch (e) { toast(e.message, 'error'); }
  finally { state.busyAction = null; render(); }
}

// ==================== FPS OPTIMIZATION ACTIONS ====================
function updateOptBadge() {
  const pill = document.getElementById('navOptPill');
  if (!pill || !state.opt) return;
  pill.style.display = 'inline-flex';
  pill.textContent = `${state.opt.appliedCount}/${state.opt.totalCount}`;
}

async function refreshOptimization() {
  state.optLoading = true;
  render();
  try {
    state.opt = await rpc('scanOptimization');
    updateOptBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.optLoading = false;
    render();
  }
}

async function toggleOptimizationTweak(id, enable) {
  state.busyAction = `opt-${id}`;
  render();
  try {
    const res = await rpc('toggleOptimization', { id, enable });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    state.opt = await rpc('scanOptimization');
    updateOptBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function applyGamingProfile() {
  state.busyAction = 'opt-profile';
  render();
  try {
    const res = await rpc('applyGamingProfile');
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'info');
    state.opt = await rpc('scanOptimization');
    updateOptBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function restoreOptimizationDefaults() {
  state.busyAction = 'opt-restore';
  render();
  try {
    const res = await rpc('restoreOptimizationDefaults');
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'info');
    state.opt = await rpc('scanOptimization');
    updateOptBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

async function toggleStartupApp(id, enable) {
  state.busyAction = `startup-${id}`;
  render();
  try {
    const res = await rpc('toggleStartupApp', { id, enable });
    if (state.scan && res.logs) state.scan.logs = res.logs;
    toast(res.message, res.success ? 'success' : 'error');
    state.opt = await rpc('scanOptimization');
    updateOptBadge();
  } catch (err) {
    toast(err.message, 'error');
  } finally {
    state.busyAction = null;
    render();
  }
}

// ==================== NAVIGATION WITH SMOOTH PAGE TRANSITIONS ====================
let navTransitionTimer = null;

function navigateWithTransition(applyState) {
  const root = document.getElementById('viewRoot');
  if (navTransitionTimer) {
    clearTimeout(navTransitionTimer);
    navTransitionTimer = null;
  }
  if (!root) {
    applyState();
    render(true);
    return;
  }

  root.classList.remove('view-enter');
  root.classList.add('view-leave');

  navTransitionTimer = setTimeout(() => {
    navTransitionTimer = null;
    applyState();
    const scroller = document.getElementById('mainScroll');
    if (scroller) scroller.scrollTop = 0;
    root.classList.remove('view-leave');
    render(true);
  }, 115);
}

function goView(view) {
  if (state.view === view && view !== 'detail') return;
  navigateWithTransition(() => {
    state.view = view;
    if (view === 'cleaner' && !state.cleaner) refreshCleaner();
    if (view === 'health' && !state.health) refreshHealth();
    if (view === 'apps' && !state.apps) refreshApps();
    if (view === 'optimize' && !state.opt) refreshOptimization();
  });
}

function openCategory(catKey) {
  navigateWithTransition(() => {
    state.selectedCategory = catKey;
    if (catKey === 'ram') {
      state.selectedDriverId = null;
    } else {
      const pool = state.proMode ? (state.scan?.drivers || []) : getVisibleDrivers();
      let list = pool.filter(d => d.categoryKey === catKey);
      if (list.length === 0) list = (state.scan?.drivers || []).filter(d => d.categoryKey === catKey);
      state.selectedDriverId = list[0]?.id || null;
    }
    state.view = 'detail';
  });
}

function openDriver(driverId) {
  navigateWithTransition(() => {
    const drv = (state.scan?.drivers || []).find(d => d.id === driverId);
    state.selectedCategory = drv?.categoryKey || null;
    state.selectedDriverId = driverId;
    state.view = 'detail';
  });
}

// ==================== SIDEBAR RENDER ====================
function renderSidebar() {
  const s = state.scan;
  const visCount = s ? getVisibleDrivers().length : '—';
  document.getElementById('navAllCount').textContent = visCount;
  const allLbl = document.getElementById('navAllLabel');
  if (allLbl) allLbl.textContent = state.proMode ? 'All Components' : 'Mes composants';

  document.querySelectorAll('.nav-icon[data-ico]').forEach(el => {
    if (!el.innerHTML) el.innerHTML = ICONS[el.dataset.ico] || '';
  });

  document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
    btn.classList.toggle('active', btn.dataset.view === state.view);
  });

  const catList = document.getElementById('sidebarCategories');
  const cats = s?.categories || [
    { key: 'gpu', label: 'Carte graphique', updateCount: 0, errorCount: 0 },
    { key: 'cpu', label: 'Processeur', updateCount: 0, errorCount: 0 },
    { key: 'ram', label: 'Mémoire RAM', updateCount: 0, errorCount: 0 },
    { key: 'mb',  label: 'Carte mère', updateCount: 0, errorCount: 0 },
    { key: 'net', label: 'Réseau & Wi-Fi', updateCount: 0, errorCount: 0 },
    { key: 'sto', label: 'Stockage SSD', updateCount: 0, errorCount: 0 },
    { key: 'aud', label: 'Audio & Son', updateCount: 0, errorCount: 0 },
  ];

  catList.innerHTML = cats.map(c => {
    const active = state.view === 'detail' && state.selectedCategory === c.key;
    const liveCatUpd = s ? s.drivers.filter(d => d.categoryKey === c.key && hasActiveUpdate(d)).length : c.updateCount;
    let rightHtml = `<span class="status-dot ok"></span>`;
    if (c.errorCount > 0) rightHtml = `<span class="nav-pill error">${c.errorCount}</span>`;
    else if (liveCatUpd > 0) rightHtml = `<span class="nav-pill orange">${liveCatUpd}</span>`;

    return `
      <button class="nav-item ${active ? 'active' : ''}" data-cat="${c.key}">
        <span class="nav-left">
          <span class="nav-icon">${ICONS[c.key] || ICONS.cpu}</span>
          <span class="nav-label">${esc(c.label)}</span>
        </span>
        ${rightHtml}
      </button>
    `;
  }).join('');

  catList.querySelectorAll('[data-cat]').forEach(btn => {
    btn.onclick = () => openCategory(btn.dataset.cat);
  });
}

// ==================== SCREEN 01: OVERVIEW & SCAN ====================
function renderOverview() {
  const s = state.scan;
  const allActiveUpds = s ? s.drivers.filter(d => hasActiveUpdate(d)) : [];
  const wuUpdCount = s ? s.drivers.filter(d => d.hasUpdate && !isDriverIgnored(d)).length : 0;
  const updCount = allActiveUpds.length;
  const errCount = s?.errorCount || 0;

  const heroMain = state.scanning
    ? 'Analyse de ton PC en cours...'
    : !s
      ? 'Prêt à analyser ton matériel'
      : updCount > 0
        ? `${updCount} mise${updCount > 1 ? 's' : ''} à jour officielle${updCount > 1 ? 's' : ''}`
        : errCount > 0
          ? `${errCount} périphérique${errCount > 1 ? 's' : ''} en erreur`
          : 'Tous tes pilotes sont à jour';

  const heroSub = state.scanning
    ? 'vérification locale et Windows Update WHQL'
    : !s
      ? 'lance un scan pour inspecter tes pilotes'
      : updCount > 0
        ? 'prêtes à être installées proprement'
        : errCount > 0
          ? 'un pilote manquant ou défectueux a été détecté'
          : 'vérifiés via Windows Update & signatures WHQL';

  const adminPill = s?.isAdmin
    ? `<button class="status-pill-btn" id="btnGoSettingsAdmin"><span style="color:#16A34A;display:flex">${ICONS.shield}</span> Mode Administrateur</button>`
    : `<button class="status-pill-btn" id="btnElevate"><span class="status-dot orange"></span> Passer en Administrateur</button>`;

  const visDrivers = getVisibleDrivers();
  const mainCategories = (s?.categories || []).slice(0, 6);

  return `
    <header class="page-header">
      <div class="page-title-col">
        <h1 class="page-title">Centre de pilotes</h1>
        <p class="page-subtitle">${s ? (state.proMode ? `${esc(s.specs.motherboard || s.machineName)} · ${esc(s.osName)} ${esc(s.osVersion)}` : 'Tes pilotes PC vérifiés en local, simplement et sans pub') : 'Analyse 100 % locale · Sources officielles uniquement'}</p>
      </div>
      <div class="header-actions">
        ${adminPill}
        <button class="btn btn-outline" id="btnGoBackup">Sauvegarder mes drivers</button>
      </div>
    </header>

    <!-- HERO SCAN CARD WITH LIVE PROGRESS BAR -->
    <section class="hero-card">
      <div class="hero-top-row">
        <div class="hero-left">
          <span class="eyebrow">${state.proMode ? 'Analyse système en temps réel · Mode Pro' : 'Analyse de ton PC'}</span>
          <div>
            <div class="hero-headline-main">${esc(heroMain)}</div>
            <div class="hero-headline-sub">${esc(heroSub)}</div>
          </div>
          <p class="hero-meta">
            ${s ? (state.proMode
              ? `Dernier scan à ${esc(s.lastScanAt)} · ${s.totalDrivers} pilotes analysés · ${esc(s.windowsUpdateNote || '')}`
              : `Dernière vérification à ${esc(s.lastScanAt)} · ${visDrivers.length} composants principaux vérifiés`) : 'Zéro pub · Zéro télémétrie · 100 % local'}
          </p>
        </div>
        <div class="hero-actions">
          <button class="btn btn-primary btn-lg" id="btnHeroScan" ${state.scanning ? 'disabled' : ''}>
            <span class="${state.scanning ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
            ${state.scanning ? 'Analyse en cours...' : 'Lancer le scan'}
          </button>
          ${wuUpdCount > 0 ? `
            <button class="btn btn-dark-ghost" id="btnHeroInstallAll" ${state.busyAction ? 'disabled' : ''}>
              ${state.busyAction === 'install-all' ? 'Installation...' : `Tout mettre à jour (${wuUpdCount})`}
              <span style="color:#EB5E28;display:flex">${ICONS.arrow}</span>
            </button>
          ` : `
            <button class="btn btn-dark-ghost" id="btnHeroViewAll" ${!s ? 'disabled' : ''}>
              Voir tous les composants (${s ? visDrivers.length : '—'})
              <span style="color:#EB5E28;display:flex">${ICONS.arrow}</span>
            </button>
          `}
        </div>
      </div>

      ${state.scanning ? `
        <div class="scan-progress-wrap">
          <div class="scan-progress-top">
            <div>
              <span id="liveProgressStage">${esc(state.scanProgress.stage)}</span>
              <span class="scan-progress-detail" style="margin-left:10px" id="liveProgressDetail">${esc(state.scanProgress.detail)}</span>
            </div>
            <span class="scan-progress-pct" id="liveProgressPct">${state.scanProgress.percent}%</span>
          </div>
          <div class="progress-track">
            <div class="progress-fill" id="liveProgressFill" style="width:${state.scanProgress.percent}%"></div>
          </div>
        </div>
      ` : ''}
    </section>

    ${s ? `
      <!-- METRICS STRIP -->
      <section class="metrics-strip stagger-card">
        <div class="metric-cell">
          <div class="metric-value">${visDrivers.length}</div>
          <div class="metric-label">${state.proMode ? 'Pilotes analysés' : 'Composants vérifiés'}</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${visDrivers.filter(d => !hasActiveUpdate(d) && !d.hasError).length}</div>
          <div class="metric-label">À jour</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value ${updCount > 0 ? 'orange' : ''}">${updCount}</div>
          <div class="metric-label">Mises à jour disponibles</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value ${s.obsoleteDriversCount > 0 ? 'orange' : ''}">${s.obsoleteDriversCount}</div>
          <div class="metric-label">Anciens pilotes nettoyables</div>
        </div>
      </section>

      <!-- RELEVANT PC COMPONENTS GRID -->
      <section>
        <div class="section-header-row">
          <span class="eyebrow muted">Mes composants principaux</span>
          <button class="text-link-orange" id="btnSeeAll">${state.proMode ? 'Voir All Components' : 'Voir tous mes composants'} (${visDrivers.length}) ${ICONS.arrow}</button>
        </div>
        <div class="category-grid">
          ${mainCategories.map((c, idx) => {
            const catUpdDrv = s.drivers.find(d => d.categoryKey === c.key && hasActiveUpdate(d));
            const isUpd = !!catUpdDrv;
            const isErr = c.errorCount > 0;
            const badgeHtml = c.isHardwareInfoOnly
              ? `<span class="badge badge-neutral">Détectée</span>`
              : isErr
                ? `<span class="badge badge-error"><span class="status-dot error"></span>Erreur (${c.errorCount})</span>`
                : isUpd
                  ? `<span class="badge badge-orange"><span class="status-dot orange"></span>MAJ disponible</span>`
                  : `<span class="badge badge-ok"><span class="status-dot ok"></span>À jour</span>`;

            const availVer = catUpdDrv ? (catUpdDrv.hasVendorUpdate ? catUpdDrv.latestVendorVersion : catUpdDrv.availableVersion) : c.availableVersion;
            const cardTitle = state.proMode ? c.primaryDeviceName : (c.simpleDeviceName || c.primaryDeviceName);
            const subText = isUpd && availVer
              ? (state.proMode ? `Nouvelle version ${availVer}` : `Version ${availVer} prête`)
              : (state.proMode ? c.subtitle : (c.simpleSubtitle || c.subtitle));

            return `
              <button class="cat-card stagger-card ${isUpd ? 'has-update' : ''} ${isErr ? 'has-error' : ''}" style="animation-delay:${idx * 0.045}s" data-open-cat="${c.key}">
                <div class="cat-top">
                  <div class="cat-icon-box">${ICONS[c.key] || ICONS.cpu}</div>
                  ${badgeHtml}
                </div>
                <div class="cat-mid">
                  <div class="cat-kicker">${esc(c.label)}</div>
                  <div class="cat-name" title="${esc(c.primaryDeviceName)}">${esc(cardTitle)}</div>
                  <div class="cat-sub ${isUpd ? 'orange' : ''}">${esc(subText)}</div>
                </div>
                <div class="cat-foot">
                  <span>${c.isHardwareInfoOnly ? 'Voir les détails' : isUpd ? 'Voir & mettre à jour' : 'Ouvrir la fiche'}</span>
                  ${ICONS.arrow}
                </div>
              </button>
            `;
          }).join('')}
        </div>
      </section>
    ` : ''}
  `;
}

// ==================== SCREEN 02: ALL COMPONENTS ====================
function renderAllComponents() {
  const s = state.scan;
  if (!s) return renderOverview();

  const visible = getVisibleDrivers();
  const visUpd = visible.filter(d => hasActiveUpdate(d)).length;
  const visErr = visible.filter(d => d.hasError).length;
  const visOk  = visible.filter(d => !hasActiveUpdate(d) && !d.hasError).length;
  const hiddenCount = Math.max(0, s.drivers.length - visible.length);

  const q = state.search.trim().toLowerCase();
  const filtered = visible.filter(d => {
    if (state.filter === 'updates' && !hasActiveUpdate(d)) return false;
    if (state.filter === 'ok' && (hasActiveUpdate(d) || d.hasError)) return false;
    if (state.filter === 'errors' && !d.hasError) return false;
    if (q) {
      const hay = `${d.simpleName || ''} ${d.name} ${d.categoryLabel} ${d.manufacturer} ${d.hardwareId} ${d.infName}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">${state.proMode ? 'Inventaire matériel complet · Mode Pro' : 'Tes composants principaux'}</span>
        <h1 class="page-title">${state.proMode ? 'All Components' : 'Mes composants'}</h1>
        <p class="page-subtitle">${state.proMode
          ? 'Liste complète de tous les pilotes détectés avec Hardware ID, fichiers .inf, versions exactes et retour arrière'
          : 'Noms simplifiés et composants essentiels uniquement. Clique sur un élément pour comprendre son rôle ou le mettre à jour'}</p>
      </div>
      <div class="header-actions">
        <button class="btn btn-primary" id="btnAllScan" ${state.scanning ? 'disabled' : ''}>
          <span class="${state.scanning ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
          ${state.scanning ? 'Scan...' : 'Lancer le scan'}
        </button>
        ${visUpd > 0 ? `
          <button class="btn btn-dark" id="btnAllInstall" ${state.busyAction ? 'disabled' : ''}>
            ${ICONS.download} Tout installer (${visUpd})
          </button>
        ` : ''}
      </div>
    </header>

    <div class="filter-bar">
      <div class="filter-pills">
        <button class="filter-pill ${state.filter === 'all' ? 'active' : ''}" data-filter="all">Tous (${visible.length})</button>
        <button class="filter-pill ${state.filter === 'updates' ? 'active' : ''}" data-filter="updates"><span class="status-dot orange"></span>Mises à jour (${visUpd})</button>
        <button class="filter-pill ${state.filter === 'ok' ? 'active' : ''}" data-filter="ok"><span class="status-dot ok"></span>À jour (${visOk})</button>
        ${visErr > 0 || state.proMode ? `<button class="filter-pill ${state.filter === 'errors' ? 'active' : ''}" data-filter="errors"><span class="status-dot error"></span>Erreurs (${visErr})</button>` : ''}
      </div>
      <div class="search-wrap">
        <span style="color:var(--text-tertiary);display:flex">${ICONS.search}</span>
        <input class="search-input" id="searchInput" type="text" placeholder="${state.proMode ? 'Rechercher un composant, fabricant, INF ou Hardware ID...' : 'Rechercher (ex: Carte graphique, Wi-Fi, Audio)...'}" value="${esc(state.search)}" />
      </div>
    </div>

    <div class="table-card">
      <table class="driver-table">
        <thead>
          <tr>
            <th>Composant</th>
            <th style="width:165px">Catégorie</th>
            ${state.proMode ? `<th style="width:160px">Version</th>` : ''}
            <th style="width:155px">Statut</th>
            <th style="width:145px;text-align:right">Action</th>
          </tr>
        </thead>
        <tbody>
          ${filtered.length === 0 ? `
            <tr><td colspan="${state.proMode ? 5 : 4}" style="text-align:center;padding:42px;color:var(--text-tertiary)">Aucun composant ne correspond à ce filtre.</td></tr>
          ` : filtered.map(d => {
            const ignored = isDriverIgnored(d);
            const activeUpd = hasActiveUpdate(d);
            const updVer = d.hasUpdate ? d.availableVersion : d.latestVendorVersion;
            const statusHtml = d.hasError
              ? `<span class="badge badge-error"><span class="status-dot error"></span>Erreur</span>`
              : ignored
                ? `<span class="badge badge-neutral">Ignorée</span>`
                : activeUpd
                  ? `<span class="badge badge-orange"><span class="status-dot orange"></span>${state.proMode && updVer ? esc(updVer) : 'MAJ dispo'}</span>`
                  : `<span class="badge badge-ok"><span class="status-dot ok"></span>À jour</span>`;
            const actionBtn = d.hasUpdate && !ignored
              ? `<button class="btn btn-primary btn-sm" data-install-id="${d.id}" ${state.busyAction ? 'disabled' : ''}>${ICONS.download} Installer</button>`
              : `<button class="btn btn-outline btn-sm" data-open-id="${d.id}">${state.proMode ? 'Détails' : 'Voir'} ${ICONS.arrow}</button>`;

            return `
              <tr data-row-id="${d.id}">
                <td>
                  <div class="row-name">${esc(displayDriverName(d))}</div>
                  ${state.proMode
                    ? `<div class="row-hwid">${esc(d.hardwareId)}${d.infName ? ' · ' + esc(d.infName) : ''}${d.manufacturer ? ' · ' + esc(d.manufacturer) : ''}</div>`
                    : ''}
                </td>
                <td><span style="font-size:13px;color:var(--text-secondary)">${esc(d.categoryLabel)}</span></td>
                ${state.proMode ? `<td><span class="mono-val">${esc(d.driverVersion)}</span></td>` : ''}
                <td>${statusHtml}</td>
                <td style="text-align:right">${actionBtn}</td>
              </tr>
            `;
          }).join('')}
        </tbody>
      </table>
      ${!state.proMode && hiddenCount > 0 ? `
        <div style="display:flex;align-items:center;justify-content:space-between;padding:14px 20px;border-top:1px solid var(--border-subtle);background:var(--bg-canvas)">
          <span style="font-size:13px;color:var(--text-secondary)">Mode Simple : ${hiddenCount} pilotes système internes masqués pour plus de clarté.</span>
          <button class="text-link-orange" id="btnSwitchToPro" style="font-size:13px">Tout voir en Mode Pro ${ICONS.arrow}</button>
        </div>
      ` : ''}
    </div>
  `;
}

// ==================== SCREEN 03: COMPONENT DETAIL (+ RAM VIEW + EXPLANATION + ROLLBACK) ====================
function renderRamDetail(s) {
  const sticks = s.specs.ramSticks || [];
  return `
    <div class="breadcrumb-bar">
      <button class="btn btn-outline btn-sm" id="btnBackAll">${ICONS.back} Retour à l'accueil</button>
      <span class="eyebrow muted">Mémoire vive (RAM)</span>
    </div>

    <div>
      <h1 class="page-title">${esc(s.specs.ramHeadline || 'Mémoire RAM')}</h1>
      <p class="page-subtitle" style="margin-top:4px">${esc(s.specs.ramMeta)}</p>
    </div>

    <div class="explain-box">
      <div class="explain-title">À savoir sur les pilotes de la RAM</div>
      <div class="explain-text">
        La mémoire RAM n'a <strong>pas besoin de pilote dédié</strong> dans Windows : elle est directement gérée par le <strong>Chipset de ta carte mère</strong> et le <strong>BIOS</strong> (profils XMP / EXPO). Pour optimiser sa stabilité, il suffit de garder le pilote <strong>Carte mère &amp; Chipset</strong> à jour.
      </div>
    </div>

    <div class="panel-card">
      <div class="section-header-row" style="margin-bottom:0">
        <span class="eyebrow muted">Barrettes installées sur ta carte mère</span>
        <button class="text-link-orange" id="btnOpenMbFromRam">Voir la carte mère ${ICONS.arrow}</button>
      </div>
      ${sticks.length === 0 ? `<p class="page-subtitle">Aucune information détaillée de barrette remontée par le BIOS.</p>` :
        sticks.map((st, idx) => `
          <div class="version-row">
            <div>
              <div class="version-title">${state.proMode ? esc(st.slot) : `Barrette ${idx + 1}`} · ${esc(st.capacity)} (${esc(st.speed)})</div>
              ${state.proMode
                ? `<div class="version-meta">Fabricant : ${esc(st.manufacturer)} ${st.partNumber ? `· Référence <span class="mono-code">${esc(st.partNumber)}</span>` : ''}</div>`
                : `<div class="version-meta">Mémoire active et reconnue par Windows</div>`}
            </div>
            <span class="badge badge-ok"><span class="status-dot ok"></span>Détectée</span>
          </div>
        `).join('')}
    </div>
  `;
}

function renderDetail() {
  const s = state.scan;
  if (!s) return renderOverview();
  if (state.selectedCategory === 'ram') return renderRamDetail(s);

  const pool = state.proMode ? s.drivers : getVisibleDrivers();
  let catDrivers = state.selectedCategory
    ? pool.filter(d => d.categoryKey === state.selectedCategory)
    : pool;
  if (catDrivers.length === 0 && state.selectedCategory) {
    catDrivers = s.drivers.filter(d => d.categoryKey === state.selectedCategory);
  }

  const drv = s.drivers.find(d => d.id === state.selectedDriverId) || catDrivers[0] || s.drivers[0];
  if (!drv) {
    return `
      <div class="panel-card" style="align-items:center;padding:48px">
        <h2 class="page-title">Aucun pilote spécifique trouvé ici</h2>
        <button class="btn btn-dark" id="btnBackAll">${ICONS.back} Retour</button>
      </div>
    `;
  }

  const catalogEntries = state.catalogCache[drv.id] || null;
  const ignored = isDriverIgnored(drv);
  const activeUpd = hasActiveUpdate(drv);
  const statusBadge = drv.hasError
    ? `<span class="badge badge-error"><span class="status-dot error"></span>${esc(drv.statusText)}</span>`
    : ignored
      ? `<span class="badge badge-neutral">MAJ ignorée</span>`
      : activeUpd
        ? `<span class="badge badge-orange"><span class="status-dot orange"></span>Mise à jour officielle</span>`
        : `<span class="badge badge-ok"><span class="status-dot ok"></span>À jour</span>`;

  return `
    <div class="breadcrumb-bar">
      <button class="btn btn-outline btn-sm" id="btnBackAll">${ICONS.back} ${state.proMode ? 'Retour à All Components' : 'Retour aux composants'}</button>
      <div class="header-actions">
        ${(drv.hasUpdate || drv.hasVendorUpdate || ignored) ? `
          <button class="btn btn-outline btn-sm" id="btnToggleIgnore" data-ignore-id="${drv.id}">
            ${ICONS.eyeOff} ${ignored ? 'Réactiver cette MAJ' : 'Ignorer cette MAJ'}
          </button>
        ` : ''}
        <span class="eyebrow muted">${esc(drv.categoryLabel)}${drv.statusText ? ' · ' + esc(drv.statusText) : ''}</span>
      </div>
    </div>

    ${catDrivers.length > 1 ? `
      <div class="filter-pills">
        ${catDrivers.slice(0, state.proMode ? 10 : 6).map(cd => {
          const label = displayDriverName(cd);
          return `
            <button class="filter-pill ${cd.id === drv.id ? 'active' : ''}" data-switch-drv="${cd.id}">
              ${hasActiveUpdate(cd) ? '<span class="status-dot orange"></span>' : cd.hasError ? '<span class="status-dot error"></span>' : ''}
              ${esc(label.length > 34 ? label.slice(0, 34) + '…' : label)}
            </button>
          `;
        }).join('')}
      </div>
    ` : ''}

    <div>
      <div style="display:flex;align-items:center;gap:14px;flex-wrap:wrap">
        <h1 class="page-title">${esc(displayDriverName(drv))}</h1>
        ${statusBadge}
      </div>
      ${state.proMode ? `
        <div class="meta-pills">
          <span class="meta-pill" id="copyHwid" title="Cliquer pour copier">HWID: ${esc(drv.hardwareId)}</span>
          <span class="meta-pill">INF: ${esc(drv.infName)}</span>
          <span class="meta-pill" style="font-family:var(--font-display)">Fabricant : ${esc(drv.manufacturer)}</span>
        </div>
      ` : ''}
    </div>

    <!-- PLAIN-FRENCH EXPLANATION CARD -->
    <div class="explain-box stagger-card">
      <div class="explain-title">À quoi sert ce composant ?</div>
      <div class="explain-text">${esc(drv.explanation)}</div>
    </div>

    <!-- VERSION COMPARISON -->
    <section class="two-col-grid">
      <div class="detail-card light">
        <div>
          <span class="eyebrow muted">${state.proMode ? 'Version installée sur ton PC' : 'Sur ton PC actuellement'}</span>
          <div class="big-version">${drv.installedFriendlyVersion ? esc(drv.installedFriendlyVersion) : (state.proMode ? esc(drv.driverVersion) : (drv.hasError ? 'Attention' : 'Installé'))}</div>
          <div class="spec-list" style="margin-top:16px">
            <div class="spec-row"><span class="spec-label">Dernière mise à jour</span><span class="spec-val">${esc(drv.driverDate)}</span></div>
            <div class="spec-row"><span class="spec-label">${state.proMode ? 'Signature numérique' : 'Sécurité'}</span><span class="spec-val">${drv.isSigned ? (state.proMode ? 'Signé WHQL ✓' : 'Officiel & vérifié ✓') : 'Non signé'}</span></div>
            ${state.proMode ? `
              ${drv.installedFriendlyVersion ? `<div class="spec-row"><span class="spec-label">Version WMI Windows</span><span class="spec-val mono-code">${esc(drv.driverVersion)}</span></div>` : ''}
              <div class="spec-row"><span class="spec-label">Fournisseur</span><span class="spec-val">${esc(drv.driverProvider)}</span></div>
              <div class="spec-row"><span class="spec-label">Fichier INF</span><span class="spec-val mono-code">${esc(drv.infName)}</span></div>
            ` : ''}
          </div>
        </div>
        <div>
          <button class="btn btn-outline btn-full" id="btnExportOne" ${state.busyAction ? 'disabled' : ''}>
            ${ICONS.folder} Sauvegarder ce pilote
          </button>
          <p class="helper-caption">${state.proMode && drv.transparentCommand ? `<span class="mono-code">${esc(drv.transparentCommand)}</span>` : 'Garde une copie de secours avant toute modification.'}</p>
        </div>
      </div>

      ${(() => {
        const hasWuUpd = drv.hasUpdate && !ignored;
        const hasVendorUpd = drv.hasVendorUpdate && !ignored;
        const isDownloadingThis = state.downloadState && state.downloadState.driverId === drv.id;
        return `
      <div class="detail-card dark ${(hasWuUpd || hasVendorUpd) ? 'highlight' : ''}">
        <div>
          <span class="eyebrow">${hasVendorUpd ? esc(drv.latestVendorChannel || 'Nouvelle version constructeur') : hasWuUpd ? 'Nouvelle version officielle' : 'État des mises à jour'}</span>
          <div class="big-version">${hasVendorUpd ? esc(drv.latestVendorVersion) : hasWuUpd ? (state.proMode ? esc(drv.availableVersion) : 'Mise à jour prête') : 'À jour'}</div>
          ${hasVendorUpd ? `
            <div class="spec-list" style="margin-top:16px">
              <div class="spec-row"><span class="spec-label">Source</span><span class="spec-val">${esc(drv.latestVendorChannel || 'Constructeur officiel')}</span></div>
              ${drv.latestVendorDate ? `<div class="spec-row"><span class="spec-label">Publication</span><span class="spec-val">${esc(drv.latestVendorDate)}</span></div>` : ''}
              <div class="spec-row"><span class="spec-label">Installation</span><span class="spec-val">Téléchargement direct dans DRIVR</span></div>
            </div>
          ` : hasWuUpd ? `
            <div class="spec-list" style="margin-top:16px">
              ${state.proMode ? `<div class="spec-row"><span class="spec-label">Paquet</span><span class="spec-val">${esc(drv.availableTitle || drv.name)}</span></div>` : ''}
              <div class="spec-row"><span class="spec-label">Date</span><span class="spec-val">${esc(drv.availableDate || 'Officiel')}</span></div>
              <div class="spec-row"><span class="spec-label">Source</span><span class="spec-val">${esc(drv.updateSource)}</span></div>
              ${drv.availableSizeMb ? `<div class="spec-row"><span class="spec-label">Taille</span><span class="spec-val">${drv.availableSizeMb} Mo</span></div>` : ''}
            </div>
          ` : `
            <p class="helper-caption" style="margin-top:14px;font-size:13px;line-height:1.55">
              ${state.proMode
                ? 'Windows Update indique que ce pilote est à jour. Pour les GPU et chipsets récents, les constructeurs publient parfois une version plus récente sur leur portail officiel.'
                : 'Tout est bon ! Tu as déjà la dernière version recommandée.'}
            </p>
          `}

          ${isDownloadingThis ? `
            <div class="scan-progress-wrap" style="margin-top:16px;padding:12px 14px">
              <div class="scan-progress-top" style="font-size:12px">
                <span id="liveDlMeta">${state.downloadState.totalMb > 0 ? `${state.downloadState.downloadedMb} / ${state.downloadState.totalMb} Mo · ${state.downloadState.speedMbSec} Mo/s` : esc(state.downloadState.stage)}</span>
                <span class="scan-progress-pct" id="liveDlPct">${state.downloadState.percent}%</span>
              </div>
              <div class="progress-track">
                <div class="progress-fill" id="liveDlFill" style="width:${state.downloadState.percent}%"></div>
              </div>
            </div>
          ` : ''}
        </div>
        <div style="display:flex;flex-direction:column;gap:10px">
          ${hasVendorUpd && drv.latestVendorDownloadUrl ? `
            <button class="btn btn-primary btn-full" id="btnDownloadVendor" ${state.busyAction ? 'disabled' : ''}>
              ${ICONS.download} ${isDownloadingThis ? 'Téléchargement en cours...' : `Télécharger & installer (${esc(drv.latestVendorVersion)})`}
            </button>
          ` : ''}
          ${hasWuUpd ? `
            <button class="btn ${hasVendorUpd ? 'btn-dark-ghost' : 'btn-primary'} btn-full" id="btnInstallOne" ${state.busyAction ? 'disabled' : ''}>
              ${ICONS.download} ${state.busyAction === 'install-' + drv.id ? 'Installation...' : (state.proMode ? `Installer via Windows Update (${esc(drv.availableVersion)})` : 'Installer la mise à jour')}
            </button>
          ` : ''}
          ${drv.officialVendorUrl ? `
            <button class="btn ${(hasWuUpd || hasVendorUpd) ? 'btn-dark-ghost' : 'btn-primary'} btn-full" data-open-url="${esc(drv.officialVendorUrl)}">
              ${state.proMode ? esc(drv.officialVendorLabel || 'Portail officiel constructeur') : 'Site officiel du constructeur'} ${ICONS.ext}
            </button>
          ` : ''}
          ${state.proMode ? `
            <button class="btn btn-dark-ghost btn-full" data-open-url="${esc(drv.catalogSearchUrl)}">
              Ouvrir Microsoft Update Catalog ${ICONS.ext}
            </button>
          ` : ''}
        </div>
      </div>`;
      })()}
    </section>

    <!-- PREVIOUS VERSIONS & ROLLBACK PANEL -->
    <section class="panel-card">
      <div class="section-header-row" style="margin-bottom:0">
        <div>
          <span class="eyebrow muted">Versions précédentes &amp; retour en arrière</span>
          <p class="page-subtitle" style="margin-top:2px">Utile si une mise à jour récente cause un bug ou une perte de performances</p>
        </div>
        <div class="header-actions">
          ${drv.previousVersionsUrl ? `
            <button class="btn btn-outline btn-sm" data-open-url="${esc(drv.previousVersionsUrl)}">${state.proMode ? esc(drv.previousVersionsLabel) : 'Archives officielles'} ${ICONS.ext}</button>
          ` : ''}
          <button class="btn btn-dark btn-sm" id="btnSearchCatalog" ${state.catalogLoading ? 'disabled' : ''}>
            ${ICONS.history} ${state.catalogLoading ? 'Recherche...' : (state.proMode ? 'Charger toutes les versions (Catalog)' : 'Chercher d\'anciennes versions')}
          </button>
        </div>
      </div>

      ${drv.localOlderVersions && drv.localOlderVersions.length > 0 ? `
        <div style="display:flex;flex-direction:column;gap:8px">
          <div style="font-size:12px;font-weight:600;color:var(--text-secondary)">${state.proMode ? 'Déjà présentes sur ton PC (Driver Store local) :' : 'Déjà sauvegardées sur ton PC :'}</div>
          ${drv.localOlderVersions.map(lv => `
            <div class="version-row">
              <div>
                ${state.proMode ? `
                  <div class="version-title">Version <span class="mono-code">${esc(lv.version)}</span> · ${esc(lv.provider)}</div>
                  <div class="version-meta">Date : ${esc(lv.date || '—')} · Paquet <span class="mono-code">${esc(lv.publishedName)}</span> (${esc(lv.sizeFormatted)})</div>
                ` : `
                  <div class="version-title">Ancienne version du ${esc(lv.date || '—')}</div>
                  <div class="version-meta">Prête à restaurer hors-ligne (${esc(lv.sizeFormatted)})</div>
                `}
              </div>
              <button class="btn btn-outline btn-sm" data-rollback-inf="${esc(lv.publishedName)}" ${state.busyAction ? 'disabled' : ''}>
                ${ICONS.history} Revenir à cette version
              </button>
            </div>
          `).join('')}
        </div>
      ` : ''}

      ${catalogEntries ? `
        <div style="display:flex;flex-direction:column;gap:8px">
          <div style="font-size:12px;font-weight:600;color:var(--text-secondary)">${state.proMode ? 'Historique Microsoft Update Catalog (récentes et antérieures) :' : 'Autres versions officielles disponibles :'}</div>
          ${catalogEntries.length === 0 ? `<p class="page-subtitle">Aucune version supplémentaire trouvée dans le catalogue officiel pour ce composant.</p>` :
            catalogEntries.map(ce => `
              <div class="version-row">
                <div>
                  <div class="version-title">${esc(ce.title)}</div>
                  <div class="version-meta">
                    ${state.proMode ? `Version <span class="mono-code">${esc(ce.version || '—')}</span> · ` : ''}${esc(ce.lastUpdated)} · ${esc(ce.size)}
                    ${ce.isOlderThanCurrent ? ' · <span style="color:var(--bg-brand);font-weight:600">Version antérieure</span>' : ''}
                  </div>
                </div>
                <button class="btn btn-outline btn-sm" data-open-url="${esc(ce.detailsUrl)}">${state.proMode ? 'Télécharger .cab' : 'Télécharger'} ${ICONS.ext}</button>
              </div>
            `).join('')}
        </div>
      ` : ''}
    </section>
  `;
}

// ==================== SCREEN 03B: PC HEALTH (SSD SMART, BATTERY & BSOD CRASHES) ====================
function renderHealth() {
  const h = state.health;
  const disks = h?.disks || [];
  const crashes = h?.crashes || [];
  const maxTemp = disks.reduce((m, d) => (d.temperatureC && d.temperatureC > m ? d.temperatureC : m), 0);
  const minLife = disks.filter(d => d.remainingLifePercent != null).reduce((m, d) => Math.min(m, d.remainingLifePercent), 100);
  const hasLife = disks.some(d => d.remainingLifePercent != null);

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Diagnostic matériel local</span>
        <h1 class="page-title">Santé PC &amp; Crashs pilotes</h1>
        <p class="page-subtitle">Surveille l'usure de tes SSD (SMART) et identifie immédiatement quel pilote a causé un écran bleu ou un crash</p>
      </div>
      <div class="header-actions">
        <button class="btn btn-outline" id="btnCopyConfig" ${!h ? 'disabled' : ''}>
          ${ICONS.copy} Copier ma config PC
        </button>
        <button class="btn btn-primary" id="btnRefreshHealth" ${state.healthLoading ? 'disabled' : ''}>
          <span class="${state.healthLoading ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
          ${state.healthLoading ? 'Analyse...' : 'Réanalyser'}
        </button>
      </div>
    </header>

    ${!h || state.healthLoading ? `
      <div class="panel-card" style="align-items:center;padding:54px">
        <div class="eyebrow">Inspection locale</div>
        <h2 style="font-size:22px;font-weight:700">Lecture SMART des disques et journaux Windows...</h2>
        <p class="page-subtitle">Vérification 100 % locale sans envoyer aucune donnée en ligne.</p>
      </div>
    ` : `
      <section class="metrics-strip">
        <div class="metric-cell">
          <div class="metric-value">${disks.filter(d => d.isHealthy).length}/${disks.length || 1}</div>
          <div class="metric-label">Disques en bonne santé</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${hasLife ? minLife + ' %' : 'Sain'}</div>
          <div class="metric-label">Durée de vie SSD</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value ${maxTemp >= 65 ? 'orange' : ''}">${maxTemp > 0 ? maxTemp + ' °C' : '—'}</div>
          <div class="metric-label">Température SSD max</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value ${crashes.length > 0 ? 'orange' : ''}">${crashes.length}</div>
          <div class="metric-label">Alertes pilotes (30 jours)</div>
        </div>
      </section>

      <!-- SSD / DISK SMART HEALTH -->
      <section class="panel-card">
        <div class="section-header-row" style="margin-bottom:0">
          <div>
            <span class="eyebrow muted">${state.proMode ? '01 / Santé disques & SSD (SMART / WMI)' : 'Santé de tes disques & SSD'}</span>
            <p class="page-subtitle" style="margin-top:2px">Usure des cellules mémoire, température et état global</p>
          </div>
        </div>
        <div style="display:flex;flex-direction:column;gap:12px">
          ${disks.length === 0 ? `<p class="page-subtitle">Aucun disque physique détecté.</p>` : disks.map(dk => {
            const life = dk.remainingLifePercent;
            const barCls = life != null && life < 30 ? 'err' : life != null && life < 70 ? 'warn' : '';
            return `
              <div class="version-row" style="flex-direction:column;align-items:stretch;gap:8px">
                <div style="display:flex;align-items:center;justify-content:space-between;gap:12px">
                  <div>
                    <div class="version-title">${esc(state.proMode ? dk.model : (dk.simpleName || dk.model))} · ${esc(dk.sizeFormatted)}</div>
                    <div class="version-meta">
                      ${esc(dk.mediaType)}${dk.temperatureC ? ` · ${dk.temperatureC} °C` : ''}${state.proMode && dk.powerOnHours ? ` · ${dk.powerOnHours} h d'utilisation` : ''}${state.proMode ? ` · Erreurs R/W : ${dk.readErrors}/${dk.writeErrors}` : ''}
                    </div>
                  </div>
                  <div style="display:flex;align-items:center;gap:10px">
                    ${life != null ? `<span class="mono-val" style="font-weight:700">${life} % vie</span>` : ''}
                    <span class="badge ${dk.isHealthy ? 'badge-ok' : 'badge-error'}"><span class="status-dot ${dk.isHealthy ? 'ok' : 'error'}"></span>${esc(dk.healthStatus)}</span>
                  </div>
                </div>
                ${life != null ? `
                  <div class="health-bar-track">
                    <div class="health-bar-fill ${barCls}" style="width:${life}%"></div>
                  </div>
                ` : ''}
              </div>
            `;
          }).join('')}
        </div>
      </section>

      ${h.battery && h.battery.hasBattery ? `
        <section class="panel-card">
          <span class="eyebrow muted">Batterie PC portable</span>
          <div class="version-row">
            <div>
              <div class="version-title">Charge actuelle : ${h.battery.chargePercent} % · ${esc(h.battery.status)}</div>
              <div class="version-meta">${h.battery.healthPercent != null ? `Capacité restante par rapport au neuf : ${h.battery.healthPercent} %` : 'Batterie détectée par Windows'}</div>
            </div>
            <span class="badge badge-ok"><span class="status-dot ok"></span>Active</span>
          </div>
        </section>
      ` : ''}

      <!-- DRIVER CRASHES & BSOD DIAGNOSTIC -->
      <section class="panel-card">
        <div class="section-header-row" style="margin-bottom:0">
          <div>
            <span class="eyebrow muted">${state.proMode ? '02 / Diagnostic Crashs & BSOD (EventLog + Minidump)' : 'Diagnostic crashs & écrans bleus (30 jours)'}</span>
            <p class="page-subtitle" style="margin-top:2px">Repère automatiquement les plantages de pilotes graphiques (TDR), écrans bleus et redémarrages critiques</p>
          </div>
          ${h.minidumpCount > 0 ? `<span class="badge badge-orange">${h.minidumpCount} fichier(s) Minidump</span>` : ''}
        </div>

        ${crashes.length === 0 ? `
          <div class="explain-box" style="border-left-color:var(--status-ok)">
            <div class="explain-title" style="color:var(--status-ok)">Système stable ✓</div>
            <div class="explain-text">Aucun écran bleu (BSOD) ni crash de pilote graphique détecté au cours des 30 derniers jours.</div>
          </div>
        ` : `
          <div style="display:flex;flex-direction:column;gap:10px">
            ${crashes.map(cr => `
              <div class="crash-card ${cr.severity === 'error' ? 'error' : ''}">
                <div style="flex:1">
                  <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap">
                    <span class="version-title">${esc(cr.title)}</span>
                    <span class="mono-val">${esc(cr.timestamp)}</span>
                  </div>
                  <div class="version-meta" style="margin-top:4px;line-height:1.5;color:var(--text-primary)">${esc(cr.summaryFr)}</div>
                  ${state.proMode && cr.rawDetail ? `<div class="version-meta mono-code" style="margin-top:5px;font-size:11px">${esc(cr.rawDetail)}</div>` : ''}
                </div>
                ${cr.suspectedCategory ? `
                  <button class="btn btn-outline btn-sm" style="flex-shrink:0" data-open-crash-cat="${esc(cr.suspectedCategory)}">
                    Voir le pilote ${ICONS.arrow}
                  </button>
                ` : ''}
              </div>
            `).join('')}
          </div>
        `}
      </section>
    `}
  `;
}

// ==================== SCREEN 03C: APPLICATIONS UPDATER (NATIVE WINDOWS WINGET) ====================
function renderApps() {
  const ap = state.apps;
  const list = ap?.updates || [];

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Gestionnaire natif Windows (Winget)</span>
        <h1 class="page-title">Applications à mettre à jour</h1>
        <p class="page-subtitle">Mets à jour tes logiciels (Discord, Chrome, VLC, 7-Zip, Steam…) via la source officielle Microsoft Winget, sans pub</p>
      </div>
      <div class="header-actions">
        <button class="btn btn-outline" id="btnRefreshApps" ${state.appsLoading || state.upgradingAppId ? 'disabled' : ''}>
          <span class="${state.appsLoading ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
          ${state.appsLoading ? 'Recherche...' : 'Vérifier les applis'}
        </button>
        ${list.length > 0 ? `
          <button class="btn btn-primary" id="btnUpgradeAllApps" ${state.upgradingAppId ? 'disabled' : ''}>
            ${ICONS.download} ${state.upgradingAppId === '__all__' ? 'Mise à jour...' : `Tout mettre à jour (${list.length})`}
          </button>
        ` : ''}
      </div>
    </header>

    ${!ap || state.appsLoading ? `
      <div class="panel-card" style="align-items:center;padding:54px">
        <div class="eyebrow">Windows Winget</div>
        <h2 style="font-size:22px;font-weight:700">Recherche des mises à jour d'applications...</h2>
        <p class="page-subtitle">Interrogation locale du catalogue officiel Microsoft Winget (quelques secondes).</p>
      </div>
    ` : !ap.wingetAvailable ? `
      <div class="panel-card">
        <div class="explain-box">
          <div class="explain-title">Winget non détecté</div>
          <div class="explain-text">${esc(ap.statusNote)}</div>
        </div>
      </div>
    ` : list.length === 0 ? `
      <div class="panel-card">
        <div class="explain-box" style="border-left-color:var(--status-ok)">
          <div class="explain-title" style="color:var(--status-ok)">Toutes tes applications sont à jour ✓</div>
          <div class="explain-text">${esc(ap.statusNote)}</div>
        </div>
      </div>
    ` : `
      <div class="table-card">
        <table class="driver-table">
          <thead>
            <tr>
              <th>Application</th>
              <th style="width:155px">Installée</th>
              <th style="width:165px">Disponible</th>
              <th style="width:160px;text-align:right">Action</th>
            </tr>
          </thead>
          <tbody>
            ${list.map(pkg => {
              const busyThis = state.upgradingAppId === pkg.packageId || state.upgradingAppId === '__all__';
              return `
                <tr>
                  <td>
                    <div class="row-name">${esc(pkg.name)}</div>
                    ${state.proMode ? `<div class="row-hwid">${esc(pkg.packageId)} · ${esc(pkg.source)}</div>` : ''}
                  </td>
                  <td><span class="mono-val">${esc(pkg.installedVersion)}</span></td>
                  <td><span class="badge badge-orange"><span class="status-dot orange"></span>${esc(pkg.availableVersion)}</span></td>
                  <td style="text-align:right">
                    <button class="btn btn-primary btn-sm" data-upgrade-pkg="${esc(pkg.packageId)}" ${state.upgradingAppId ? 'disabled' : ''}>
                      ${ICONS.download} ${busyThis ? 'MAJ...' : 'Mettre à jour'}
                    </button>
                  </td>
                </tr>
              `;
            }).join('')}
          </tbody>
        </table>
      </div>
    `}
  `;
}

// ==================== SCREEN 04: FILE & OBSOLETE DRIVER CLEANER ====================
function renderCleaner() {
  const cl = state.cleaner;
  const s = state.scan;
  const isAdmin = !!s?.isAdmin;
  const cleanableFileBytes = cl ? cl.categories.reduce((a, c) => a + c.sizeBytes, 0) : 0;
  const cleanableFileCount = cl ? cl.categories.reduce((a, c) => a + c.fileCount, 0) : 0;
  const obsoleteCount = cl?.obsoleteDrivers?.length || 0;
  const needsAdminAnywhere = cl && !isAdmin && (cl.categories.some(c => c.requiresAdmin) || obsoleteCount > 0);
  const canCleanAllNow = cl && isAdmin && cl.totalReclaimableBytes > 0;
  const displayedObsolete = cl ? (state.showAllObsoleteDrivers ? cl.obsoleteDrivers : cl.obsoleteDrivers.slice(0, state.proMode ? 25 : 10)) : [];

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Entretien système sécurisé</span>
        <h1 class="page-title">Nettoyage fichiers &amp; pilotes</h1>
        <p class="page-subtitle">Libère de l'espace disque en supprimant uniquement les caches temporaires et les anciens pilotes remplacés</p>
      </div>
      <div class="header-actions">
        ${canCleanAllNow ? `
          <button class="btn btn-primary" id="btnCleanEverything" ${state.busyAction ? 'disabled' : ''}>
            ${ICONS.trash} ${state.busyAction === 'clean-all' ? 'Nettoyage complet...' : `Tout nettoyer (${esc(cl.totalReclaimableFormatted)})`}
          </button>
        ` : needsAdminAnywhere ? `
          <button class="btn btn-primary" id="btnCleanerElevate">
            ${ICONS.shield} Relancer en Administrateur (${esc(cl.totalReclaimableFormatted)})
          </button>
        ` : ''}
        <button class="btn btn-outline" id="btnRefreshCleaner" ${state.cleanerLoading ? 'disabled' : ''}>
          <span class="${state.cleanerLoading ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
          ${state.cleanerLoading ? 'Calcul...' : 'Réanalyser l\'espace'}
        </button>
      </div>
    </header>

    ${!cl || state.cleanerLoading ? `
      <div class="panel-card" style="align-items:center;padding:54px">
        <div class="eyebrow">Analyse en cours</div>
        <h2 style="font-size:22px;font-weight:700">Calcul de l'espace récupérable...</h2>
        <p class="page-subtitle">Inspection des dossiers temporaires, caches GPU et anciens paquets du Driver Store.</p>
      </div>
    ` : `
      <section class="metrics-strip stagger-card">
        <div class="metric-cell">
          <div class="metric-value ${cl.totalReclaimableBytes > 0 ? 'orange' : ''}">${esc(cl.totalReclaimableFormatted)}</div>
          <div class="metric-label">Espace total récupérable</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${esc(formatBytesShort(cleanableFileBytes))}</div>
          <div class="metric-label">Fichiers temporaires (${cleanableFileCount})</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${obsoleteCount}</div>
          <div class="metric-label">Anciens pilotes remplacés</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${esc(cl.obsoleteDriversSizeFormatted)}</div>
          <div class="metric-label">Taille anciens pilotes</div>
        </div>
      </section>

      <!-- FILE CLEANER CARD -->
      <section class="panel-card">
        <div class="section-header-row" style="margin-bottom:0">
          <div>
            <span class="eyebrow muted">${state.proMode ? '01 / Fichiers temporaires & caches' : 'Fichiers temporaires & caches'}</span>
            <p class="page-subtitle" style="margin-top:2px">Tes fichiers personnels (Documents, Photos, Bureau) ne sont jamais touchés</p>
          </div>
          <div class="header-actions">
            ${cl.categories.length > 0 ? `
              <button class="btn btn-outline btn-sm" id="btnSelectAllFiles">
                ${state.selectedCleanerIds.size === cl.categories.length ? 'Tout désélectionner' : 'Tout sélectionner'}
              </button>
            ` : ''}
            ${cleanableFileBytes > 0 ? `
              <button class="btn ${obsoleteCount > 0 && isAdmin ? 'btn-outline' : 'btn-primary'}" id="btnRunFileClean" ${state.busyAction ? 'disabled' : ''}>
                ${ICONS.trash} ${state.busyAction === 'clean-files' ? 'Nettoyage...' : `Nettoyer les fichiers (${esc(formatBytesShort(cleanableFileBytes))})`}
              </button>
            ` : `
              <span class="badge badge-ok"><span class="status-dot ok"></span>Fichiers déjà propres</span>
            `}
          </div>
        </div>

        <div style="display:flex;flex-direction:column;gap:10px">
          ${cl.categories.map(cat => {
            const lockInfo = cat.requiresAdmin
              ? `<div class="version-meta" style="color:var(--bg-brand);margin-top:3px">Droits administrateur requis pour vider les ${esc(cat.lockedSizeFormatted)} système</div>`
              : (state.proMode && cat.lockedFileCount > 0)
                ? `<div class="version-meta" style="color:var(--text-tertiary);margin-top:3px">${cat.lockedFileCount} fichier${cat.lockedFileCount > 1 ? 's' : ''} en cours d'utilisation par Windows (${esc(cat.lockedSizeFormatted)}, ignorés par sécurité)</div>`
                : '';
            return `
              <label class="cleaner-item" style="cursor:pointer;${cat.sizeBytes === 0 && !cat.requiresAdmin ? 'opacity:0.72' : ''}">
                <div class="cleaner-left">
                  <input type="checkbox" class="custom-check" data-clean-id="${cat.id}" ${state.selectedCleanerIds.has(cat.id) ? 'checked' : ''} />
                  <div>
                    <div class="version-title">${esc(cat.name)}</div>
                    <div class="version-meta">
                      ${esc(cat.description)}${state.proMode ? ` · <span class="mono-code">${esc(cat.pathDisplay)}</span> (${cat.fileCount} nettoyables)` : ''}
                    </div>
                    ${lockInfo}
                  </div>
                </div>
                ${cat.sizeBytes === 0 && !cat.requiresAdmin
                  ? `<span class="badge badge-ok"><span class="status-dot ok"></span>Propre</span>`
                  : `<span class="size-badge">${esc(cat.sizeFormatted)}</span>`}
              </label>
            `;
          }).join('')}
        </div>
      </section>

      <!-- OBSOLETE UNUSED DRIVERS CLEANER -->
      <section class="panel-card" id="obsoleteDriversSection">
        <div class="section-header-row" style="margin-bottom:0">
          <div>
            <span class="eyebrow muted">${state.proMode ? '02 / Anciens pilotes remplacés (Driver Store)' : 'Anciens pilotes remplacés'}</span>
            <p class="page-subtitle" style="margin-top:2px">Windows conserve les vieilles versions après chaque mise à jour (${esc(cl.obsoleteDriversSizeFormatted)}). Les pilotes actifs sont 100 % protégés.</p>
          </div>
          ${obsoleteCount > 0 ? `
            <div class="header-actions">
              <button class="btn btn-outline btn-sm" id="btnSelectAllObsolete">
                ${state.selectedObsoleteInfs.size === obsoleteCount ? 'Tout désélectionner' : `Tout sélectionner (${obsoleteCount})`}
              </button>
              ${isAdmin ? `
                <button class="btn ${cleanableFileBytes === 0 ? 'btn-primary' : 'btn-dark'}" id="btnCleanDrivers" ${state.busyAction || state.selectedObsoleteInfs.size === 0 ? 'disabled' : ''}>
                  ${ICONS.trash} ${state.busyAction === 'clean-drivers' ? 'Suppression...' : `Supprimer (${state.selectedObsoleteInfs.size})`}
                </button>
              ` : `
                <button class="btn btn-primary" id="btnCleanerElevateDrivers">
                  ${ICONS.shield} Administrateur requis
                </button>
              `}
            </div>
          ` : ''}
        </div>

        ${obsoleteCount === 0 ? `
          <div class="explain-box" style="border-left-color:var(--status-ok)">
            <div class="explain-title" style="color:var(--status-ok)">Tout est déjà propre</div>
            <div class="explain-text">Aucun ancien pilote inutilisé détecté sur ton PC.</div>
          </div>
        ` : `
          <div style="display:flex;flex-direction:column;gap:8px">
            ${displayedObsolete.map(d => `
              <label class="cleaner-item" style="cursor:pointer">
                <div class="cleaner-left">
                  <input type="checkbox" class="custom-check" data-obsolete-inf="${esc(d.publishedName)}" ${state.selectedObsoleteInfs.has(d.publishedName) ? 'checked' : ''} />
                  <div>
                    ${state.proMode ? `
                      <div class="version-title">${esc(d.provider)} · ${esc(d.className)} <span class="mono-code" style="font-size:12px;color:var(--text-tertiary)">(${esc(d.publishedName)} · ${esc(d.originalName)})</span></div>
                      <div class="version-meta">Version <span class="mono-code">${esc(d.version)}</span> · ${esc(d.date || '—')} · ${esc(d.reason)}</div>
                    ` : `
                      <div class="version-title">Ancien pilote ${esc(d.provider || d.className || 'système')}</div>
                      <div class="version-meta">${esc(d.className || 'Système')} · Remplacé par une version plus récente${d.date ? ` · ${esc(d.date)}` : ''}</div>
                    `}
                  </div>
                </div>
                <span class="size-badge">${esc(d.sizeFormatted)}</span>
              </label>
            `).join('')}
            ${obsoleteCount > displayedObsolete.length ? `
              <button class="btn btn-outline btn-sm" id="btnToggleAllObsolete" style="align-self:center;margin-top:6px">
                Afficher tous les anciens pilotes (${obsoleteCount})
              </button>
            ` : (state.showAllObsoleteDrivers && obsoleteCount > 10 ? `
              <button class="btn btn-outline btn-sm" id="btnToggleAllObsolete" style="align-self:center;margin-top:6px">
                Réduire la liste
              </button>
            ` : '')}
          </div>
        `}
      </section>
    `}
  `;
}

// ==================== SCREEN 04B: FPS & GAMING OPTIMIZATION ====================
function renderOptimize() {
  const o = state.opt;
  const isAdmin = !!(o?.isAdmin ?? state.scan?.isAdmin);
  const tweaks = o?.tweaks || [];
  const filteredTweaks = state.optFilter === 'all'
    ? tweaks
    : tweaks.filter(t => t.category === state.optFilter);

  const pendingAdminCount = tweaks.filter(t => t.requiresAdmin && !t.isEnabled).length;
  const startups = o?.startupApps || [];
  const activeStartupsCount = startups.filter(x => x.isEnabled).length;

  const impactBadge = (impact) => {
    if (impact === 'Élevé') return `<span class="badge badge-orange">Impact élevé</span>`;
    if (impact === 'Latence') return `<span class="badge badge-ok">Input lag</span>`;
    return `<span class="badge badge-neutral">Impact moyen</span>`;
  };

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Performance &amp; latence gaming</span>
        <h1 class="page-title">Optimisation FPS</h1>
        <p class="page-subtitle">Réglages Windows vérifiés et 100 % réversibles pour stabiliser tes FPS, réduire l'input lag et alléger l'arrière-plan</p>
      </div>
      <div class="header-actions">
        ${o && o.appliedCount < o.totalCount ? `
          <button class="btn btn-primary" id="btnApplyGamingProfile" ${state.busyAction ? 'disabled' : ''}>
            ${ICONS.zap} ${state.busyAction === 'opt-profile' ? 'Application...' : 'Appliquer le profil Gaming'}
          </button>
        ` : o ? `
          <span class="badge badge-ok" style="height:40px;padding:0 16px;font-size:13px"><span class="status-dot ok"></span>Profil Gaming actif</span>
        ` : ''}
        ${o && o.appliedCount > 0 ? `
          <button class="btn btn-outline" id="btnRestoreOptDefaults" ${state.busyAction ? 'disabled' : ''}>
            ${ICONS.reset} ${state.busyAction === 'opt-restore' ? 'Restauration...' : 'Par défaut'}
          </button>
        ` : ''}
        <button class="btn btn-outline" id="btnRefreshOpt" ${state.optLoading ? 'disabled' : ''}>
          <span class="${state.optLoading ? 'spin' : ''}" style="display:flex">${ICONS.scan}</span>
          ${state.optLoading ? 'Analyse...' : 'Actualiser'}
        </button>
      </div>
    </header>

    ${!o || state.optLoading ? `
      <div class="panel-card" style="align-items:center;padding:54px">
        <div class="eyebrow">Inspection système</div>
        <h2 style="font-size:22px;font-weight:700">Lecture des réglages Windows en cours...</h2>
        <p class="page-subtitle">Vérification du plan d'alimentation, HAGS, Mode Jeu, Game DVR, priorité MMCSS et programmes au démarrage.</p>
      </div>
    ` : `
      <section class="metrics-strip stagger-card">
        <div class="metric-cell">
          <div class="metric-value ${o.scorePercent >= 75 ? '' : 'orange'}" style="${o.scorePercent >= 75 ? 'color:var(--status-ok)' : ''}">${o.scorePercent} %</div>
          <div class="metric-label">Score Gaming</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${o.appliedCount} / ${o.totalCount}</div>
          <div class="metric-label">Optimisations actives</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value" style="font-size:19px;line-height:1.25">${esc(o.activePowerPlanName)}</div>
          <div class="metric-label">Plan d'alimentation actif</div>
        </div>
        <div class="metric-cell">
          <div class="metric-value">${o.ramTotalGb > 0 ? `${o.ramUsedGb} / ${o.ramTotalGb} Go` : '—'}</div>
          <div class="metric-label">Mémoire utilisée (${o.ramUsagePercent} %)</div>
        </div>
      </section>

      ${!isAdmin && pendingAdminCount > 0 ? `
        <div class="vendor-banner">
          <div>
            <div class="eyebrow" style="margin-bottom:3px">Réglages système disponibles</div>
            <div style="font-size:14px;font-weight:700;color:var(--text-primary)">
              ${pendingAdminCount} optimisation${pendingAdminCount > 1 ? 's avancées nécessitent' : ' avancée nécessite'} le mode Administrateur (HAGS, priorité MMCSS, réseau)
            </div>
            <div class="page-subtitle" style="margin-top:2px">Les autres réglages (Mode Jeu, Plan d'alimentation, Xbox DVR, Souris, Transparence) fonctionnent déjà sans droits admin.</div>
          </div>
          <button class="btn btn-primary btn-sm" id="btnOptElevate">
            ${ICONS.shield} Relancer en Administrateur
          </button>
        </div>
      ` : ''}

      <!-- SECTION 01: FPS & LATENCY TWEAKS -->
      <section class="panel-card">
        <div class="section-header-row" style="margin-bottom:4px;flex-wrap:wrap;gap:12px">
          <div>
            <span class="eyebrow muted">${state.proMode ? '01 / Réglages Windows FPS & Latence (100 % réversibles)' : 'Réglages FPS & Latence'}</span>
            <p class="page-subtitle" style="margin-top:2px">Chaque interrupteur lit et modifie le vrai réglage Windows. Aucun bidouillage risqué.</p>
          </div>
          <div class="filter-pills">
            <button class="filter-pill ${state.optFilter === 'all' ? 'active' : ''}" data-opt-filter="all">Tout (${tweaks.length})</button>
            <button class="filter-pill ${state.optFilter === 'gpu' ? 'active' : ''}" data-opt-filter="gpu">GPU &amp; Affichage</button>
            <button class="filter-pill ${state.optFilter === 'cpu' ? 'active' : ''}" data-opt-filter="cpu">Système &amp; CPU</button>
            <button class="filter-pill ${state.optFilter === 'latency' ? 'active' : ''}" data-opt-filter="latency">Latence &amp; Entrées</button>
          </div>
        </div>

        <div>
          ${filteredTweaks.map(t => {
            const lockedByAdmin = t.requiresAdmin && !isAdmin;
            return `
              <div class="setting-row">
                <div style="min-width:0;flex:1">
                  <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap">
                    <span class="setting-title">${esc(t.name)}</span>
                    ${impactBadge(t.impact)}
                    ${t.requiresReboot ? `<span class="badge badge-neutral">Redémarrage</span>` : ''}
                    ${lockedByAdmin ? `<span class="badge badge-neutral">Admin requis</span>` : ''}
                  </div>
                  <div class="setting-desc">${esc(t.descriptionSimple)}</div>
                  ${state.proMode ? `<div class="mono-val" style="font-size:11px;margin-top:5px;color:var(--text-tertiary)">${esc(t.technicalDetail)}</div>` : ''}
                </div>
                <label class="switch" title="${lockedByAdmin ? 'Droits administrateur requis' : (t.isEnabled ? 'Activé' : 'Désactivé')}">
                  <input type="checkbox" data-opt-id="${esc(t.id)}" ${t.isEnabled ? 'checked' : ''} ${state.busyAction ? 'disabled' : ''} />
                  <span class="slider"></span>
                </label>
              </div>
            `;
          }).join('')}
        </div>
      </section>

      <!-- SECTION 02: STARTUP APPS -->
      <section class="panel-card">
        <div class="section-header-row" style="margin-bottom:0">
          <div>
            <span class="eyebrow muted">${state.proMode ? '02 / Programmes au démarrage de Windows (StartupApproved)' : 'Programmes au démarrage'}</span>
            <p class="page-subtitle" style="margin-top:2px">Désactive les logiciels inutiles qui tournent en arrière-plan dès l'allumage du PC (100 % réversible, identique au Gestionnaire des tâches).</p>
          </div>
          <span class="badge badge-neutral">${activeStartupsCount} actif${activeStartupsCount > 1 ? 's' : ''} / ${startups.length}</span>
        </div>

        ${startups.length === 0 ? `
          <div class="explain-box" style="border-left-color:var(--status-ok)">
            <div class="explain-title" style="color:var(--status-ok)">Démarrage léger</div>
            <div class="explain-text">Aucun programme tiers lancé automatiquement via les clés de démarrage Windows.</div>
          </div>
        ` : `
          <div>
            ${startups.map(app => `
              <div class="setting-row">
                <div style="min-width:0;flex:1">
                  <div style="display:flex;align-items:center;gap:8px;flex-wrap:wrap">
                    <span class="setting-title">${esc(app.name)}</span>
                    <span class="badge ${app.isEnabled ? 'badge-neutral' : 'badge-ok'}">${app.isEnabled ? 'Actif au démarrage' : 'Désactivé'}</span>
                    ${app.requiresAdmin ? `<span class="badge badge-neutral">Système</span>` : ''}
                  </div>
                  ${state.proMode ? `<div class="mono-val" style="font-size:11px;margin-top:4px;color:var(--text-tertiary);word-break:break-all">${esc(app.command)}</div>` : `<div class="setting-desc">Portée : ${esc(app.scope)}</div>`}
                </div>
                <label class="switch">
                  <input type="checkbox" data-startup-id="${esc(app.id)}" ${app.isEnabled ? 'checked' : ''} ${state.busyAction ? 'disabled' : ''} />
                  <span class="slider"></span>
                </label>
              </div>
            `).join('')}
          </div>
        `}
      </section>
    `}
  `;
}

// ==================== SCREEN 05: BACKUP & TRANSPARENCY ====================
function friendlyLogTag(tag) {
  const map = {
    SCAN: 'Analyse',
    MS_UPDATE: 'Mise à jour',
    CATALOG: 'Versions',
    CLEANER: 'Nettoyage',
    OPTIMIZE: 'Optimisation',
    BACKUP: 'Sauvegarde',
    RESTORE: 'Restauration',
    ROLLBACK: 'Retour',
    ADMIN: 'Sécurité',
    ERROR: 'Erreur',
  };
  return map[tag] || tag;
}

function renderBackup() {
  const s = state.scan;
  const logs = s?.logs || [];

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Sécurité &amp; portabilité</span>
        <h1 class="page-title">Sauvegarde &amp; Restauration</h1>
        <p class="page-subtitle">Exporte tous tes pilotes fonctionnels sur clé USB avant de formater Windows, et restaure-les hors-ligne en 1 clic</p>
      </div>
      <div class="header-actions">
        <button class="btn btn-outline" id="btnCreateRestore" ${state.busyAction ? 'disabled' : ''}>
          <span style="color:#16A34A;display:flex">${ICONS.shield}</span>
          ${state.busyAction === 'restore-point' ? 'Création...' : 'Créer un point de restauration'}
        </button>
      </div>
    </header>

    <section class="two-col-grid">
      <div class="detail-card dark">
        <div style="display:flex;flex-direction:column;gap:14px">
          <span class="eyebrow">Exporter mes pilotes</span>
          <h2 style="font-size:22px;font-weight:700;letter-spacing:-0.02em">Sauvegarde complète en 1 clic</h2>
          <p class="helper-caption" style="margin-top:0;font-size:13px;line-height:1.55">
            ${state.proMode
              ? `Copie tous les pilotes tiers fonctionnels dans un dossier local ou sur clé USB via <code class="mono-code">pnputil /export-driver *</code>.`
              : `Enregistre une copie propre de tous tes pilotes dans le dossier de ton choix ou sur une clé USB.`}
          </p>
          <div class="path-pill">
            <span class="path-text" title="${esc(state.backupPath)}">${esc(state.backupPath || 'Choisir un dossier...')}</span>
            <button class="text-link-orange" id="btnPickFolder" style="font-size:12px">Changer</button>
          </div>
        </div>
        <button class="btn btn-primary btn-full" id="btnExportAll" ${state.busyAction ? 'disabled' : ''}>
          ${ICONS.download} ${state.busyAction === 'export-all' ? 'Export en cours...' : (state.proMode ? `Exporter tous les pilotes (${s?.totalDrivers || '—'})` : 'Sauvegarder mes pilotes')}
        </button>
      </div>

      <div class="detail-card light">
        <div style="display:flex;flex-direction:column;gap:14px">
          <span class="eyebrow muted">Restaurer un dossier</span>
          <h2 style="font-size:22px;font-weight:700;letter-spacing:-0.02em">Réinstaller après formatage</h2>
          <p class="helper-caption" style="margin-top:0;font-size:13px;line-height:1.55">
            Sélectionne un dossier sauvegardé par DRIVR pour réinstaller automatiquement tous tes pilotes sans connexion Internet.
          </p>
          ${state.proMode ? `
            <div class="path-pill">
              <span style="font-family:var(--font-display)">Commande locale</span>
              <span class="mono-code">pnputil /add-driver *.inf /subdirs</span>
            </div>
          ` : ''}
        </div>
        <button class="btn btn-dark btn-full" id="btnRestoreFolder" ${state.busyAction ? 'disabled' : ''}>
          ${ICONS.upload} ${state.busyAction === 'restore' ? 'Restauration...' : 'Choisir un dossier & restaurer'}
        </button>
      </div>
    </section>

    <section class="panel-card">
      <div class="section-header-row" style="margin-bottom:0">
        <span class="eyebrow muted">${state.proMode ? 'Journal de transparence — commandes locales' : 'Activité récente'}</span>
        <span class="badge badge-ok"><span class="status-dot ok"></span>Aucune télémétrie</span>
      </div>
      <div>
        ${logs.length === 0 ? `<p class="page-subtitle">Aucune action enregistrée.</p>` : logs.slice(0, state.proMode ? 14 : 6).map(l => {
          const tagCls = (l.tag === 'MS_UPDATE' || l.tag === 'CATALOG' || l.tag === 'CLEANER') ? 'orange' : (l.tag === 'ERROR' ? 'error' : '');
          return `
            <div class="log-row">
              <span class="log-time">${esc(l.timestamp)}</span>
              <span class="log-tag ${tagCls}">${esc(state.proMode ? l.tag : friendlyLogTag(l.tag))}</span>
              <div>
                <div>${esc(l.message)}</div>
                ${state.proMode && l.command ? `<div class="trans-cmd" style="color:var(--text-tertiary);margin-top:2px">${esc(l.command)}</div>` : ''}
              </div>
            </div>
          `;
        }).join('')}
      </div>
    </section>
  `;
}

// ==================== SCREEN 06: SETTINGS ====================
function renderSettings() {
  const s = state.scan;

  return `
    <header class="page-header">
      <div class="page-title-col">
        <span class="eyebrow">Préférences</span>
        <h1 class="page-title">Paramètres</h1>
        <p class="page-subtitle">${state.proMode
          ? 'Tous les réglages avancés, chemins système et sources techniques (Mode Pro)'
          : 'L\'essentiel pour personnaliser DRIVR simplement. Active le Mode Pro pour tous les réglages.'}</p>
      </div>
    </header>

    <section class="panel-card">
      <span class="eyebrow muted">Mode d'affichage &amp; préférences</span>

      <div class="setting-row">
        <div>
          <div class="setting-title">Mode Pro (expert)</div>
          <div class="setting-desc">Affiche les noms complets constructeurs, tous les pilotes système, les Hardware ID, fichiers .inf, commandes locales et réglages avancés</div>
        </div>
        <label class="switch">
          <input type="checkbox" id="setProMode" ${state.proMode ? 'checked' : ''} />
          <span class="slider"></span>
        </label>
      </div>

      <div class="setting-row">
        <div>
          <div class="setting-title">Mode sombre (Dark Mode)</div>
          <div class="setting-desc">${state.proMode ? 'Bascule toute l\'interface sur le thème noir charbon #0F0F0F / #171717' : 'Repose les yeux avec un thème sombre élégant'}</div>
        </div>
        <label class="switch">
          <input type="checkbox" id="setDarkMode" ${state.darkMode ? 'checked' : ''} />
          <span class="slider"></span>
        </label>
      </div>

      <div class="setting-row">
        <div>
          <div class="setting-title">Sauvegarde automatique avant mise à jour</div>
          <div class="setting-desc">Crée automatiquement un point de restauration Windows avant chaque installation pour pouvoir revenir en arrière</div>
        </div>
        <label class="switch">
          <input type="checkbox" id="setAutoRestore" ${state.autoRestorePoint ? 'checked' : ''} />
          <span class="slider"></span>
        </label>
      </div>

      ${state.ignoredDriverIds.size > 0 ? `
        <div class="setting-row">
          <div>
            <div class="setting-title">Mises à jour ignorées (${state.ignoredDriverIds.size})</div>
            <div class="setting-desc">Certains pilotes ont été masqués volontairement des notifications de mise à jour</div>
          </div>
          <button class="btn btn-outline btn-sm" id="btnClearIgnored">Tout réactiver</button>
        </div>
      ` : ''}

      ${(!s?.isAdmin || state.proMode) ? `
        <div class="setting-row">
          <div>
            <div class="setting-title">Privilèges administrateur</div>
            <div class="setting-desc">${s?.isAdmin ? 'DRIVR dispose déjà des droits administrateur complets.' : 'Nécessaire pour installer les mises à jour et supprimer les anciens pilotes.'}</div>
          </div>
          ${s?.isAdmin
            ? `<span class="badge badge-ok"><span class="status-dot ok"></span>Actif</span>`
            : `<button class="btn btn-primary btn-sm" id="btnSetElevate">Relancer en Administrateur</button>`}
        </div>
      ` : ''}
    </section>

    ${state.proMode ? `
      <section class="panel-card">
        <span class="eyebrow muted">Réglages avancés (Mode Pro)</span>

        <div class="setting-row">
          <div>
            <div class="setting-title">Interroger Windows Update lors du scan</div>
            <div class="setting-desc">Interroge l'API COM Windows Update Agent pour détecter les pilotes officiels et facultatifs certifiés WHQL</div>
          </div>
          <label class="switch">
            <input type="checkbox" id="setIncludeWU" ${state.includeWindowsUpdate ? 'checked' : ''} />
            <span class="slider"></span>
          </label>
        </div>

        <div class="setting-row">
          <div>
            <div class="setting-title">Dossier de sauvegarde par défaut</div>
            <div class="setting-desc mono-code" style="font-size:12px">${esc(state.backupPath || 'Non défini')}</div>
          </div>
          <button class="btn btn-outline btn-sm" id="btnSetPickFolder">Changer le dossier</button>
        </div>
      </section>

      <section class="panel-card">
        <span class="eyebrow muted">Sources de pilotes utilisées (transparence)</span>
        <div class="explain-text" style="font-size:13px;line-height:1.65;color:var(--text-secondary)">
          DRIVR n'utilise <strong>aucun serveur tiers douteux</strong>. Il combine 3 sources officielles :
          <br/>1. <strong>Windows Update Agent (API native)</strong> — pilotes officiels et facultatifs certifiés WHQL par Microsoft.
          <br/>2. <strong>Microsoft Update Catalog</strong> — recherche en direct par Hardware ID exact pour récupérer la dernière version ou d'<strong>anciennes versions</strong>.
          <br/>3. <strong>Portails constructeurs officiels</strong> (AMD, NVIDIA, Intel, Realtek, ASUS, MSI, Gigabyte…) — liens directs vers les derniers pilotes et leurs archives officielles.
        </div>
      </section>
    ` : `
      <section class="panel-card" style="flex-direction:row;align-items:center;justify-content:space-between;gap:16px">
        <div>
          <div class="setting-title">Besoin des réglages techniques et des détails fabricants ?</div>
          <div class="setting-desc">Le Mode Pro affiche tous les pilotes système, les Hardware ID, les fichiers .inf, les chemins disque et le journal des commandes.</div>
        </div>
        <button class="btn btn-dark btn-sm" id="btnSwitchToPro" style="flex-shrink:0">Activer le Mode Pro</button>
      </section>
    `}
  `;
}

// ==================== BIND EVENTS ====================
function bindEvents() {
  const root = document.getElementById('viewRoot');

  // Overview
  root.querySelector('#btnHeroScan')?.addEventListener('click', () => runScan());
  root.querySelector('#btnHeroInstallAll')?.addEventListener('click', installAllUpdates);
  root.querySelector('#btnHeroViewAll')?.addEventListener('click', () => goView('all'));
  root.querySelector('#btnSeeAll')?.addEventListener('click', () => goView('all'));
  root.querySelector('#btnGoBackup')?.addEventListener('click', () => goView('backup'));
  root.querySelector('#btnGoSettingsAdmin')?.addEventListener('click', () => goView('settings'));
  root.querySelector('#btnElevate')?.addEventListener('click', () => rpc('restartAsAdmin'));
  root.querySelectorAll('[data-open-cat]').forEach(el => el.addEventListener('click', () => openCategory(el.dataset.openCat)));

  // All Components
  root.querySelector('#btnAllScan')?.addEventListener('click', () => runScan());
  root.querySelector('#btnAllInstall')?.addEventListener('click', installAllUpdates);
  root.querySelectorAll('[data-filter]').forEach(el => el.addEventListener('click', () => { state.filter = el.dataset.filter; render(); }));
  const searchEl = root.querySelector('#searchInput');
  if (searchEl) {
    searchEl.addEventListener('input', (e) => {
      state.search = e.target.value;
      const pos = e.target.selectionStart;
      render();
      const next = document.getElementById('searchInput');
      if (next) { next.focus(); next.setSelectionRange(pos, pos); }
    });
  }
  root.querySelectorAll('[data-row-id]').forEach(tr => tr.addEventListener('click', (e) => { if (!e.target.closest('button')) openDriver(tr.dataset.rowId); }));
  root.querySelectorAll('[data-open-id]').forEach(b => b.addEventListener('click', () => openDriver(b.dataset.openId)));
  root.querySelectorAll('[data-install-id]').forEach(b => b.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === b.dataset.installId);
    if (drv) installSingleUpdate(drv);
  }));

  // Detail & Rollback
  root.querySelector('#btnBackAll')?.addEventListener('click', () => goView(state.selectedCategory === 'ram' ? 'overview' : 'all'));
  root.querySelector('#btnOpenMbFromRam')?.addEventListener('click', () => openCategory('mb'));
  root.querySelectorAll('[data-switch-drv]').forEach(b => b.addEventListener('click', () => { state.selectedDriverId = b.dataset.switchDrv; render(); }));
  root.querySelector('#copyHwid')?.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === state.selectedDriverId);
    if (drv && navigator.clipboard) { navigator.clipboard.writeText(drv.hardwareId); toast('Hardware ID copié.', 'success'); }
  });
  root.querySelector('#btnExportOne')?.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === state.selectedDriverId);
    if (drv) exportSingleDriver(drv);
  });
  root.querySelector('#btnInstallOne')?.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === state.selectedDriverId);
    if (drv) installSingleUpdate(drv);
  });
  root.querySelector('#btnDownloadVendor')?.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === state.selectedDriverId);
    if (drv) downloadAndInstallVendor(drv);
  });
  root.querySelector('#btnSearchCatalog')?.addEventListener('click', () => {
    const drv = state.scan?.drivers.find(d => d.id === state.selectedDriverId);
    if (drv) searchCatalogForDriver(drv);
  });
  root.querySelectorAll('[data-rollback-inf]').forEach(b => b.addEventListener('click', () => rollbackToLocal(b.dataset.rollbackInf)));
  root.querySelector('#btnToggleIgnore')?.addEventListener('click', (e) => toggleIgnoreDriver(e.currentTarget.dataset.ignoreId));

  // Health & Crashes
  root.querySelector('#btnRefreshHealth')?.addEventListener('click', refreshHealth);
  root.querySelector('#btnCopyConfig')?.addEventListener('click', () => {
    if (state.health?.shareableSummary && navigator.clipboard) {
      navigator.clipboard.writeText(state.health.shareableSummary);
      toast('Fiche config PC copiée dans le presse-papier !', 'success');
    }
  });
  root.querySelectorAll('[data-open-crash-cat]').forEach(b => b.addEventListener('click', () => openCategory(b.dataset.openCrashCat)));

  // Apps (Winget)
  root.querySelector('#btnRefreshApps')?.addEventListener('click', refreshApps);
  root.querySelector('#btnUpgradeAllApps')?.addEventListener('click', upgradeAllApps);
  root.querySelectorAll('[data-upgrade-pkg]').forEach(b => b.addEventListener('click', () => {
    const pkg = state.apps?.updates?.find(x => x.packageId === b.dataset.upgradePkg);
    if (pkg) upgradeSingleApp(pkg);
  }));

  // Cleaner
  root.querySelector('#btnCleanEverything')?.addEventListener('click', cleanEverything);
  root.querySelector('#btnCleanerElevate')?.addEventListener('click', () => rpc('restartAsAdmin'));
  root.querySelector('#btnCleanerElevateDrivers')?.addEventListener('click', () => rpc('restartAsAdmin'));
  root.querySelector('#btnRefreshCleaner')?.addEventListener('click', refreshCleaner);
  root.querySelector('#btnRunFileClean')?.addEventListener('click', runFileCleaner);
  root.querySelector('#btnCleanDrivers')?.addEventListener('click', removeSelectedObsoleteDrivers);
  root.querySelector('#btnSelectAllFiles')?.addEventListener('click', () => {
    const cats = state.cleaner?.categories || [];
    if (state.selectedCleanerIds.size === cats.length) {
      state.selectedCleanerIds.clear();
    } else {
      state.selectedCleanerIds = new Set(cats.map(c => c.id));
    }
    render();
  });
  root.querySelector('#btnSelectAllObsolete')?.addEventListener('click', () => {
    const drvs = state.cleaner?.obsoleteDrivers || [];
    if (state.selectedObsoleteInfs.size === drvs.length) {
      state.selectedObsoleteInfs.clear();
    } else {
      state.selectedObsoleteInfs = new Set(drvs.map(d => d.publishedName));
    }
    render();
  });
  root.querySelector('#btnToggleAllObsolete')?.addEventListener('click', () => {
    state.showAllObsoleteDrivers = !state.showAllObsoleteDrivers;
    render();
  });
  root.querySelectorAll('[data-clean-id]').forEach(cb => cb.addEventListener('change', (e) => {
    if (e.target.checked) state.selectedCleanerIds.add(cb.dataset.cleanId);
    else state.selectedCleanerIds.delete(cb.dataset.cleanId);
    const totalCats = state.cleaner?.categories?.length || 0;
    const toggleBtn = root.querySelector('#btnSelectAllFiles');
    if (toggleBtn) toggleBtn.textContent = state.selectedCleanerIds.size === totalCats ? 'Tout désélectionner' : 'Tout sélectionner';
  }));
  root.querySelectorAll('[data-obsolete-inf]').forEach(cb => cb.addEventListener('change', (e) => {
    if (e.target.checked) state.selectedObsoleteInfs.add(cb.dataset.obsoleteInf);
    else state.selectedObsoleteInfs.delete(cb.dataset.obsoleteInf);
    const totalDrvs = state.cleaner?.obsoleteDrivers?.length || 0;
    const btn = root.querySelector('#btnCleanDrivers');
    if (btn) {
      btn.innerHTML = `${ICONS.trash} Supprimer (${state.selectedObsoleteInfs.size})`;
      btn.disabled = !!state.busyAction || state.selectedObsoleteInfs.size === 0;
    }
    const toggleBtn = root.querySelector('#btnSelectAllObsolete');
    if (toggleBtn) toggleBtn.textContent = state.selectedObsoleteInfs.size === totalDrvs ? 'Tout désélectionner' : `Tout sélectionner (${totalDrvs})`;
  }));

  // Backup
  root.querySelector('#btnCreateRestore')?.addEventListener('click', createRestorePoint);
  root.querySelector('#btnPickFolder')?.addEventListener('click', pickBackupFolder);
  root.querySelector('#btnExportAll')?.addEventListener('click', exportAllDrivers);
  root.querySelector('#btnRestoreFolder')?.addEventListener('click', restoreDrivers);

  // FPS Optimization
  root.querySelector('#btnRefreshOpt')?.addEventListener('click', refreshOptimization);
  root.querySelector('#btnApplyGamingProfile')?.addEventListener('click', applyGamingProfile);
  root.querySelector('#btnRestoreOptDefaults')?.addEventListener('click', restoreOptimizationDefaults);
  root.querySelector('#btnOptElevate')?.addEventListener('click', () => rpc('restartAsAdmin'));
  root.querySelectorAll('[data-opt-filter]').forEach(b => b.addEventListener('click', () => {
    state.optFilter = b.dataset.optFilter;
    render();
  }));
  root.querySelectorAll('[data-opt-id]').forEach(cb => cb.addEventListener('change', (e) => {
    toggleOptimizationTweak(cb.dataset.optId, e.target.checked);
  }));
  root.querySelectorAll('[data-startup-id]').forEach(cb => cb.addEventListener('change', (e) => {
    toggleStartupApp(cb.dataset.startupId, e.target.checked);
  }));

  // Settings & Mode Pro shortcuts
  root.querySelector('#setProMode')?.addEventListener('change', (e) => setProMode(e.target.checked));
  root.querySelector('#btnSwitchToPro')?.addEventListener('click', () => setProMode(true));
  root.querySelector('#btnClearIgnored')?.addEventListener('click', clearIgnoredDrivers);
  root.querySelector('#setDarkMode')?.addEventListener('change', (e) => applyTheme(e.target.checked));
  root.querySelector('#setAutoRestore')?.addEventListener('change', (e) => {
    state.autoRestorePoint = e.target.checked;
    localStorage.setItem('drivr_autorestore', state.autoRestorePoint ? '1' : '0');
  });
  root.querySelector('#setIncludeWU')?.addEventListener('change', (e) => {
    state.includeWindowsUpdate = e.target.checked;
    localStorage.setItem('drivr_wu', state.includeWindowsUpdate ? '1' : '0');
  });
  root.querySelector('#btnSetPickFolder')?.addEventListener('click', pickBackupFolder);
  root.querySelector('#btnSetElevate')?.addEventListener('click', () => rpc('restartAsAdmin'));

  // External links
  root.querySelectorAll('[data-open-url]').forEach(b => b.addEventListener('click', () => rpc('openUrl', { url: b.dataset.openUrl })));
}

function render(animate = false) {
  renderSidebar();
  const root = document.getElementById('viewRoot');
  if (state.view === 'overview') root.innerHTML = renderOverview();
  else if (state.view === 'all') root.innerHTML = renderAllComponents();
  else if (state.view === 'detail') root.innerHTML = renderDetail();
  else if (state.view === 'health') root.innerHTML = renderHealth();
  else if (state.view === 'apps') root.innerHTML = renderApps();
  else if (state.view === 'cleaner') root.innerHTML = renderCleaner();
  else if (state.view === 'optimize') root.innerHTML = renderOptimize();
  else if (state.view === 'backup') root.innerHTML = renderBackup();
  else if (state.view === 'settings') root.innerHTML = renderSettings();
  bindEvents();

  if (animate && root) {
    root.classList.remove('view-enter');
    void root.offsetWidth; // Force reflow so animation reliably replays on every page change
    root.classList.add('view-enter');
  }
}

// ==================== ANIMATED STARTUP SPLASH CONTROLLER ====================
function runStartupSplash() {
  const splash = document.getElementById('appSplash');
  const bar = document.getElementById('splashBarFill');
  const status = document.getElementById('splashStatus');
  if (!splash) return;

  setTimeout(() => {
    if (bar) bar.style.width = '68%';
    if (status) status.textContent = 'Chargement de ton PC...';
  }, 150);

  setTimeout(() => {
    if (bar) bar.style.width = '100%';
    if (status) status.textContent = 'Prêt.';
  }, 380);

  setTimeout(() => {
    splash.classList.add('splash-exit');
    render(true);
    setTimeout(() => splash.remove(), 280);
  }, 520);
}

function hydrateCachedScan() {
  try {
    const raw = localStorage.getItem('drivr_cached_scan_v1');
    if (!raw) return;
    const cached = JSON.parse(raw);
    if (cached && Array.isArray(cached.drivers) && cached.drivers.length > 0) {
      state.scan = cached;
      if (!state.backupPath && cached.defaultBackupPath) {
        state.backupPath = cached.defaultBackupPath;
      }
    }
  } catch {}
}

// ==================== STATIC SHELL & MACOS WINDOW CONTROLS ====================
document.getElementById('btnWinClose').addEventListener('click', () => rpc('windowClose'));
document.getElementById('btnWinMin').addEventListener('click', () => rpc('windowMinimize'));
document.getElementById('btnWinMax').addEventListener('click', () => rpc('windowMaximize'));
document.getElementById('titlebarDrag').addEventListener('mousedown', (e) => {
  if (e.buttons === 1) rpc('windowDrag');
});
document.getElementById('titlebarDrag').addEventListener('dblclick', () => rpc('windowMaximize'));
document.querySelectorAll('#modeSwitch .mode-btn').forEach(btn => {
  btn.addEventListener('click', () => setProMode(btn.dataset.mode === 'pro'));
});

document.querySelectorAll('.nav-item[data-view]').forEach(btn => {
  btn.addEventListener('click', () => goView(btn.dataset.view));
});
document.getElementById('brandHome').addEventListener('click', () => goView('overview'));

// Boot!
applyTheme(state.darkMode, true);
syncModeSwitch();
hydrateCachedScan();
render(false);
runStartupSplash();
runScan();
