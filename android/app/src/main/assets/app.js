// ==========================================================================
// EzShare v3.0 — Unified Cross-Platform Application Controller
// Supports Windows (WebView2) & Android (WebView) + 16 Live Themes
// ==========================================================================

// Android Bridge Shim
if (window.AndroidHost && !window.ezshare) {
  let _reqId = 0;
  window._pending = window._pending || {};
  window.__ezshare_resolve = function (id, res, err) {
    if (window._pending[id]) {
      if (err) window._pending[id].reject(new Error(err));
      else window._pending[id].resolve(res);
      delete window._pending[id];
    }
  };
  const _listeners = {};
  window.__ezshare_dispatch = function (eventName, data) {
    if (_listeners[eventName]) {
      _listeners[eventName].forEach(fn => fn(typeof data === 'string' ? JSON.parse(data) : data));
    }
  };
  function callAndroid(action, payload) {
    return new Promise((resolve, reject) => {
      const id = ++_reqId;
      window._pending[id] = { resolve, reject };
      window.AndroidHost.callNative(id, action, typeof payload === 'string' ? payload : JSON.stringify(payload || {}));
    });
  }
  window.ezshare = {
    selectFiles: () => callAndroid('selectFiles'),
    selectDirectory: () => callAndroid('selectDirectory'),
    openFolder: (p) => callAndroid('openFolder', p),
    getLocalInfo: () => callAndroid('getLocalInfo'),
    getTrustedDevices: () => callAndroid('getTrustedDevices'),
    removeTrustedDevice: (deviceId) => callAndroid('removeTrustedDevice', deviceId),
    clearTrustedDevices: () => callAndroid('clearTrustedDevices'),
    getPendingQuickSend: () => callAndroid('getPendingQuickSend'),
    setTheme: (themeMeta) => callAndroid('setTheme', themeMeta),
    startDiscovery: () => callAndroid('startDiscovery'),
    stopDiscovery: () => callAndroid('stopDiscovery'),
    sendFiles: (targetDevice, files, pairCode, rememberDevice) =>
      callAndroid('sendFiles', { targetDevice, files, pairCode, rememberDevice: !!rememberDevice }),
    cancelSend: () => callAndroid('cancelSend'),
    cancelTransfer: () => callAndroid('cancelTransfer'),
    startReceiver: (folder) => callAndroid('startReceiver', folder),
    stopReceiver: () => callAndroid('stopReceiver'),
    changeDestinationFolder: (folder) => callAndroid('changeDestinationFolder', folder),

    onDevicesUpdated: (cb) => {
      _listeners['devices-updated'] = _listeners['devices-updated'] || [];
      _listeners['devices-updated'].push(cb);
    },
    onTrustedDevicesUpdated: (cb) => {
      _listeners['trusted-devices-updated'] = _listeners['trusted-devices-updated'] || [];
      _listeners['trusted-devices-updated'].push(cb);
    },
    onQuickSendRequested: (cb) => {
      _listeners['quick-send-requested'] = _listeners['quick-send-requested'] || [];
      _listeners['quick-send-requested'].push(cb);
    },
    onTransferProgress: (cb) => {
      _listeners['transfer-progress'] = _listeners['transfer-progress'] || [];
      _listeners['transfer-progress'].push(cb);
    },
    onTransferComplete: (cb) => {
      _listeners['transfer-complete'] = _listeners['transfer-complete'] || [];
      _listeners['transfer-complete'].push(cb);
    },
    onTransferRequested: (cb) => {
      _listeners['transfer-requested'] = _listeners['transfer-requested'] || [];
      _listeners['transfer-requested'].push(cb);
    },
    onTransferCancelled: (cb) => {
      _listeners['transfer-cancelled'] = _listeners['transfer-cancelled'] || [];
      _listeners['transfer-cancelled'].push(cb);
    },
    onTransferFailed: (cb) => {
      _listeners['transfer-failed'] = _listeners['transfer-failed'] || [];
      _listeners['transfer-failed'].push(cb);
    },
    onError: (cb) => {
      _listeners['error'] = _listeners['error'] || [];
      _listeners['error'].push(cb);
    }
  };
}

// ==========================================================================
// Application State
// ==========================================================================

const State = {
  activeTab: 'send',       // send | receive | saved | network | themes
  activeOverlay: null,     // null | transferActive | transferComplete
  mode: null,              // sender | receiver
  isScanning: false,
  isReceiving: false,
  stagedFiles: [],
  discoveredDevices: [],
  receiverFolder: '',
  receiverPort: 53318,
  receiverPairCode: '',
  localInfo: {
    deviceName: 'This Device',
    version: '4.2.0',
    ip: '127.0.0.1',
    os: 'windows',
    networkName: '',
    networkType: '',
    networkDescription: ''
  },
  networkStatus: null,
  firewallStatus: null,
  trustedDevices: [],
  updateStatus: null,
  updateDismissed: false,
  autoRestartCountdownTimer: null,
  iconThemeOverride: 'auto',
  pendingAutoSend: null, // { deviceId, deviceName, timeoutId }
  lastTargetDevice: null,
  pendingPairDevice: null,
  speedHistory: [],
  transferSummary: null
};

// ==========================================================================
// Formatting & Utility Helpers
// ==========================================================================

function escapeHtml(str) {
  return String(str || '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return '0 B';
  const k = 1024;
  const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
  const i = Math.floor(Math.log(bytes) / Math.log(k));
  return `${parseFloat((bytes / Math.pow(k, i)).toFixed(2))} ${sizes[i]}`;
}

function formatSpeed(bytesPerSec) {
  if (!bytesPerSec || bytesPerSec <= 0) return '0.0 MB/s';
  const mb = bytesPerSec / (1024 * 1024);
  if (mb >= 1) return `${mb.toFixed(1)} MB/s`;
  return `${(bytesPerSec / 1024).toFixed(0)} KB/s`;
}

function formatEta(seconds) {
  if (!seconds || seconds <= 0 || !isFinite(seconds)) return 'Calculating...';
  if (seconds < 60) return `~${Math.round(seconds)}s`;
  const m = Math.floor(seconds / 60);
  const s = Math.round(seconds % 60);
  return `~${m}m ${s}s`;
}

function formatShortDate(iso) {
  if (!iso) return '';
  try {
    const dt = new Date(iso);
    if (isNaN(dt.getTime())) return '';
    return dt.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
  } catch {
    return '';
  }
}

function getFileExtension(name) {
  if (!name) return 'FILE';
  const dot = name.lastIndexOf('.');
  if (dot <= 0 || dot === name.length - 1) return 'FILE';
  return name.slice(dot + 1, dot + 5).toUpperCase();
}

function isWindowsPlatform() {
  return (State.localInfo.os || '').toLowerCase() === 'windows';
}

function isDeviceTrusted(deviceId) {
  if (!deviceId || !Array.isArray(State.trustedDevices)) return false;
  const target = String(deviceId).toLowerCase();
  return State.trustedDevices.some(d => String(d.deviceId || '').toLowerCase() === target);
}

// Toast helper
let _toastTimer = null;
function showToast(message, type = 'info') {
  const el = document.getElementById('toastNotification');
  const msg = document.getElementById('toastMessage');
  const dot = document.getElementById('toastDot');
  if (!el || !msg) return;

  msg.textContent = message;
  if (dot) {
    dot.className = `toast-dot${type === 'success' ? ' success' : type === 'error' ? ' error' : ''}`;
  }
  el.style.display = 'flex';
  if (_toastTimer) clearTimeout(_toastTimer);
  _toastTimer = setTimeout(() => { el.style.display = 'none'; }, 3800);
}

// ==========================================================================
// View & Tab Navigation
// ==========================================================================

const VIEW_MAP = {
  send: 'viewSend',
  receive: 'viewReceive',
  saved: 'viewSaved',
  network: 'viewNetwork',
  themes: 'viewThemes',
  transferActive: 'viewTransferActive',
  transferComplete: 'viewTransferComplete'
};

function renderActiveView() {
  const activeViewId = VIEW_MAP[State.activeOverlay || State.activeTab] || 'viewSend';
  document.querySelectorAll('.view').forEach(v => {
    v.classList.toggle('active', v.id === activeViewId);
  });

  // Update sidebar & mobile tab highlight
  document.querySelectorAll('.nav-item, .mobile-tab').forEach(btn => {
    const tab = btn.getAttribute('data-tab');
    btn.classList.toggle('active', !State.activeOverlay && tab === State.activeTab);
  });
}

async function switchTab(tab) {
  if (State.activeOverlay === 'transferActive') return;
  State.activeOverlay = null;
  State.activeTab = tab;
  renderActiveView();

  if (tab === 'send') {
    if (State.stagedFiles.length > 0 && !State.isScanning) {
      startLanScan();
    }
  } else {
    if (State.isScanning) {
      stopLanScan();
    }
  }

  if (tab === 'receive' && !State.isReceiving) {
    await startReceiving(State.receiverFolder || '');
  } else if (tab === 'saved') {
    await refreshTrustedDevices();
  } else if (tab === 'network' && isWindowsPlatform()) {
    await refreshNetworkAndFirewallState();
  } else if (tab === 'themes') {
    renderThemeGallery();
  }
}

// ==========================================================================
// 16-Theme Gallery & Live Native Chrome Sync
// ==========================================================================

function renderThemeGallery() {
  if (!window.EzShareThemes) return;
  const darkGrid = document.getElementById('darkThemesGrid');
  const lightGrid = document.getElementById('lightThemesGrid');
  const activeChip = document.getElementById('activeThemeChip');
  if (!darkGrid || !lightGrid) return;

  const currentId = window.EzShareThemes.getSavedId();
  const currentTheme = window.EzShareThemes.getById(currentId);
  if (activeChip && currentTheme) {
    activeChip.textContent = currentTheme.name;
  }

  darkGrid.innerHTML = '';
  lightGrid.innerHTML = '';

  window.EzShareThemes.list.forEach(t => {
    const card = document.createElement('button');
    card.className = `theme-card${t.id === currentId ? ' active' : ''}`;
    card.title = `${t.name} — ${t.vibe}`;
    card.innerHTML = `
      <div class="theme-preview" style="background:${t.bg}; border-bottom-color:${t.border};">
        <div class="theme-preview-bar">
          <span class="theme-preview-logo" style="background:${t.surface}; border-color:${t.border};">
            <svg class="ez-logo-svg" viewBox="0 0 108 108" fill="none">
              <path d="M 18.5,56.5 L 46.5,56.5 A 14,15 0 1 0 43.22,66.14" stroke="${t.primary}" stroke-width="9.5" stroke-linecap="round" stroke-linejoin="round" />
              <path d="M 56,36.5 L 83.5,36.5 L 56,71.5 L 84,71.5" stroke="${t.text}" stroke-width="9.5" stroke-linecap="round" stroke-linejoin="round" />
            </svg>
          </span>
          <div class="theme-preview-dots">
            <span style="background:${t.primary};"></span>
            <span style="background:${t.secondary};"></span>
          </div>
        </div>
        <div class="theme-preview-surface" style="background:${t.surface}; border-color:${t.border};">
          <span class="theme-preview-line" style="background:${t.text};"></span>
          <span class="theme-preview-pill" style="background:${t.primary};"></span>
        </div>
      </div>
      <div class="theme-card-body">
        <span class="theme-card-name">${escapeHtml(t.name)}</span>
        ${t.id === currentId ? '<span class="theme-active-check">Active</span>' : ''}
      </div>
    `;

    card.addEventListener('click', () => {
      window.EzShareThemes.apply(t.id, true);
      renderThemeGallery();
      updateWindowsIconPreview();
      drawSparkline();
    });

    if (t.mode === 'dark') darkGrid.appendChild(card);
    else lightGrid.appendChild(card);
  });

  updateWindowsIconPreview();
}

function getEffectiveIconThemeSpec() {
  if (!window.EzShareThemes) return null;
  const targetId = (State.iconThemeOverride && State.iconThemeOverride !== 'auto')
    ? State.iconThemeOverride
    : window.EzShareThemes.getSavedId();
  const t = window.EzShareThemes.getById(targetId);
  return {
    id: t.id,
    name: t.name,
    bg: t.bg,
    surface: t.surface,
    border: t.border,
    primary: t.primary,
    text: t.text
  };
}

function populateIconPaletteDropdown() {
  const sel = document.getElementById('selectIconPalette');
  if (!sel || !window.EzShareThemes) return;
  sel.innerHTML = '<option value="auto">Auto — Match Active Theme</option>';

  const darkOptGroup = document.createElement('optgroup');
  darkOptGroup.label = 'Dark Palettes';
  const lightOptGroup = document.createElement('optgroup');
  lightOptGroup.label = 'Light Palettes';

  window.EzShareThemes.list.forEach(t => {
    const opt = document.createElement('option');
    opt.value = t.id;
    opt.textContent = t.name;
    if (t.mode === 'dark') darkOptGroup.appendChild(opt);
    else lightOptGroup.appendChild(opt);
  });

  sel.appendChild(darkOptGroup);
  sel.appendChild(lightOptGroup);
  sel.value = State.iconThemeOverride || 'auto';
}

function updateWindowsIconPreview() {
  const panel = document.getElementById('windowsIconPanel');
  const tile = document.getElementById('iconPreviewTile');
  const eEl = document.getElementById('iconPreviewE');
  const zEl = document.getElementById('iconPreviewZ');
  const sel = document.getElementById('selectIconPalette');

  if (!panel) return;
  if (!isWindowsPlatform() || !window.ezshare.setShortcutIconPreference) {
    panel.style.display = 'none';
    return;
  }

  panel.style.display = 'flex';
  if (sel) sel.value = State.iconThemeOverride || 'auto';

  const spec = getEffectiveIconThemeSpec();
  if (spec && tile && eEl && zEl) {
    tile.style.background = spec.surface;
    tile.style.borderColor = spec.border;
    tile.style.boxShadow = `inset 0 0 0 2px ${spec.bg}`;
    eEl.setAttribute('stroke', spec.primary);
    zEl.setAttribute('stroke', spec.text);
  }
}

// ==========================================================================
// Network, Firewall & Auto-Update UI
// ==========================================================================

function updateNetworkUI() {
  const active = State.networkStatus && State.networkStatus.activeAdapter;
  const ip = (active && active.ip) ? active.ip : (State.localInfo.ip || '127.0.0.1');
  const netLabel = (active && (active.name || active.type))
    ? (active.name || active.type)
    : (State.localInfo.networkName || State.localInfo.networkType || 'LAN');
  const hasValidLan = ip && ip !== '127.0.0.1';
  const summary = hasValidLan ? `${netLabel} • ${ip}` : 'No Local LAN';

  const sbName = document.getElementById('sidebarDeviceName');
  const sbNet = document.getElementById('sidebarNetText');
  const sbDot = document.getElementById('sidebarNetDot');
  const mobNet = document.getElementById('mobileNetText');
  const mobDot = document.getElementById('mobileNetDot');
  const recvChip = document.getElementById('receiverNetworkChip');
  const recvName = document.getElementById('receiverDeviceNameText');

  if (sbName) sbName.textContent = State.localInfo.deviceName || 'This Device';
  if (sbNet) sbNet.textContent = summary;
  if (sbDot) sbDot.className = `status-dot${hasValidLan ? '' : ' warn'}`;
  if (mobNet) mobNet.textContent = summary;
  if (mobDot) mobDot.className = `status-dot${hasValidLan ? '' : ' warn'}`;
  if (recvName) recvName.textContent = State.localInfo.deviceName || 'This Device';
  if (recvChip) {
    recvChip.textContent = hasValidLan
      ? `${netLabel} • ${ip}:${State.receiverPort || 53318}`
      : 'No Local LAN';
  }
}

function updateFirewallUI(fwStatus) {
  State.firewallStatus = fwStatus;
  const alertBar = document.getElementById('firewallAlertBar');
  const alertText = document.getElementById('firewallAlertText');
  const warnDot = document.getElementById('sidebarFirewallWarnDot');
  const pill = document.getElementById('modalFirewallPill');
  const desc = document.getElementById('modalFirewallDesc');
  const btn = document.getElementById('btnApplyFirewallModal');

  if (!isWindowsPlatform() || !fwStatus) {
    if (alertBar) alertBar.style.display = 'none';
    if (warnDot) warnDot.style.display = 'none';
    return;
  }

  const ok = !!fwStatus.isConfigured;

  // Hide firewall alert automatically once configured!
  if (alertBar) alertBar.style.display = ok ? 'none' : 'flex';
  if (warnDot) warnDot.style.display = ok ? 'none' : 'inline-block';
  if (alertText && fwStatus.message) alertText.textContent = fwStatus.message;

  if (pill) {
    pill.textContent = ok ? 'Active' : (fwStatus.hasBlockingRule ? 'Blocked' : 'Not Configured');
    pill.className = `status-tag ${ok ? 'ok' : 'warn'}`;
  }
  if (desc && fwStatus.message) desc.textContent = fwStatus.message;
  if (btn) btn.textContent = ok ? 'Re-apply Local Firewall Rules' : 'Add Local Firewall Exception';
}

function renderNetworkView() {
  const availEl = document.getElementById('availableAdaptersList');
  const ignoredEl = document.getElementById('ignoredAdaptersList');
  if (!availEl || !ignoredEl) return;

  const status = State.networkStatus || { availableAdapters: [], ignoredAdapters: [] };
  const avail = status.availableAdapters || [];
  const ignored = status.ignoredAdapters || [];

  if (avail.length === 0) {
    availEl.innerHTML = `<div class="empty-box"><div class="empty-desc">No active physical Wi-Fi or Ethernet adapter found.</div></div>`;
  } else {
    availEl.innerHTML = '';
    avail.forEach(a => {
      const row = document.createElement('div');
      row.className = `list-item-row selectable${a.isSelected ? ' selected' : ''}`;
      row.innerHTML = `
        <div class="list-item-main">
          <div class="list-item-title-row">
            <span class="list-item-title">${escapeHtml(a.name)}</span>
            ${a.isDefaultRoute ? '<span class="tag ok">Primary Route</span>' : ''}
            ${a.type ? `<span class="tag">${escapeHtml(a.type)}</span>` : ''}
          </div>
          <div class="list-item-sub">${escapeHtml(a.description)}</div>
          <div class="list-item-mono mono">IP ${escapeHtml(a.ip)} &bull; Broadcast ${escapeHtml(a.broadcastIp)}</div>
        </div>
        <span class="tag ${a.isSelected ? 'ok' : ''}">${a.isSelected ? 'Active' : 'Use'}</span>
      `;
      row.addEventListener('click', async () => {
        if (!window.ezshare.selectNetworkAdapter) return;
        try {
          const updated = await window.ezshare.selectNetworkAdapter(a.id);
          if (updated) {
            applyNetworkStatus(updated);
            showToast(`Switched active network to ${a.name} (${a.ip})`, 'success');
          }
        } catch (err) {
          showToast(`Failed to switch network: ${err.message}`, 'error');
        }
      });
      availEl.appendChild(row);
    });
  }

  if (ignored.length === 0) {
    ignoredEl.innerHTML = `<div class="empty-box"><div class="empty-desc">No active VPN or virtual adapters detected (Radmin VPN, Hamachi, WireGuard, WSL, etc. are excluded automatically).</div></div>`;
  } else {
    ignoredEl.innerHTML = '';
    ignored.forEach(ig => {
      const row = document.createElement('div');
      row.className = 'list-item-row';
      row.innerHTML = `
        <div class="list-item-main">
          <div class="list-item-title">${escapeHtml(ig.name)}</div>
          <div class="list-item-sub mono">${escapeHtml(ig.description)} (${escapeHtml(ig.ip)})</div>
        </div>
        <span class="tag danger">${escapeHtml(ig.reason)}</span>
      `;
      ignoredEl.appendChild(row);
    });
  }

  updateFirewallUI(State.firewallStatus);
}

function applyNetworkStatus(netStatus) {
  if (!netStatus) return;
  State.networkStatus = netStatus;
  if (netStatus.activeAdapter) {
    State.localInfo.ip = netStatus.activeAdapter.ip;
    State.localInfo.networkName = netStatus.activeAdapter.name;
    State.localInfo.networkType = netStatus.activeAdapter.type;
    State.localInfo.networkDescription = netStatus.activeAdapter.description;
  } else {
    State.localInfo.ip = '127.0.0.1';
    State.localInfo.networkName = '';
  }
  updateNetworkUI();
  if (State.activeTab === 'network') renderNetworkView();
}

async function refreshNetworkAndFirewallState() {
  try {
    if (window.ezshare.getNetworkStatus) {
      const ns = await window.ezshare.getNetworkStatus();
      if (ns) applyNetworkStatus(ns);
    }
    if (window.ezshare.getFirewallStatus) {
      const fw = await window.ezshare.getFirewallStatus();
      if (fw) updateFirewallUI(fw);
    }
  } catch {}
}

async function triggerFirewallConfiguration() {
  if (!window.ezshare.configureFirewall) return;
  const btn = document.getElementById('btnApplyFirewallModal');
  const quickBtn = document.getElementById('btnQuickAllowFirewall');
  if (btn) { btn.disabled = true; btn.textContent = 'Applying...'; }
  if (quickBtn) { quickBtn.disabled = true; quickBtn.textContent = 'Applying...'; }
  try {
    const res = await window.ezshare.configureFirewall();
    if (res && res.status) updateFirewallUI(res.status);
    if (res && res.success) {
      showToast('Windows Firewall exceptions added for local transfers.', 'success');
    } else {
      showToast((res && res.error) ? res.error : 'Could not update Windows Firewall rules.', 'error');
    }
  } catch (err) {
    showToast(`Firewall update failed: ${err.message}`, 'error');
  } finally {
    if (btn) btn.disabled = false;
    if (quickBtn) { quickBtn.disabled = false; quickBtn.textContent = 'Allow Local Firewall'; }
    updateFirewallUI(State.firewallStatus);
  }
}

// ==========================================================================
// GitHub Auto-Update (Windows)
// ==========================================================================

function stopAutoRestartCountdown() {
  if (State.autoRestartCountdownTimer) {
    clearInterval(State.autoRestartCountdownTimer);
    State.autoRestartCountdownTimer = null;
  }
}

function startAutoRestartCountdown(ver) {
  stopAutoRestartCountdown();
  if (State.activeOverlay === 'transferActive' || State.updateDismissed) return;

  let remaining = 5;
  const textEl = document.getElementById('updateBannerText');
  if (textEl) textEl.textContent = `EzShare v${ver} ready — restarting in ${remaining}s...`;

  State.autoRestartCountdownTimer = setInterval(async () => {
    if (State.activeOverlay === 'transferActive' || State.updateDismissed) {
      stopAutoRestartCountdown();
      if (textEl && !State.updateDismissed) {
        textEl.textContent = `EzShare v${ver} ready — install when your transfer finishes.`;
      }
      return;
    }
    remaining -= 1;
    if (remaining <= 0) {
      stopAutoRestartCountdown();
      if (textEl) textEl.textContent = `Installing EzShare v${ver} and restarting...`;
      try {
        await window.ezshare.installUpdate();
      } catch (err) {
        showToast(`Update restart failed: ${err.message}`, 'error');
      }
    } else if (textEl) {
      textEl.textContent = `EzShare v${ver} ready — restarting in ${remaining}s...`;
    }
  }, 1000);
}

function updateAutoUpdateUI(status) {
  if (!status) return;
  State.updateStatus = status;

  const verEl = document.getElementById('modalAppVersion');
  const msgEl = document.getElementById('modalUpdateStatusText');
  const checkBtn = document.getElementById('btnCheckUpdatesModal');
  const chk = document.getElementById('chkAutoUpdate');

  if (verEl && status.currentVersion) verEl.textContent = `v${status.currentVersion}`;
  if (chk && typeof status.autoUpdateEnabled === 'boolean') chk.checked = status.autoUpdateEnabled;
  if (msgEl && status.message) msgEl.textContent = status.message;

  if (checkBtn) {
    if (status.state === 'checking') {
      checkBtn.disabled = true;
      checkBtn.textContent = 'Checking GitHub...';
    } else if (status.state === 'downloading') {
      checkBtn.disabled = true;
      checkBtn.textContent = `Downloading (${status.downloadPercent || 0}%)...`;
    } else if (status.state === 'ready') {
      checkBtn.disabled = false;
      checkBtn.textContent = `Restart & Install v${status.latestVersion}`;
    } else {
      checkBtn.disabled = false;
      checkBtn.textContent = 'Check for Updates';
    }
  }

  const banner = document.getElementById('updateBanner');
  if (!isWindowsPlatform() || !banner) return;

  if (State.updateDismissed || ['idle', 'checking', 'up_to_date', 'error'].includes(status.state)) {
    stopAutoRestartCountdown();
    banner.style.display = 'none';
    return;
  }

  const textEl = document.getElementById('updateBannerText');
  const track = document.getElementById('updateProgressTrack');
  const fill = document.getElementById('updateProgressFill');
  const actBtn = document.getElementById('btnUpdateAction');
  const ver = status.latestVersion || '';

  banner.style.display = 'flex';
  if (status.state === 'available') {
    stopAutoRestartCountdown();
    if (textEl) textEl.textContent = `EzShare v${ver} is available on GitHub.`;
    if (track) track.style.display = 'none';
    if (actBtn) { actBtn.style.display = 'inline-flex'; actBtn.textContent = 'Download & Update'; }
  } else if (status.state === 'downloading') {
    stopAutoRestartCountdown();
    const pct = status.downloadPercent || 0;
    if (textEl) textEl.textContent = `Downloading EzShare v${ver}... ${pct}%`;
    if (track) track.style.display = 'block';
    if (fill) fill.style.width = `${pct}%`;
    if (actBtn) actBtn.style.display = 'none';
  } else if (status.state === 'ready') {
    if (track) track.style.display = 'none';
    if (actBtn) { actBtn.style.display = 'inline-flex'; actBtn.textContent = 'Restart Now'; }
    if (status.autoUpdateEnabled && State.activeOverlay !== 'transferActive') {
      startAutoRestartCountdown(ver);
    } else if (textEl) {
      textEl.textContent = `EzShare v${ver} is ready to install.`;
    }
  }
}

// ==========================================================================
// Send Workspace: File Staging, Drag-and-Drop & Nearby Discovery
// ==========================================================================

function addStagedFiles(newFiles) {
  if (!Array.isArray(newFiles) || newFiles.length === 0) return;
  const existing = new Set(State.stagedFiles.map(f => f.path));
  let added = 0;
  for (const f of newFiles) {
    if (f && f.path && !existing.has(f.path)) {
      State.stagedFiles.push(f);
      existing.add(f.path);
      added++;
    }
  }
  renderStagedFiles();
  if (State.stagedFiles.length > 0 && !State.isScanning) {
    startLanScan();
  }
  if (added > 0 && State.activeTab !== 'send') {
    switchTab('send');
  }
}

function renderStagedFiles() {
  const dropzone = document.getElementById('fileDropzone');
  const list = document.getElementById('stagedFilesList');
  const summary = document.getElementById('stagedSummaryText');
  const clearBtn = document.getElementById('btnClearStaged');
  if (!dropzone || !list) return;

  let totalBytes = 0;
  State.stagedFiles.forEach(f => { totalBytes += (f.size || 0); });

  if (summary) {
    summary.textContent = State.stagedFiles.length === 0
      ? '0 files'
      : `${State.stagedFiles.length} file${State.stagedFiles.length > 1 ? 's' : ''} • ${formatBytes(totalBytes)}`;
  }

  if (clearBtn) {
    clearBtn.style.display = State.stagedFiles.length > 0 ? 'inline-flex' : 'none';
  }

  if (State.stagedFiles.length === 0) {
    dropzone.style.display = 'flex';
    list.style.display = 'none';
    list.innerHTML = '';
    renderDiscoveredDevices();
    return;
  }

  dropzone.style.display = 'none';
  list.style.display = 'flex';
  list.innerHTML = '';

  State.stagedFiles.forEach((file, idx) => {
    const row = document.createElement('div');
    row.className = 'file-row';
    row.innerHTML = `
      <div class="file-row-left">
        <span class="file-ext-badge">${escapeHtml(getFileExtension(file.name))}</span>
        <div class="file-row-meta">
          <span class="file-row-name" title="${escapeHtml(file.name)}">${escapeHtml(file.name)}</span>
          <span class="file-row-size mono">${formatBytes(file.size)}</span>
        </div>
      </div>
      <button class="file-remove-btn" title="Remove file" aria-label="Remove">
        <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2">
          <line x1="18" y1="6" x2="6" y2="18"></line>
          <line x1="6" y1="6" x2="18" y2="18"></line>
        </svg>
      </button>
    `;
    row.querySelector('.file-remove-btn').addEventListener('click', () => {
      State.stagedFiles.splice(idx, 1);
      renderStagedFiles();
    });
    list.appendChild(row);
  });

  renderDiscoveredDevices();
}

function startLanScan() {
  State.isScanning = true;
  if (window.ezshare && window.ezshare.startDiscovery) {
    window.ezshare.startDiscovery();
  }
  updateScanUI();
  renderDiscoveredDevices();
}

function stopLanScan() {
  State.isScanning = false;
  if (window.ezshare && window.ezshare.stopDiscovery) {
    window.ezshare.stopDiscovery();
  }
  updateScanUI();
}

function updateScanUI() {
  const pill = document.getElementById('scanStatusPill');
  const toggleBtn = document.getElementById('btnToggleScan');
  if (pill) pill.style.display = State.isScanning ? 'inline-flex' : 'none';
  if (toggleBtn) toggleBtn.textContent = State.isScanning ? 'Stop' : 'Scan';
}

// ==========================================================================
// Seamless Quick-Send (Windows Right-Click & Android Share Sheet)
// ==========================================================================

function cancelPendingAutoSend() {
  if (State.pendingAutoSend && State.pendingAutoSend.timeoutId) {
    clearTimeout(State.pendingAutoSend.timeoutId);
  }
  State.pendingAutoSend = null;
  const banner = document.getElementById('quickSendBanner');
  if (banner) banner.style.display = 'none';
}

function beginAutoSendToSavedDevice(deviceId, deviceName) {
  cancelPendingAutoSend();

  const existing = (State.discoveredDevices || []).find(
    d => String(d.id || '').toLowerCase() === String(deviceId || '').toLowerCase()
  );
  if (existing && State.stagedFiles.length > 0) {
    initiateTransferToDevice(existing, '', false);
    return;
  }

  const label = deviceName || 'saved device';
  const banner = document.getElementById('quickSendBanner');
  const text = document.getElementById('quickSendBannerText');
  if (text) text.textContent = `Connecting to ${label} on your local network...`;
  if (banner) banner.style.display = 'flex';

  if (!State.isScanning) startLanScan();

  const timeoutId = setTimeout(() => {
    if (State.pendingAutoSend && State.pendingAutoSend.deviceId === deviceId) {
      cancelPendingAutoSend();
      showToast(`${label} wasn't found on your LAN. Make sure EzShare is open or running in the tray on it.`, 'error');
    }
  }, 8500);

  State.pendingAutoSend = { deviceId, deviceName: label, timeoutId };
}

function tryFulfillPendingAutoSend() {
  if (!State.pendingAutoSend || State.stagedFiles.length === 0 || State.activeOverlay === 'transferActive') {
    return;
  }
  const targetId = String(State.pendingAutoSend.deviceId || '').toLowerCase();
  const found = (State.discoveredDevices || []).find(
    d => String(d.id || '').toLowerCase() === targetId
  );
  if (found) {
    cancelPendingAutoSend();
    initiateTransferToDevice(found, '', false);
  }
}

function handleQuickSendPayload(payload) {
  if (!payload || !Array.isArray(payload.files) || payload.files.length === 0) return;

  State.activeOverlay = null;
  State.activeTab = 'send';
  State.stagedFiles = [...payload.files];
  renderStagedFiles();
  renderActiveView();

  if (!State.isScanning) startLanScan();

  if (payload.targetDeviceId) {
    beginAutoSendToSavedDevice(payload.targetDeviceId, payload.targetDeviceName || '');
  } else if (payload.fromShareSheet) {
    showToast(`Ready to send ${payload.files.length} shared file${payload.files.length > 1 ? 's' : ''}. Choose a saved or nearby device.`, 'info');
  }
}

function renderSavedQuickPick() {
  const section = document.getElementById('savedQuickPickSection');
  const list = document.getElementById('savedQuickPickList');
  if (!section || !list) return;

  const saved = Array.isArray(State.trustedDevices) ? State.trustedDevices : [];
  if (saved.length === 0 || State.stagedFiles.length === 0) {
    section.style.display = 'none';
    return;
  }

  section.style.display = 'block';
  list.innerHTML = '';

  const discoveredMap = new Map();
  (State.discoveredDevices || []).forEach(d => {
    if (d && d.id) discoveredMap.set(String(d.id).toLowerCase(), d);
  });

  saved.forEach(dev => {
    const onlinePeer = discoveredMap.get(String(dev.deviceId || '').toLowerCase());
    const isAndroid = (dev.os || '').toLowerCase() === 'android';
    const icon = isAndroid
      ? `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="2" width="14" height="20" rx="2"></rect><line x1="12" y1="18" x2="12.01" y2="18"></line></svg>`
      : `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="3" width="20" height="14" rx="2"></rect><line x1="8" y1="21" x2="16" y2="21"></line><line x1="12" y1="17" x2="12" y2="21"></line></svg>`;

    const row = document.createElement('div');
    row.className = `device-row trusted${onlinePeer ? '' : ' offline-saved'}`;
    row.innerHTML = `
      <div class="device-row-left">
        <div class="device-icon">${icon}</div>
        <div class="device-info">
          <div class="device-name-line">
            <span class="device-name">${escapeHtml(dev.deviceName || 'Saved Device')}</span>
            <span class="trusted-pill">${onlinePeer ? 'Online' : 'Saved'}</span>
          </div>
          <div class="device-sub mono">${onlinePeer ? `${escapeHtml(onlinePeer.ip)}:${onlinePeer.port}` : `${escapeHtml(dev.os || 'Device')} • Tap to connect`}</div>
        </div>
      </div>
      <span class="device-cta">${onlinePeer ? 'Send Now' : 'Connect'}</span>
    `;

    row.addEventListener('click', () => {
      if (onlinePeer) {
        cancelPendingAutoSend();
        initiateTransferToDevice(onlinePeer, '', false);
      } else {
        beginAutoSendToSavedDevice(dev.deviceId, dev.deviceName);
      }
    });

    list.appendChild(row);
  });
}

function renderDiscoveredDevices() {
  renderSavedQuickPick();

  const container = document.getElementById('discoveredDevicesList');
  if (!container) return;

  // Avoid duplicating online saved devices that are already shown in the Saved Quick-Pick section
  const showingQuickPick = Array.isArray(State.trustedDevices) && State.trustedDevices.length > 0 && State.stagedFiles.length > 0;
  const devices = (State.discoveredDevices || []).filter(d => !(showingQuickPick && isDeviceTrusted(d.id)));
  if (devices.length === 0) {
    if (showingQuickPick) {
      container.innerHTML = '';
      return;
    }
    const title = State.isScanning
      ? 'Looking for receivers on your LAN...'
      : (State.stagedFiles.length > 0 ? 'No receivers found yet' : 'Select files to scan for receivers');
    const desc = 'Make sure the receiving device has opened the <strong>Receive</strong> tab on the same Wi-Fi or Ethernet network.';
    container.innerHTML = `
      <div class="empty-box">
        <div class="empty-title">${title}</div>
        <div class="empty-desc">${desc}</div>
      </div>
    `;
    return;
  }

  container.innerHTML = '';
  devices.forEach(dev => {
    const trusted = isDeviceTrusted(dev.id);
    const isAndroid = (dev.os || '').toLowerCase() === 'android';
    const icon = isAndroid
      ? `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="2" width="14" height="20" rx="2"></rect><line x1="12" y1="18" x2="12.01" y2="18"></line></svg>`
      : `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="3" width="20" height="14" rx="2"></rect><line x1="8" y1="21" x2="16" y2="21"></line><line x1="12" y1="17" x2="12" y2="21"></line></svg>`;

    const row = document.createElement('div');
    row.className = `device-row${trusted ? ' trusted' : ''}`;
    row.innerHTML = `
      <div class="device-row-left">
        <div class="device-icon">${icon}</div>
        <div class="device-info">
          <div class="device-name-line">
            <span class="device-name">${escapeHtml(dev.name)}</span>
            ${trusted ? '<span class="trusted-pill">Saved</span>' : ''}
          </div>
          <div class="device-sub mono">${escapeHtml(dev.os || 'Device')} &bull; ${escapeHtml(dev.ip)}:${dev.port}</div>
        </div>
      </div>
      <span class="device-cta">${trusted ? 'Send Now' : 'Send →'}</span>
    `;

    row.addEventListener('click', async () => {
      if (State.stagedFiles.length === 0) {
        const picked = await window.ezshare.selectFiles();
        if (!picked || picked.length === 0) {
          showToast('Select at least one file to send.', 'info');
          return;
        }
        addStagedFiles(picked);
      }

      if (trusted) {
        await initiateTransferToDevice(dev, '', false);
      } else {
        promptPairCode(dev);
      }
    });

    container.appendChild(row);
  });
}

// ==========================================================================
// Receive Workspace
// ==========================================================================

function updateReceiveUI() {
  const badge = document.getElementById('receiveStateBadge');
  const dot = document.getElementById('receiveStateDot');
  const label = document.getElementById('receiveStateLabel');
  const toggleBtn = document.getElementById('btnToggleReceive');
  const helper = document.getElementById('receiveHelperText');
  const copyBtn = document.getElementById('btnCopyPairCode');
  const liveDot = document.getElementById('sidebarRecvLiveDot');

  if (badge) badge.classList.toggle('online', State.isReceiving);
  if (dot) dot.className = `status-dot${State.isReceiving ? '' : ' muted'}`;
  if (label) label.textContent = State.isReceiving ? 'Online • Visible on LAN' : 'Offline • Hidden';
  if (toggleBtn) {
    toggleBtn.textContent = State.isReceiving ? 'Stop Receiving' : 'Start Receiving';
    toggleBtn.className = `btn btn-sm ${State.isReceiving ? 'btn-danger' : 'btn-primary'}`;
  }
  if (helper) {
    helper.textContent = State.isReceiving
      ? 'Senders on the same Wi-Fi or Ethernet network can now discover and send files to this device.'
      : 'Turn on receiving to make this device discoverable to nearby senders on your LAN.';
  }
  if (copyBtn) copyBtn.style.display = (State.isReceiving && State.receiverPairCode) ? 'inline-flex' : 'none';
  if (liveDot) liveDot.style.display = State.isReceiving ? 'inline-block' : 'none';

  const digits = State.isReceiving && State.receiverPairCode ? String(State.receiverPairCode).split('') : ['-', '-', '-', '-'];
  for (let i = 0; i < 4; i++) {
    const el = document.getElementById(`codeDigit${i + 1}`);
    if (el) el.textContent = digits[i] || '-';
  }

  const pathEl = document.getElementById('receiverSavePathText');
  if (pathEl && State.receiverFolder) pathEl.textContent = State.receiverFolder;
  updateNetworkUI();
}

async function startReceiving(folder) {
  try {
    State.mode = 'receiver';
    const res = await window.ezshare.startReceiver(folder || '');
    if (res && res.destinationFolder) {
      State.isReceiving = true;
      State.receiverFolder = res.destinationFolder;
      State.receiverPort = res.port || 53318;
      State.receiverPairCode = res.pairCode || '';
      updateReceiveUI();
    } else {
      const picked = await window.ezshare.selectDirectory();
      if (picked) {
        State.receiverFolder = picked;
        await startReceiving(picked);
      }
    }
  } catch (err) {
    showToast(`Could not start receiver: ${err.message}`, 'error');
  }
}

async function stopReceiving() {
  try {
    await window.ezshare.stopReceiver();
  } catch {}
  State.isReceiving = false;
  State.receiverPairCode = '';
  updateReceiveUI();
}

// ==========================================================================
// Saved / Trusted Devices View
// ==========================================================================

function updateSavedDevicesUI() {
  const count = Array.isArray(State.trustedDevices) ? State.trustedDevices.length : 0;
  const countEl = document.getElementById('sidebarSavedCount');
  const clearBtn = document.getElementById('btnClearAllTrusted');
  const list = document.getElementById('trustedDevicesList');

  if (countEl) {
    countEl.textContent = String(count);
    countEl.style.display = count > 0 ? 'inline-flex' : 'none';
  }
  if (clearBtn) {
    clearBtn.style.display = count > 0 ? 'inline-flex' : 'none';
  }
  if (!list) return;

  if (count === 0) {
    list.innerHTML = `
      <div class="empty-box">
        <div class="empty-title">No saved devices yet</div>
        <div class="empty-desc">Keep <strong>"Remember this device"</strong> checked when entering a 4-digit pairing code to skip the code on future transfers in either direction.</div>
      </div>
    `;
    return;
  }

  list.innerHTML = '';
  State.trustedDevices.forEach(dev => {
    const isAndroid = (dev.os || '').toLowerCase() === 'android';
    const icon = isAndroid
      ? `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="2" width="14" height="20" rx="2"></rect><line x1="12" y1="18" x2="12.01" y2="18"></line></svg>`
      : `<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="3" width="20" height="14" rx="2"></rect><line x1="8" y1="21" x2="16" y2="21"></line><line x1="12" y1="17" x2="12" y2="21"></line></svg>`;

    const lastUsed = formatShortDate(dev.lastUsedUtc || dev.pairedAtUtc);
    const meta = lastUsed ? `${dev.os || 'windows'} • Last used ${lastUsed}` : (dev.os || 'windows');

    const row = document.createElement('div');
    row.className = 'list-item-row';
    row.innerHTML = `
      <div class="device-row-left">
        <div class="device-icon" style="color:var(--secondary); background:var(--secondary-soft); border-color:transparent;">${icon}</div>
        <div class="list-item-main">
          <div class="list-item-title">${escapeHtml(dev.deviceName || 'Saved Device')}</div>
          <div class="list-item-sub">${escapeHtml(meta)}</div>
          <div class="list-item-mono mono">${escapeHtml(dev.deviceId)}</div>
        </div>
      </div>
      <button class="btn btn-danger btn-xs">Remove</button>
    `;
    row.querySelector('button').addEventListener('click', async () => {
      if (!window.ezshare.removeTrustedDevice) return;
      try {
        await window.ezshare.removeTrustedDevice(dev.deviceId);
        showToast(`Removed ${dev.deviceName} from saved devices.`, 'info');
      } catch (err) {
        showToast(`Failed to remove device: ${err.message}`, 'error');
      }
    });
    list.appendChild(row);
  });
}

async function refreshTrustedDevices() {
  if (!window.ezshare.getTrustedDevices) return;
  try {
    State.trustedDevices = await window.ezshare.getTrustedDevices() || [];
    updateSavedDevicesUI();
    renderDiscoveredDevices();
  } catch {}
}

// ==========================================================================
// Pairing Code Modal
// ==========================================================================

function promptPairCode(device) {
  State.pendingPairDevice = device;
  const modal = document.getElementById('pairCodeModal');
  const input = document.getElementById('pairCodeInput');
  const err = document.getElementById('pairCodeError');
  const sub = document.getElementById('pairModalSubtitle');
  const remRow = document.getElementById('rememberDeviceRow');
  const remChk = document.getElementById('chkRememberDevice');
  if (!modal || !input) return;

  if (sub) sub.textContent = `Enter the 4-digit code shown on ${device.name}.`;
  input.value = '';
  if (err) err.style.display = 'none';

  const canTrust = !!window.ezshare.getTrustedDevices && !!device.supportsTrust;
  if (remRow) remRow.style.display = canTrust ? 'flex' : 'none';
  if (remChk) remChk.checked = canTrust;

  modal.style.display = 'flex';
  setTimeout(() => input.focus(), 60);
}

function hidePairCodeModal() {
  const modal = document.getElementById('pairCodeModal');
  if (modal) modal.style.display = 'none';
  State.pendingPairDevice = null;
}

async function confirmPairCode() {
  const input = document.getElementById('pairCodeInput');
  const err = document.getElementById('pairCodeError');
  const remRow = document.getElementById('rememberDeviceRow');
  const remChk = document.getElementById('chkRememberDevice');
  const code = input ? input.value.trim() : '';

  if (!/^\d{4}$/.test(code)) {
    if (err) {
      err.textContent = 'Please enter a valid 4-digit numeric code.';
      err.style.display = 'block';
    }
    return;
  }

  const remember = !!(remRow && remRow.style.display !== 'none' && remChk && remChk.checked);
  const target = State.pendingPairDevice;
  hidePairCodeModal();

  if (target) {
    await initiateTransferToDevice(target, code, remember);
  }
}

// ==========================================================================
// Active Transfer Telemetry & Live Throughput Sparkline
// ==========================================================================

function resetTransferUI() {
  State.speedHistory = [];
  const set = (id, val) => { const el = document.getElementById(id); if (el) el.textContent = val; };
  set('metricSpeed', '0.0 MB/s');
  set('metricEta', 'Calculating...');
  set('metricFilesProgress', '0 / 0');
  set('progressBytesText', '0 B / 0 B');
  set('progressPercentText', '0%');
  set('currentFileNameText', 'Initializing session...');
  const fill = document.getElementById('progressBarFill');
  if (fill) fill.style.width = '0%';
  drawSparkline();
}

function drawSparkline() {
  const canvas = document.getElementById('speedSparkline');
  if (!canvas) return;
  const ctx = canvas.getContext('2d');
  if (!ctx) return;

  const rect = canvas.getBoundingClientRect();
  const dpr = window.devicePixelRatio || 1;
  const w = Math.max(200, Math.floor(rect.width || 560));
  const h = Math.max(48, Math.floor(rect.height || 66));

  if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
    canvas.width = w * dpr;
    canvas.height = h * dpr;
  }
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const cs = getComputedStyle(document.documentElement);
  const primary = (cs.getPropertyValue('--primary') || '#FF521B').trim();
  const border = (cs.getPropertyValue('--border') || '#2E2E2B').trim();

  // Subtle horizontal midline
  ctx.strokeStyle = border;
  ctx.lineWidth = 1;
  ctx.beginPath();
  ctx.moveTo(0, h * 0.5);
  ctx.lineTo(w, h * 0.5);
  ctx.stroke();

  const pts = State.speedHistory;
  if (!pts || pts.length < 2) return;

  const maxVal = Math.max(1024 * 1024, ...pts) * 1.15;
  const step = w / Math.max(1, pts.length - 1);

  ctx.beginPath();
  pts.forEach((v, i) => {
    const x = i * step;
    const y = h - 4 - ((v / maxVal) * (h - 10));
    if (i === 0) ctx.moveTo(x, y);
    else ctx.lineTo(x, y);
  });
  ctx.strokeStyle = primary;
  ctx.lineWidth = 2;
  ctx.lineJoin = 'round';
  ctx.stroke();

  // Soft fill under curve
  ctx.lineTo(w, h);
  ctx.lineTo(0, h);
  ctx.closePath();
  ctx.globalAlpha = 0.14;
  ctx.fillStyle = primary;
  ctx.fill();
  ctx.globalAlpha = 1;
}

async function initiateTransferToDevice(targetDevice, pairCode, rememberDevice = false) {
  State.mode = 'sender';
  State.lastTargetDevice = targetDevice;
  stopLanScan();
  resetTransferUI();

  const title = document.getElementById('transferTitle');
  const sub = document.getElementById('transferTargetSub');
  if (title) title.textContent = 'Sending Files...';
  if (sub) sub.textContent = `Streaming to ${targetDevice.name} (${targetDevice.ip})`;

  State.activeOverlay = 'transferActive';
  renderActiveView();

  try {
    await window.ezshare.sendFiles(targetDevice, State.stagedFiles, pairCode, rememberDevice);
  } catch (err) {
    const msg = err.message || String(err);
    resetTransferUI();
    State.activeOverlay = null;
    State.activeTab = 'send';
    renderActiveView();
    startLanScan();

    if (msg.startsWith('TRUST_REVOKED:')) {
      const cleanMsg = msg.replace('TRUST_REVOKED:', '').trim();
      showToast(cleanMsg || 'Saved trust was removed on receiver. Please enter the 4-digit code.', 'info');
      renderDiscoveredDevices();
      promptPairCode(targetDevice);
      return;
    }

    showToast(`Transfer error: ${msg}`, 'error');
  }
}

// ==========================================================================
// Event Wiring & IPC Setup
// ==========================================================================

function setupEventListeners() {
  // Desktop Sidebar & Mobile Bottom Tabs
  document.querySelectorAll('.nav-item, .mobile-tab').forEach(btn => {
    btn.addEventListener('click', () => {
      const tab = btn.getAttribute('data-tab');
      if (tab) switchTab(tab);
    });
  });

  document.getElementById('sidebarDeviceCard')?.addEventListener('click', () => {
    if (isWindowsPlatform()) switchTab('network');
  });

  // Send Tab: File picker & Clear
  const pickFilesHandler = async () => {
    const files = await window.ezshare.selectFiles();
    if (files && files.length > 0) addStagedFiles(files);
  };
  document.getElementById('btnPickFiles')?.addEventListener('click', pickFilesHandler);
  document.getElementById('fileDropzone')?.addEventListener('click', pickFilesHandler);

  document.getElementById('btnClearStaged')?.addEventListener('click', () => {
    State.stagedFiles = [];
    renderStagedFiles();
  });

  document.getElementById('btnToggleScan')?.addEventListener('click', () => {
    if (State.isScanning) stopLanScan();
    else startLanScan();
  });

  // Native Windows Drag-and-Drop onto Send Workspace
  const sendView = document.getElementById('viewSend');
  const dropzone = document.getElementById('fileDropzone');
  if (sendView) {
    sendView.addEventListener('dragover', (e) => {
      e.preventDefault();
      if (dropzone) dropzone.classList.add('drag-over');
    });
    sendView.addEventListener('dragleave', (e) => {
      if (e.target === sendView && dropzone) dropzone.classList.remove('drag-over');
    });
    sendView.addEventListener('drop', async (e) => {
      e.preventDefault();
      if (dropzone) dropzone.classList.remove('drag-over');
      if (window.ezshare.resolveDroppedFiles && e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files.length > 0) {
        const resolved = await window.ezshare.resolveDroppedFiles(e.dataTransfer.files);
        if (resolved && resolved.length > 0) {
          addStagedFiles(resolved);
          showToast(`Added ${resolved.length} file${resolved.length > 1 ? 's' : ''}.`, 'success');
        }
      }
    });
  }

  // Receive Tab
  document.getElementById('btnToggleReceive')?.addEventListener('click', async () => {
    if (State.isReceiving) await stopReceiving();
    else await startReceiving(State.receiverFolder || '');
  });

  document.getElementById('btnChangeReceiverPath')?.addEventListener('click', async () => {
    const picked = await window.ezshare.selectDirectory();
    if (picked) {
      State.receiverFolder = picked;
      await window.ezshare.changeDestinationFolder(picked);
      updateReceiveUI();
      showToast('Destination folder updated.', 'success');
    }
  });

  document.getElementById('btnOpenCurrentSaveDir')?.addEventListener('click', () => {
    if (State.receiverFolder) window.ezshare.openFolder(State.receiverFolder);
  });

  document.getElementById('btnCopyPairCode')?.addEventListener('click', () => {
    if (!State.receiverPairCode) return;
    navigator.clipboard?.writeText(State.receiverPairCode);
    showToast(`Copied pairing code ${State.receiverPairCode}`, 'success');
  });

  // Saved Devices Tab
  document.getElementById('btnClearAllTrusted')?.addEventListener('click', async () => {
    if (!window.ezshare.clearTrustedDevices) return;
    await window.ezshare.clearTrustedDevices();
    showToast('All saved devices removed.', 'info');
  });

  // Network, Firewall & Auto-Update Controls
  document.getElementById('btnRefreshNetworks')?.addEventListener('click', async () => {
    await refreshNetworkAndFirewallState();
    showToast('Network adapters refreshed.', 'info');
  });

  document.getElementById('btnApplyFirewallModal')?.addEventListener('click', triggerFirewallConfiguration);
  document.getElementById('btnQuickAllowFirewall')?.addEventListener('click', triggerFirewallConfiguration);

  document.getElementById('btnUpdateAction')?.addEventListener('click', async () => {
    if (!State.updateStatus) return;
    if (State.updateStatus.state === 'available' && window.ezshare.downloadUpdate) {
      await window.ezshare.downloadUpdate();
    } else if (State.updateStatus.state === 'ready' && window.ezshare.installUpdate) {
      stopAutoRestartCountdown();
      await window.ezshare.installUpdate();
    }
  });

  document.getElementById('btnUpdateDismiss')?.addEventListener('click', () => {
    State.updateDismissed = true;
    stopAutoRestartCountdown();
    const banner = document.getElementById('updateBanner');
    if (banner) banner.style.display = 'none';
  });

  document.getElementById('btnCheckUpdatesModal')?.addEventListener('click', async () => {
    if (!window.ezshare.checkForUpdates) return;
    if (State.updateStatus && State.updateStatus.state === 'ready' && window.ezshare.installUpdate) {
      stopAutoRestartCountdown();
      await window.ezshare.installUpdate();
      return;
    }
    State.updateDismissed = false;
    const res = await window.ezshare.checkForUpdates();
    if (res && res.state === 'up_to_date') showToast(res.message || 'Up to date.', 'success');
    else if (res && res.state === 'error') showToast(res.message || 'Update check failed.', 'error');
  });

  document.getElementById('chkAutoUpdate')?.addEventListener('change', async (e) => {
    if (!window.ezshare.setAutoUpdateEnabled) return;
    const enabled = !!e.target.checked;
    await window.ezshare.setAutoUpdateEnabled(enabled);
    if (!enabled) stopAutoRestartCountdown();
    showToast(enabled ? 'GitHub auto-update enabled.' : 'GitHub auto-update disabled.', 'info');
  });

  // Windows Shortcut & Taskbar Icon Palette Controls
  document.getElementById('selectIconPalette')?.addEventListener('change', async (e) => {
    const mode = e.target.value || 'auto';
    State.iconThemeOverride = mode;
    updateWindowsIconPreview();
    if (window.ezshare.setShortcutIconPreference) {
      const spec = getEffectiveIconThemeSpec();
      await window.ezshare.setShortcutIconPreference(mode, spec);
      showToast(
        mode === 'auto'
          ? 'Windows icon now auto-matches your active app theme.'
          : `Windows icon set to ${spec ? spec.name : mode}.`,
        'success'
      );
    }
  });

  document.getElementById('btnCreateDesktopShortcut')?.addEventListener('click', async () => {
    if (!window.ezshare.createDesktopShortcut) return;
    const spec = getEffectiveIconThemeSpec();
    try {
      await window.ezshare.createDesktopShortcut(spec);
      showToast(`Desktop shortcut updated with ${spec ? spec.name : 'theme'} icon!`, 'success');
    } catch (err) {
      showToast(`Could not create shortcut: ${err.message}`, 'error');
    }
  });

  document.getElementById('btnOpenIconsFolder')?.addEventListener('click', () => {
    if (window.ezshare.openIconsFolder) window.ezshare.openIconsFolder();
  });

  // Quick-Send Cancel button
  document.getElementById('btnCancelQuickSend')?.addEventListener('click', () => {
    cancelPendingAutoSend();
    showToast('Quick-send cancelled.', 'info');
  });

  // Windows Startup, Explorer Context Menu, & System Tray Toggles
  document.getElementById('chkStartWithWindows')?.addEventListener('change', async (e) => {
    if (!window.ezshare.setStartWithWindows) return;
    const enabled = !!e.target.checked;
    await window.ezshare.setStartWithWindows(enabled);
    showToast(enabled ? 'EzShare will start quietly with Windows.' : 'Removed EzShare from Windows startup.', 'info');
  });

  document.getElementById('chkContextMenu')?.addEventListener('change', async (e) => {
    if (!window.ezshare.setContextMenuEnabled) return;
    const enabled = !!e.target.checked;
    await window.ezshare.setContextMenuEnabled(enabled);
    showToast(enabled ? '"Share with EzShare" added to Windows right-click menu.' : 'Removed "Share with EzShare" from right-click menu.', 'info');
  });

  document.getElementById('chkRunInBackground')?.addEventListener('change', async (e) => {
    if (!window.ezshare.setRunInBackground) return;
    const enabled = !!e.target.checked;
    await window.ezshare.setRunInBackground(enabled);
    showToast(enabled ? 'Closing window will minimize EzShare to the system tray.' : 'Closing window will quit EzShare completely.', 'info');
  });

  // Active Transfer & Complete Actions
  document.getElementById('btnCancelTransfer')?.addEventListener('click', async () => {
    try {
      if (window.ezshare.cancelTransfer) await window.ezshare.cancelTransfer();
      else if (window.ezshare.cancelSend) await window.ezshare.cancelSend();
    } catch {}
    showToast('Transfer cancelled. Incomplete files removed.', 'info');
    resetTransferUI();
    State.activeOverlay = null;
    State.activeTab = State.mode === 'receiver' ? 'receive' : 'send';
    renderActiveView();
  });

  document.getElementById('btnOpenSaveDirectory')?.addEventListener('click', () => {
    if (State.receiverFolder) window.ezshare.openFolder(State.receiverFolder);
  });

  document.getElementById('btnReturnHome')?.addEventListener('click', () => {
    if (State.mode === 'sender') State.stagedFiles = [];
    State.transferSummary = null;
    State.activeOverlay = null;
    State.activeTab = State.mode === 'receiver' ? 'receive' : 'send';
    renderStagedFiles();
    renderActiveView();
  });

  // Pairing Modal
  document.getElementById('btnCancelPairModal')?.addEventListener('click', hidePairCodeModal);
  document.getElementById('btnCancelPairModalFooter')?.addEventListener('click', hidePairCodeModal);
  document.getElementById('btnConfirmPairCode')?.addEventListener('click', confirmPairCode);
  document.getElementById('pairCodeModal')?.addEventListener('click', (e) => {
    if (e.target && e.target.id === 'pairCodeModal') hidePairCodeModal();
  });

  const pairInput = document.getElementById('pairCodeInput');
  if (pairInput) {
    pairInput.addEventListener('input', (e) => {
      e.target.value = e.target.value.replace(/[^0-9]/g, '');
    });
    pairInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') confirmPairCode();
      else if (e.key === 'Escape') hidePairCodeModal();
    });
  }
}

function setupIPCListeners() {
  window.ezshare.onDevicesUpdated((devices) => {
    State.discoveredDevices = Array.isArray(devices) ? devices : [];
    renderDiscoveredDevices();
    tryFulfillPendingAutoSend();
  });

  if (window.ezshare.onQuickSendRequested) {
    window.ezshare.onQuickSendRequested((payload) => {
      handleQuickSendPayload(payload);
    });
  }

  window.ezshare.onTransferRequested((data) => {
    State.mode = 'receiver';
    resetTransferUI();
    const title = document.getElementById('transferTitle');
    const sub = document.getElementById('transferTargetSub');
    if (title) title.textContent = 'Receiving Files...';
    if (sub) sub.textContent = `Incoming from ${data.senderName} (${data.totalFiles} file${data.totalFiles > 1 ? 's' : ''}, ${formatBytes(data.totalSizeBytes)})`;
    State.activeOverlay = 'transferActive';
    renderActiveView();
  });

  window.ezshare.onTransferProgress((p) => {
    const speed = p.speedBytesPerSec || 0;
    State.speedHistory.push(speed);
    if (State.speedHistory.length > 48) State.speedHistory.shift();

    const set = (id, val) => { const el = document.getElementById(id); if (el) el.textContent = val; };
    set('metricSpeed', formatSpeed(speed));
    set('metricEta', formatEta(p.etaSeconds));
    if (p.currentFileIndex) set('metricFilesProgress', `${p.currentFileIndex} / ${p.totalFiles}`);

    const pct = Math.min(100, Math.round(p.progressPercent || 0));
    const fill = document.getElementById('progressBarFill');
    if (fill) fill.style.width = `${pct}%`;
    set('progressPercentText', `${pct}%`);

    const transferred = p.totalBytesSentSoFar || p.totalSessionBytesReceived || 0;
    const total = p.totalSizeBytes || p.totalSessionBytes || 0;
    set('progressBytesText', `${formatBytes(transferred)} / ${formatBytes(total)}`);

    if (p.currentFileName || p.filename) {
      set('currentFileNameText', p.currentFileName || p.filename);
    }
    drawSparkline();
  });

  if (window.ezshare.onTransferCancelled) {
    window.ezshare.onTransferCancelled((data) => {
      const reason = (data && data.reason) ? data.reason : 'Transfer cancelled. Incomplete file removed.';
      showToast(reason, 'info');
      resetTransferUI();
      State.activeOverlay = null;
      State.activeTab = State.mode === 'receiver' ? 'receive' : 'send';
      renderActiveView();
    });
  }

  if (window.ezshare.onTransferFailed) {
    window.ezshare.onTransferFailed((data) => {
      const reason = (data && data.reason) ? data.reason : 'Transfer failed.';
      if (String(reason).startsWith('TRUST_REVOKED:')) {
        if (!isWindowsPlatform()) {
          const clean = String(reason).replace('TRUST_REVOKED:', '').trim();
          resetTransferUI();
          State.activeOverlay = null;
          State.activeTab = 'send';
          renderActiveView();
          startLanScan();
          showToast(clean || 'Saved trust removed on receiver. Enter 4-digit code.', 'info');
          if (State.lastTargetDevice) promptPairCode(State.lastTargetDevice);
        }
        return;
      }
      showToast(reason, 'error');
      resetTransferUI();
      State.activeOverlay = null;
      State.activeTab = State.mode === 'receiver' ? 'receive' : 'send';
      renderActiveView();
    });
  }

  window.ezshare.onTransferComplete((summary) => {
    State.transferSummary = summary;
    const sub = document.getElementById('completeSubtitle');
    const stats = document.getElementById('completeStatsBox');
    const openBtn = document.getElementById('btnOpenSaveDirectory');

    if (sub) {
      sub.textContent = State.mode === 'sender'
        ? `Sent ${summary.totalFiles} file${summary.totalFiles > 1 ? 's' : ''} successfully.`
        : `Received and saved ${summary.totalFiles} file${summary.totalFiles > 1 ? 's' : ''}.`;
    }
    if (openBtn) {
      openBtn.style.display = (State.mode === 'receiver' && State.receiverFolder) ? 'inline-flex' : 'none';
    }
    if (stats) {
      const dur = summary.totalDurationSec ? `${summary.totalDurationSec.toFixed(1)}s` : 'Instant';
      const avg = summary.avgSpeedBytesPerSec ? formatSpeed(summary.avgSpeedBytesPerSec) : '--';
      const size = formatBytes(summary.totalSizeBytes || summary.totalBytes || 0);
      stats.innerHTML = `
        <div class="complete-stat"><span class="complete-stat-label">Files</span><span class="complete-stat-val mono">${summary.totalFiles}</span></div>
        <div class="complete-stat"><span class="complete-stat-label">Total Size</span><span class="complete-stat-val mono">${size}</span></div>
        <div class="complete-stat"><span class="complete-stat-label">Duration</span><span class="complete-stat-val mono">${dur}</span></div>
        <div class="complete-stat"><span class="complete-stat-label">Avg Speed</span><span class="complete-stat-val mono">${avg}</span></div>
      `;
    }

    State.activeOverlay = 'transferComplete';
    renderActiveView();
  });

  window.ezshare.onError((err) => {
    showToast(`Error: ${err}`, 'error');
  });

  if (window.ezshare.onNetworkStatusUpdated) {
    window.ezshare.onNetworkStatusUpdated(applyNetworkStatus);
  }
  if (window.ezshare.onFirewallStatusUpdated) {
    window.ezshare.onFirewallStatusUpdated(updateFirewallUI);
  }
  if (window.ezshare.onTrustedDevicesUpdated) {
    window.ezshare.onTrustedDevicesUpdated((devices) => {
      State.trustedDevices = Array.isArray(devices) ? devices : [];
      updateSavedDevicesUI();
      renderDiscoveredDevices();
    });
  }
  if (window.ezshare.onUpdateStatusUpdated) {
    window.ezshare.onUpdateStatusUpdated(updateAutoUpdateUI);
  }
}

// ==========================================================================
// Bootstrap
// ==========================================================================

async function initApp() {
  // 1. Render UI synchronously BEFORE awaiting IPC so first paint is instant
  renderThemeGallery();
  renderStagedFiles();
  setupEventListeners();
  setupIPCListeners();
  renderActiveView();

  // 2. Sync saved theme with native Windows title bar / Android system bars
  if (window.EzShareThemes) {
    window.EzShareThemes.apply(window.EzShareThemes.getSavedId(), true);
  }

  // 3. Hydrate local info asynchronously without blocking initial paint
  try {
    State.localInfo = await window.ezshare.getLocalInfo();
    if (State.localInfo.networkStatus) State.networkStatus = State.localInfo.networkStatus;
    if (State.localInfo.firewallStatus) State.firewallStatus = State.localInfo.firewallStatus;
    if (Array.isArray(State.localInfo.trustedDevices)) State.trustedDevices = State.localInfo.trustedDevices;

    // Hide Windows-only Network tab on Android
    const navNet = document.getElementById('navNetworkDesktop');
    if (navNet && !isWindowsPlatform()) navNet.style.display = 'none';

    // Update dropzone & themes copy on mobile
    if (!isWindowsPlatform()) {
      const dzTitle = document.getElementById('dropzoneTitle');
      if (dzTitle) dzTitle.textContent = 'Tap to choose files from your device';
      const themesSub = document.getElementById('themesPageSub');
      if (themesSub) themesSub.textContent = '16 handcrafted palettes. Your Android app icon also adapts automatically to your phone theme (Android 13+).';
    } else {
      State.iconThemeOverride = State.localInfo.iconThemeOverride || 'auto';
      populateIconPaletteDropdown();
      updateWindowsIconPreview();

      // Hydrate Windows integration toggles
      const chkStart = document.getElementById('chkStartWithWindows');
      const chkCtx = document.getElementById('chkContextMenu');
      const chkBg = document.getElementById('chkRunInBackground');
      if (chkStart && typeof State.localInfo.startWithWindows === 'boolean') chkStart.checked = State.localInfo.startWithWindows;
      if (chkCtx && typeof State.localInfo.contextMenuEnabled === 'boolean') chkCtx.checked = State.localInfo.contextMenuEnabled;
      if (chkBg && typeof State.localInfo.runInBackground === 'boolean') chkBg.checked = State.localInfo.runInBackground;

      // Pre-generate all 16 palette .ico files into %LocalAppData%\EzShare\icons
      if (window.ezshare.syncAllThemeIcons && window.EzShareThemes) {
        const specs = window.EzShareThemes.list.map(t => ({
          id: t.id, name: t.name, bg: t.bg, surface: t.surface, border: t.border, primary: t.primary, text: t.text
        }));
        window.ezshare.syncAllThemeIcons(specs);
      }
      // If user locked a specific icon palette, apply it on startup
      if (State.iconThemeOverride !== 'auto' && window.ezshare.setShortcutIconPreference) {
        window.ezshare.setShortcutIconPreference(State.iconThemeOverride, getEffectiveIconThemeSpec());
      }
    }

    updateNetworkUI();
    updateFirewallUI(State.firewallStatus);
    updateSavedDevicesUI();
    updateReceiveUI();
    if (State.localInfo.updateStatus) updateAutoUpdateUI(State.localInfo.updateStatus);

    // Check if launched via Windows right-click menu or Android Share Sheet
    if (window.ezshare.getPendingQuickSend) {
      const pending = await window.ezshare.getPendingQuickSend();
      if (pending) handleQuickSendPayload(pending);
    }
  } catch (err) {
    console.error('Failed to initialize local info:', err);
  }
}

window.addEventListener('DOMContentLoaded', initApp);
window.addEventListener('resize', () => {
  if (State.activeOverlay === 'transferActive') drawSparkline();
});
