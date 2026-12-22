// ==========================================================================
// EzShare Renderer Application Logic (Windows & Android Cross-Platform)
// ==========================================================================

// Android Bridge Shim
if (window.AndroidHost && !window.ezshare) {
  let _reqId = 0;
  window._pending = window._pending || {};
  window.__ezshare_resolve = function(id, res, err) {
    if (window._pending[id]) {
      if (err) window._pending[id].reject(new Error(err));
      else window._pending[id].resolve(res);
      delete window._pending[id];
    }
  };
  const _listeners = {};
  window.__ezshare_dispatch = function(eventName, data) {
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
    startDiscovery: () => callAndroid('startDiscovery'),
    stopDiscovery: () => callAndroid('stopDiscovery'),
    sendFiles: (targetDevice, files, pairCode, rememberDevice) => callAndroid('sendFiles', { targetDevice, files, pairCode, rememberDevice: !!rememberDevice }),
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

const State = {
  currentView: 'viewHome',
  mode: null, // 'sender' | 'receiver' | null
  stagedFiles: [],
  discoveredDevices: [],
  receiverFolder: null,
  receiverPort: 53318,
  localInfo: {
    deviceName: 'Windows Device',
    version: '2.1.0',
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
  lastTargetDevice: null,
  transferSummary: null
};

// DOM Elements
const views = {
  home: document.getElementById('viewHome'),
  senderFiles: document.getElementById('viewSenderFiles'),
  senderDiscovery: document.getElementById('viewSenderDiscovery'),
  receiverReady: document.getElementById('viewReceiverReady'),
  transferActive: document.getElementById('viewTransferActive'),
  transferComplete: document.getElementById('viewTransferComplete')
};

// Formatting utilities
function formatBytes(bytes) {
  if (!bytes || bytes === 0) return '0 B';
  const k = 1024;
  const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
  const i = Math.floor(Math.log(bytes) / Math.log(k));
  return `${parseFloat((bytes / Math.pow(k, i)).toFixed(2))} ${sizes[i]}`;
}

function formatSpeed(bytesPerSec) {
  if (!bytesPerSec || bytesPerSec <= 0) return '0.0 MB/s';
  const mbPerSec = bytesPerSec / (1024 * 1024);
  if (mbPerSec >= 1) {
    return `${mbPerSec.toFixed(1)} MB/s`;
  }
  const kbPerSec = bytesPerSec / 1024;
  return `${kbPerSec.toFixed(0)} KB/s`;
}

function formatTime(seconds) {
  if (!seconds || seconds <= 0 || !isFinite(seconds)) return 'Calculating...';
  if (seconds < 60) return `~${seconds}s`;
  const mins = Math.floor(seconds / 60);
  const secs = seconds % 60;
  return `~${mins}m ${secs}s`;
}

// Global Toast Popup Helper
let _toastTimer = null;
function showToast(message, type = 'info') {
  const toast = document.getElementById('toastNotification');
  const toastMsg = document.getElementById('toastMessage');
  const toastIcon = document.getElementById('toastIcon');
  if (!toast || !toastMsg) return;

  toastMsg.textContent = message;
  if (toastIcon) {
    toastIcon.textContent = type === 'error' ? '❌' : (type === 'success' ? '✅' : 'ℹ️');
  }

  toast.style.display = 'flex';
  if (_toastTimer) clearTimeout(_toastTimer);
  _toastTimer = setTimeout(() => {
    toast.style.display = 'none';
  }, 4000);
}

// Navigation helper
function switchView(targetViewId) {
  Object.values(views).forEach(v => {
    if (v) v.classList.remove('active');
  });

  const target = document.getElementById(targetViewId);
  if (target) {
    target.classList.add('active');
    State.currentView = targetViewId;
  }
}

function escapeHtml(str) {
  return String(str || '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function updateNetworkBadgeUI() {
  const networkIpText = document.getElementById('networkIpText');
  const networkBadge = document.getElementById('networkBadge');
  const statusDot = document.getElementById('networkStatusDot');
  const chevron = document.getElementById('networkChevron');
  const receiverNetText = document.getElementById('receiverNetworkText');

  const isWindows = (State.localInfo.os || '').toLowerCase() === 'windows' && !!window.ezshare.getNetworkStatus;
  if (chevron) {
    chevron.style.display = isWindows ? 'inline-block' : 'none';
  }
  if (networkBadge) {
    networkBadge.classList.toggle('interactive', isWindows);
  }

  const active = State.networkStatus && State.networkStatus.activeAdapter;
  const ip = (active && active.ip) ? active.ip : (State.localInfo.ip || '127.0.0.1');
  const netLabel = (active && (active.name || active.type))
    ? (active.name || active.type)
    : (State.localInfo.networkName || State.localInfo.networkType || '');
  const netDesc = (active && active.description)
    ? active.description
    : (State.localInfo.networkDescription || '');

  const hasValidLan = ip && ip !== '127.0.0.1';

  if (statusDot) {
    statusDot.classList.toggle('warn', !hasValidLan);
  }

  if (networkIpText) {
    if (!hasValidLan) {
      networkIpText.textContent = 'No Local LAN';
    } else if (netLabel) {
      networkIpText.textContent = `${netLabel} • ${ip}`;
    } else {
      networkIpText.textContent = `${State.localInfo.deviceName} (${ip})`;
    }
  }

  if (networkBadge) {
    const tooltipParts = [];
    if (State.localInfo.deviceName) tooltipParts.push(`Device: ${State.localInfo.deviceName}`);
    if (netLabel) tooltipParts.push(`Network: ${netLabel}`);
    if (netDesc) tooltipParts.push(`Adapter: ${netDesc}`);
    if (hasValidLan) tooltipParts.push(`IP: ${ip}`);
    if (isWindows) tooltipParts.push('Click to inspect networks & firewall');
    networkBadge.title = tooltipParts.join(' | ');
  }

  if (receiverNetText) {
    if (!hasValidLan) {
      receiverNetText.textContent = 'No local LAN detected — connect to Wi-Fi or Ethernet';
    } else {
      const label = netLabel ? `${netLabel} • ` : '';
      receiverNetText.textContent = `${label}${ip}:${State.receiverPort || 53318}`;
    }
  }
}

function updateFirewallUI(fwStatus) {
  State.firewallStatus = fwStatus;
  const badge = document.getElementById('firewallBadge');
  const badgeText = document.getElementById('firewallBadgeText');
  const modalPill = document.getElementById('modalFirewallPill');
  const modalDesc = document.getElementById('modalFirewallDesc');
  const applyBtn = document.getElementById('btnApplyFirewallModal');

  const isWindows = (State.localInfo.os || '').toLowerCase() === 'windows' && !!window.ezshare.configureFirewall;
  if (!isWindows || !fwStatus) {
    if (badge) badge.style.display = 'none';
    return;
  }

  if (badge) {
    badge.style.display = fwStatus.isConfigured ? 'none' : 'inline-flex';
    badge.classList.toggle('fw-ok', !!fwStatus.isConfigured);
    badge.classList.toggle('fw-warn', !fwStatus.isConfigured);
    badge.title = fwStatus.message || 'Windows Firewall status';
  }

  if (badgeText) {
    badgeText.textContent = fwStatus.isConfigured ? 'Firewall OK' : 'Allow Firewall';
  }

  if (modalPill) {
    modalPill.textContent = fwStatus.isConfigured ? 'Active' : (fwStatus.hasBlockingRule ? 'Blocked' : 'Not Configured');
    modalPill.className = `fw-pill-inline ${fwStatus.isConfigured ? 'ok' : 'warn'}`;
  }

  if (modalDesc) {
    modalDesc.textContent = fwStatus.message || 'Allows UDP 53317 (Discovery) and TCP 53318-53327 (Transfer) on your local network subnet only.';
  }

  if (applyBtn) {
    applyBtn.textContent = fwStatus.isConfigured ? 'Re-apply Local Firewall Rules' : 'Add Local Firewall Exception';
  }
}

function renderNetworkModal() {
  const availList = document.getElementById('availableAdaptersList');
  const ignoredList = document.getElementById('ignoredAdaptersList');
  if (!availList || !ignoredList) return;

  const status = State.networkStatus || { availableAdapters: [], ignoredAdapters: [] };
  const available = status.availableAdapters || [];
  const ignored = status.ignoredAdapters || [];

  if (available.length === 0) {
    availList.innerHTML = `<div class="adapter-empty">No active physical LAN (Wi-Fi / Ethernet) adapter found. Please check your local network connection.</div>`;
  } else {
    availList.innerHTML = '';
    available.forEach(adapter => {
      const item = document.createElement('div');
      item.className = `adapter-item ${adapter.isSelected ? 'selected' : ''}`;
      const tags = [];
      if (adapter.isDefaultRoute) tags.push('<span class="adapter-tag primary">Primary Route</span>');
      if (adapter.type) tags.push(`<span class="adapter-tag">${escapeHtml(adapter.type)}</span>`);

      item.innerHTML = `
        <div class="adapter-item-main">
          <div class="adapter-item-top">
            <span class="adapter-name">${escapeHtml(adapter.name)}</span>
            <div class="adapter-tags">${tags.join('')}</div>
          </div>
          <div class="adapter-desc">${escapeHtml(adapter.description)}</div>
          <div class="adapter-ip-row">IP: <strong>${escapeHtml(adapter.ip)}</strong> &bull; Broadcast: ${escapeHtml(adapter.broadcastIp)}</div>
        </div>
        <div class="adapter-radio">${adapter.isSelected ? '✓ Active' : 'Use'}</div>
      `;

      item.addEventListener('click', async () => {
        if (!window.ezshare.selectNetworkAdapter) return;
        try {
          const updated = await window.ezshare.selectNetworkAdapter(adapter.id);
          if (updated) {
            State.networkStatus = updated;
            if (updated.activeAdapter) {
              State.localInfo.ip = updated.activeAdapter.ip;
              State.localInfo.networkName = updated.activeAdapter.name;
              State.localInfo.networkType = updated.activeAdapter.type;
              State.localInfo.networkDescription = updated.activeAdapter.description;
            }
            updateNetworkBadgeUI();
            renderNetworkModal();
            showToast(`Switched active network to ${adapter.name} (${adapter.ip})`, 'success');
          }
        } catch (err) {
          showToast(`Failed to switch network: ${err.message}`, 'error');
        }
      });

      availList.appendChild(item);
    });
  }

  if (ignored.length === 0) {
    ignoredList.innerHTML = `<div class="ignored-empty">No active VPN or virtual adapters detected (Hamachi, Radmin VPN, WireGuard, WSL, etc. are automatically filtered out).</div>`;
  } else {
    ignoredList.innerHTML = '';
    ignored.forEach(ig => {
      const row = document.createElement('div');
      row.className = 'ignored-item';
      row.innerHTML = `
        <div class="ignored-item-left">
          <span class="ignored-name">${escapeHtml(ig.name)}</span>
          <span class="ignored-desc">${escapeHtml(ig.description)} (${escapeHtml(ig.ip)})</span>
        </div>
        <span class="ignored-reason">${escapeHtml(ig.reason)}</span>
      `;
      ignoredList.appendChild(row);
    });
  }

  updateFirewallUI(State.firewallStatus);
}

async function openNetworkModal() {
  if ((State.localInfo.os || '').toLowerCase() !== 'windows' || !window.ezshare.getNetworkStatus) return;
  const modal = document.getElementById('networkModal');
  if (!modal) return;
  modal.style.display = 'flex';
  await refreshNetworkAndFirewallState();
}

function closeNetworkModal() {
  const modal = document.getElementById('networkModal');
  if (modal) modal.style.display = 'none';
}

async function refreshNetworkAndFirewallState() {
  try {
    if (window.ezshare.getNetworkStatus) {
      const netStatus = await window.ezshare.getNetworkStatus();
      if (netStatus) {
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
      }
    }
    if (window.ezshare.getFirewallStatus) {
      const fw = await window.ezshare.getFirewallStatus();
      if (fw) State.firewallStatus = fw;
    }
    updateNetworkBadgeUI();
    renderNetworkModal();
  } catch (err) {
    console.error('Failed to refresh network/firewall status:', err);
  }
}

async function triggerFirewallConfiguration() {
  if (!window.ezshare.configureFirewall) return;
  const applyBtn = document.getElementById('btnApplyFirewallModal');
  if (applyBtn) {
    applyBtn.disabled = true;
    applyBtn.textContent = 'Applying Firewall Rules...';
  }
  try {
    const res = await window.ezshare.configureFirewall();
    if (res && res.status) {
      updateFirewallUI(res.status);
    }
    if (res && res.success) {
      showToast('Windows Firewall exceptions added for local transfers!', 'success');
    } else {
      showToast((res && res.error) ? res.error : 'Could not update Windows Firewall rules.', 'error');
    }
  } catch (err) {
    showToast(`Firewall update failed: ${err.message}`, 'error');
  } finally {
    if (applyBtn) {
      applyBtn.disabled = false;
      updateFirewallUI(State.firewallStatus);
    }
  }
}

// ==========================================================================
// Saved / Trusted Devices UI (v2.1)
// ==========================================================================

function isDeviceTrusted(deviceId) {
  if (!deviceId || !Array.isArray(State.trustedDevices)) return false;
  const lower = String(deviceId).toLowerCase();
  return State.trustedDevices.some(d => String(d.deviceId || '').toLowerCase() === lower);
}

function formatShortDate(isoStr) {
  if (!isoStr) return '';
  try {
    const dt = new Date(isoStr);
    if (isNaN(dt.getTime())) return '';
    return dt.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
  } catch {
    return '';
  }
}

function updateSavedDevicesBadge() {
  const btn = document.getElementById('savedDevicesBtn');
  const countEl = document.getElementById('savedDevicesCount');
  const supportsSaved = !!window.ezshare.getTrustedDevices;
  if (!btn) return;

  if (!supportsSaved) {
    btn.style.display = 'none';
    return;
  }

  btn.style.display = 'inline-flex';
  const count = Array.isArray(State.trustedDevices) ? State.trustedDevices.length : 0;
  if (countEl) {
    countEl.textContent = String(count);
    countEl.style.display = count > 0 ? 'inline-flex' : 'none';
  }
}

function renderTrustedDevicesModal() {
  const list = document.getElementById('trustedDevicesList');
  const clearBtn = document.getElementById('btnClearAllTrusted');
  if (!list) return;

  const devices = Array.isArray(State.trustedDevices) ? State.trustedDevices : [];
  if (clearBtn) {
    clearBtn.style.display = devices.length > 0 ? 'inline-flex' : 'none';
  }

  if (devices.length === 0) {
    list.innerHTML = `
      <div class="trusted-empty-state">
        <p><strong>No saved devices yet.</strong></p>
        <p>Keep <em>"Remember this device"</em> checked when entering a 4-digit pairing code to skip the code on future transfers between trusted devices.</p>
      </div>
    `;
    return;
  }

  list.innerHTML = '';
  devices.forEach(dev => {
    const isAndroid = (dev.os || '').toLowerCase() === 'android';
    const osIcon = isAndroid
      ? `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="2" width="14" height="20" rx="2" ry="2"></rect><line x1="12" y1="18" x2="12.01" y2="18"></line></svg>`
      : `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="3" width="20" height="14" rx="2" ry="2"></rect><line x1="8" y1="21" x2="16" y2="21"></line><line x1="12" y1="17" x2="12" y2="21"></line></svg>`;

    const lastUsed = formatShortDate(dev.lastUsedUtc || dev.pairedAtUtc);
    const metaText = lastUsed ? `${dev.os || 'windows'} • Last used ${lastUsed}` : `${dev.os || 'windows'}`;

    const row = document.createElement('div');
    row.className = 'trusted-device-row';
    row.innerHTML = `
      <div class="trusted-device-left">
        <div class="trusted-device-icon">${osIcon}</div>
        <div class="trusted-device-info">
          <div class="trusted-device-name">${escapeHtml(dev.deviceName || 'Saved Device')}</div>
          <div class="trusted-device-meta">${escapeHtml(metaText)}</div>
          <div class="trusted-device-id">${escapeHtml(dev.deviceId)}</div>
        </div>
      </div>
      <button class="trusted-remove-btn" title="Remove trusted device">Remove</button>
    `;

    row.querySelector('.trusted-remove-btn').addEventListener('click', async () => {
      if (!window.ezshare.removeTrustedDevice) return;
      try {
        await window.ezshare.removeTrustedDevice(dev.deviceId);
        showToast(`Removed ${dev.deviceName} from saved devices.`, 'info');
      } catch (err) {
        showToast(`Could not remove device: ${err.message}`, 'error');
      }
    });

    list.appendChild(row);
  });
}

async function openTrustedDevicesModal() {
  if (!window.ezshare.getTrustedDevices) return;
  const modal = document.getElementById('trustedDevicesModal');
  if (!modal) return;
  modal.style.display = 'flex';
  try {
    State.trustedDevices = await window.ezshare.getTrustedDevices() || [];
    updateSavedDevicesBadge();
    renderTrustedDevicesModal();
  } catch (err) {
    console.error('Failed to load trusted devices:', err);
  }
}

function closeTrustedDevicesModal() {
  const modal = document.getElementById('trustedDevicesModal');
  if (modal) modal.style.display = 'none';
}

// ==========================================================================
// GitHub Auto-Update UI (v2.1)
// ==========================================================================

function stopAutoRestartCountdown() {
  if (State.autoRestartCountdownTimer) {
    clearInterval(State.autoRestartCountdownTimer);
    State.autoRestartCountdownTimer = null;
  }
}

function startAutoRestartCountdown(versionLabel) {
  stopAutoRestartCountdown();
  if (State.currentView === 'viewTransferActive' || State.updateDismissed) return;

  let remaining = 5;
  const bannerText = document.getElementById('updateBannerText');
  if (bannerText) {
    bannerText.textContent = `EzShare v${versionLabel} ready — restarting in ${remaining}s...`;
  }

  State.autoRestartCountdownTimer = setInterval(async () => {
    if (State.currentView === 'viewTransferActive' || State.updateDismissed) {
      stopAutoRestartCountdown();
      if (bannerText && !State.updateDismissed) {
        bannerText.textContent = `EzShare v${versionLabel} ready to install after transfer.`;
      }
      return;
    }

    remaining -= 1;
    if (remaining <= 0) {
      stopAutoRestartCountdown();
      if (bannerText) bannerText.textContent = `Installing EzShare v${versionLabel} and restarting...`;
      try {
        await window.ezshare.installUpdate();
      } catch (err) {
        showToast(`Update restart failed: ${err.message}`, 'error');
      }
    } else if (bannerText) {
      bannerText.textContent = `EzShare v${versionLabel} ready — restarting in ${remaining}s...`;
    }
  }, 1000);
}

function updateAutoUpdateUI(status) {
  if (!status) return;
  State.updateStatus = status;

  const isWindows = (State.localInfo.os || '').toLowerCase() === 'windows' && !!window.ezshare.checkForUpdates;
  const banner = document.getElementById('updateBanner');
  const bannerText = document.getElementById('updateBannerText');
  const progressTrack = document.getElementById('updateProgressTrack');
  const progressFill = document.getElementById('updateProgressFill');
  const actionBtn = document.getElementById('btnUpdateAction');
  const dismissBtn = document.getElementById('btnUpdateDismiss');

  const modalVer = document.getElementById('modalAppVersion');
  const modalStatus = document.getElementById('modalUpdateStatusText');
  const modalCheckBtn = document.getElementById('btnCheckUpdatesModal');
  const autoToggle = document.getElementById('chkAutoUpdate');

  if (modalVer && status.currentVersion) {
    modalVer.textContent = `v${status.currentVersion}`;
  }
  if (autoToggle && typeof status.autoUpdateEnabled === 'boolean') {
    autoToggle.checked = status.autoUpdateEnabled;
  }
  if (modalStatus && status.message) {
    modalStatus.textContent = status.message;
  }
  if (modalCheckBtn) {
    if (status.state === 'checking') {
      modalCheckBtn.disabled = true;
      modalCheckBtn.textContent = 'Checking GitHub...';
    } else if (status.state === 'downloading') {
      modalCheckBtn.disabled = true;
      modalCheckBtn.textContent = `Downloading (${status.downloadPercent || 0}%)...`;
    } else if (status.state === 'ready') {
      modalCheckBtn.disabled = false;
      modalCheckBtn.textContent = `Restart & Install v${status.latestVersion}`;
    } else {
      modalCheckBtn.disabled = false;
      modalCheckBtn.textContent = 'Check for Updates';
    }
  }

  if (!isWindows || !banner) return;

  if (State.updateDismissed || status.state === 'idle' || status.state === 'checking' || status.state === 'up_to_date' || status.state === 'error') {
    stopAutoRestartCountdown();
    banner.style.display = 'none';
    return;
  }

  banner.style.display = 'flex';
  const ver = status.latestVersion || '';

  if (status.state === 'available') {
    stopAutoRestartCountdown();
    if (bannerText) bannerText.textContent = `EzShare v${ver} is available on GitHub.`;
    if (progressTrack) progressTrack.style.display = 'none';
    if (actionBtn) {
      actionBtn.style.display = 'inline-flex';
      actionBtn.disabled = false;
      actionBtn.textContent = 'Download & Update';
    }
    if (dismissBtn) dismissBtn.style.display = 'inline-flex';
  } else if (status.state === 'downloading') {
    stopAutoRestartCountdown();
    const pct = status.downloadPercent || 0;
    if (bannerText) bannerText.textContent = `Downloading EzShare v${ver}... ${pct}%`;
    if (progressTrack) progressTrack.style.display = 'block';
    if (progressFill) progressFill.style.width = `${pct}%`;
    if (actionBtn) actionBtn.style.display = 'none';
    if (dismissBtn) dismissBtn.style.display = 'inline-flex';
  } else if (status.state === 'ready') {
    if (progressTrack) progressTrack.style.display = 'none';
    if (actionBtn) {
      actionBtn.style.display = 'inline-flex';
      actionBtn.disabled = false;
      actionBtn.textContent = 'Restart Now';
    }
    if (dismissBtn) dismissBtn.style.display = 'inline-flex';

    if (status.autoUpdateEnabled && State.currentView !== 'viewTransferActive') {
      startAutoRestartCountdown(ver);
    } else if (bannerText) {
      bannerText.textContent = State.currentView === 'viewTransferActive'
        ? `EzShare v${ver} is ready — install once your transfer finishes.`
        : `EzShare v${ver} is downloaded and ready to install.`;
    }
  }
}

// Initialize App
async function initApp() {
  try {
    State.localInfo = await window.ezshare.getLocalInfo();
    if (State.localInfo.networkStatus) {
      State.networkStatus = State.localInfo.networkStatus;
    }
    if (State.localInfo.firewallStatus) {
      State.firewallStatus = State.localInfo.firewallStatus;
    }
    if (Array.isArray(State.localInfo.trustedDevices)) {
      State.trustedDevices = State.localInfo.trustedDevices;
    }
    updateNetworkBadgeUI();
    updateFirewallUI(State.firewallStatus);
    updateSavedDevicesBadge();
    if (State.localInfo.updateStatus) {
      updateAutoUpdateUI(State.localInfo.updateStatus);
    }
  } catch (err) {
    console.error('Failed to get local info:', err);
  }

  setupEventListeners();
  setupIPCListeners();
}

// Helper to completely reset transfer dashboard UI
function resetTransferUI() {
  const speedEl = document.getElementById('metricSpeed');
  const etaEl = document.getElementById('metricEta');
  const filesEl = document.getElementById('metricFilesProgress');
  const progressFill = document.getElementById('progressBarFill');
  const progressBytes = document.getElementById('progressBytesText');
  const progressPercent = document.getElementById('progressPercentText');
  const currentFileName = document.getElementById('currentFileNameText');

  if (speedEl) speedEl.textContent = '0.0 MB/s';
  if (etaEl) etaEl.textContent = 'Calculating...';
  if (filesEl) filesEl.textContent = '0 / 0 Files';
  if (progressFill) progressFill.style.width = '0%';
  if (progressPercent) progressPercent.textContent = '0%';
  if (progressBytes) progressBytes.textContent = '0 MB / 0 MB';
  if (currentFileName) currentFileName.textContent = 'Initializing transfer session...';
}

// Stored device awaiting 4-digit security code input
let _pendingDevice = null;

function promptPairCode(targetDevice) {
  _pendingDevice = targetDevice;
  const modal = document.getElementById('pairCodeModal');
  const input = document.getElementById('pairCodeInput');
  const error = document.getElementById('pairCodeError');
  const subtitle = document.getElementById('pairModalSubtitle');
  const rememberRow = document.getElementById('rememberDeviceRow');
  const rememberChk = document.getElementById('chkRememberDevice');
  if (!modal || !input) return;

  if (subtitle) {
    subtitle.textContent = `Enter the 4-digit code shown on ${targetDevice.name}`;
  }
  input.value = '';
  if (error) error.style.display = 'none';

  const canTrust = !!window.ezshare.getTrustedDevices && !!targetDevice.supportsTrust;
  if (rememberRow) {
    rememberRow.style.display = canTrust ? 'flex' : 'none';
  }
  if (rememberChk) {
    rememberChk.checked = canTrust;
  }

  modal.style.display = 'flex';
  setTimeout(() => input.focus(), 80);
}

function hidePairCodeModal() {
  const modal = document.getElementById('pairCodeModal');
  if (modal) modal.style.display = 'none';
  _pendingDevice = null;
}

async function confirmPairCode() {
  const input = document.getElementById('pairCodeInput');
  const error = document.getElementById('pairCodeError');
  const rememberChk = document.getElementById('chkRememberDevice');
  const rememberRow = document.getElementById('rememberDeviceRow');
  const code = input ? input.value.trim() : '';

  if (!code || code.length !== 4 || !/^\d{4}$/.test(code)) {
    if (error) {
      error.textContent = 'Please enter a valid 4-digit numeric code.';
      error.style.display = 'block';
    }
    return;
  }

  const shouldRemember = !!(rememberRow && rememberRow.style.display !== 'none' && rememberChk && rememberChk.checked);
  const target = _pendingDevice;
  hidePairCodeModal();

  if (target) {
    await initiateTransferToDevice(target, code, shouldRemember);
  }
}

function setupEventListeners() {
  // 1. Home: Choose Send
  document.getElementById('btnChooseSend')?.addEventListener('click', async () => {
    State.mode = 'sender';
    resetTransferUI();
    const files = await window.ezshare.selectFiles();
    if (files && files.length > 0) {
      State.stagedFiles = [...files];
      renderStagedFiles();
      switchView('viewSenderFiles');
    }
  });

  // 2. Home: Choose Receive
  document.getElementById('btnChooseReceive')?.addEventListener('click', async () => {
    State.mode = 'receiver';
    resetTransferUI();
    await startReceiving(State.receiverFolder || "");
  });

  // 3. Staging Actions
  document.getElementById('btnBackFromStaging')?.addEventListener('click', () => {
    State.stagedFiles = [];
    resetTransferUI();
    switchView('viewHome');
  });

  document.getElementById('btnAddMoreFiles')?.addEventListener('click', async () => {
    const moreFiles = await window.ezshare.selectFiles();
    if (moreFiles && moreFiles.length > 0) {
      const existingPaths = new Set(State.stagedFiles.map(f => f.path));
      for (const f of moreFiles) {
        if (!existingPaths.has(f.path)) {
          State.stagedFiles.push(f);
        }
      }
      renderStagedFiles();
    }
  });

  document.getElementById('btnProceedToDiscovery')?.addEventListener('click', () => {
    if (State.stagedFiles.length === 0) return;
    window.ezshare.startDiscovery();
    switchView('viewSenderDiscovery');
  });

  // 4. Discovery Actions
  document.getElementById('btnBackFromDiscovery')?.addEventListener('click', () => {
    window.ezshare.stopDiscovery();
    switchView('viewSenderFiles');
  });

  // 5. Receiver Actions
  document.getElementById('btnStopReceiver')?.addEventListener('click', async () => {
    await window.ezshare.stopReceiver();
    resetTransferUI();
    switchView('viewHome');
  });

  document.getElementById('btnChangeReceiverPath')?.addEventListener('click', async () => {
    const newFolder = await window.ezshare.selectDirectory();
    if (newFolder) {
      State.receiverFolder = newFolder;
      await window.ezshare.changeDestinationFolder(newFolder);
      const pathEl = document.getElementById('receiverSavePathText');
      if (pathEl) pathEl.textContent = newFolder;
    }
  });

  // 6. Transfer Actions (Cancel Transfer)
  document.getElementById('btnCancelTransfer')?.addEventListener('click', async () => {
    try {
      if (window.ezshare.cancelTransfer) {
        await window.ezshare.cancelTransfer();
      } else if (window.ezshare.cancelSend) {
        await window.ezshare.cancelSend();
      }
    } catch (e) {}
    showToast('Transfer cancelled. Incomplete files removed.', 'info');
    resetTransferUI();
    if (State.mode === 'receiver') {
      switchView('viewReceiverReady');
    } else {
      switchView('viewSenderFiles');
    }
  });

  // 7. Complete Actions
  document.getElementById('btnOpenSaveDirectory')?.addEventListener('click', () => {
    if (State.receiverFolder) {
      window.ezshare.openFolder(State.receiverFolder);
    }
  });

  document.getElementById('btnReturnHome')?.addEventListener('click', () => {
    State.stagedFiles = [];
    State.transferSummary = null;
    resetTransferUI();
    switchView('viewHome');
  });

  // 8. Pairing Code Modal Actions
  document.getElementById('btnCancelPairModal')?.addEventListener('click', hidePairCodeModal);
  document.getElementById('btnConfirmPairCode')?.addEventListener('click', confirmPairCode);

  const pairInput = document.getElementById('pairCodeInput');
  if (pairInput) {
    pairInput.addEventListener('input', (e) => {
      e.target.value = e.target.value.replace(/[^0-9]/g, '');
    });
    pairInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        confirmPairCode();
      } else if (e.key === 'Escape') {
        hidePairCodeModal();
      }
    });
  }

  // 9. Network & Firewall Inspector Actions
  document.getElementById('networkBadge')?.addEventListener('click', () => {
    openNetworkModal();
  });

  document.getElementById('firewallBadge')?.addEventListener('click', () => {
    if (State.firewallStatus && !State.firewallStatus.isConfigured) {
      triggerFirewallConfiguration();
    } else {
      openNetworkModal();
    }
  });

  document.getElementById('btnCloseNetworkModal')?.addEventListener('click', closeNetworkModal);

  document.getElementById('networkModal')?.addEventListener('click', (e) => {
    if (e.target && e.target.id === 'networkModal') {
      closeNetworkModal();
    }
  });

  document.getElementById('btnRefreshNetworks')?.addEventListener('click', async () => {
    await refreshNetworkAndFirewallState();
    showToast('Network interfaces refreshed.', 'info');
  });

  document.getElementById('btnApplyFirewallModal')?.addEventListener('click', () => {
    triggerFirewallConfiguration();
  });

  // 10. Saved Devices Modal Actions
  document.getElementById('savedDevicesBtn')?.addEventListener('click', () => {
    openTrustedDevicesModal();
  });

  document.getElementById('btnCloseTrustedModal')?.addEventListener('click', closeTrustedDevicesModal);
  document.getElementById('btnDoneTrustedModal')?.addEventListener('click', closeTrustedDevicesModal);

  document.getElementById('trustedDevicesModal')?.addEventListener('click', (e) => {
    if (e.target && e.target.id === 'trustedDevicesModal') {
      closeTrustedDevicesModal();
    }
  });

  document.getElementById('btnClearAllTrusted')?.addEventListener('click', async () => {
    if (!window.ezshare.clearTrustedDevices) return;
    try {
      await window.ezshare.clearTrustedDevices();
      showToast('All saved devices removed.', 'info');
    } catch (err) {
      showToast(`Failed to clear saved devices: ${err.message}`, 'error');
    }
  });

  // 11. GitHub Auto-Update Banner & Modal Actions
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
    if (res && res.state === 'up_to_date') {
      showToast(res.message || 'You are on the latest version.', 'success');
    } else if (res && res.state === 'error') {
      showToast(res.message || 'Update check failed.', 'error');
    }
  });

  document.getElementById('chkAutoUpdate')?.addEventListener('change', async (e) => {
    if (!window.ezshare.setAutoUpdateEnabled) return;
    const enabled = !!e.target.checked;
    await window.ezshare.setAutoUpdateEnabled(enabled);
    if (!enabled) stopAutoRestartCountdown();
    showToast(enabled ? 'GitHub auto-update enabled.' : 'GitHub auto-update disabled.', 'info');
  });
}

// Start Receiver Engine
async function startReceiving(folder) {
  try {
    const res = await window.ezshare.startReceiver(folder || "");
    if (res && res.destinationFolder) {
      State.receiverFolder = res.destinationFolder;
      State.receiverPort = res.port || 53318;
      const nameEl = document.getElementById('receiverDeviceNameText');
      const pathEl = document.getElementById('receiverSavePathText');
      if (nameEl) nameEl.textContent = State.localInfo.deviceName;
      if (pathEl) pathEl.textContent = res.destinationFolder;
      updateNetworkBadgeUI();

      // Update 4-digit code display
      if (res.pairCode) {
        const digits = String(res.pairCode).split('');
        for (let i = 0; i < 4; i++) {
          const digitEl = document.getElementById(`codeDigit${i + 1}`);
          if (digitEl) digitEl.textContent = digits[i] || '-';
        }
      }

      switchView('viewReceiverReady');
    } else {
      const picked = await window.ezshare.selectDirectory();
      if (picked) {
        State.receiverFolder = picked;
        await startReceiving(picked);
      } else {
        switchView('viewHome');
      }
    }
  } catch (err) {
    alert(`Could not start receiver: ${err.message}`);
  }
}

// Render Staged Files
function renderStagedFiles() {
  const container = document.getElementById('stagingFilesList');
  const summaryBadge = document.getElementById('stagingSummaryBadge');
  if (!container) return;

  container.innerHTML = '';
  let totalBytes = 0;

  State.stagedFiles.forEach((file, index) => {
    totalBytes += file.size;

    const row = document.createElement('div');
    row.className = 'file-item-row';
    row.innerHTML = `
      <div class="file-item-info">
        <div class="file-type-icon">
          <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2">
            <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"></path>
            <polyline points="14 2 14 8 20 8"></polyline>
          </svg>
        </div>
        <div class="file-name-meta">
          <span class="file-name" title="${file.name}">${file.name}</span>
          <span class="file-size">${formatBytes(file.size)}</span>
        </div>
      </div>
      <button class="file-remove-btn" data-index="${index}" title="Remove file">
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2">
          <line x1="18" y1="6" x2="6" y2="18"></line>
          <line x1="6" y1="6" x2="18" y2="18"></line>
        </svg>
      </button>
    `;

    row.querySelector('.file-remove-btn').addEventListener('click', (e) => {
      const idx = parseInt(e.currentTarget.getAttribute('data-index'), 10);
      State.stagedFiles.splice(idx, 1);
      if (State.stagedFiles.length === 0) {
        switchView('viewHome');
      } else {
        renderStagedFiles();
      }
    });

    container.appendChild(row);
  });

  if (summaryBadge) {
    summaryBadge.textContent = `${State.stagedFiles.length} file${State.stagedFiles.length > 1 ? 's' : ''} (${formatBytes(totalBytes)})`;
  }
}

// Render Discovered Devices
function renderDiscoveredDevices(devices) {
  const grid = document.getElementById('discoveredDevicesGrid');
  const emptyNotice = document.getElementById('emptyDevicesNotice');
  if (!grid) return;

  // Clear previous device cards except empty notice
  const cards = grid.querySelectorAll('.device-card');
  cards.forEach(c => c.remove());

  if (!devices || devices.length === 0) {
    if (emptyNotice) emptyNotice.style.display = 'block';
    return;
  }

  if (emptyNotice) emptyNotice.style.display = 'none';

  devices.forEach(device => {
    const trusted = isDeviceTrusted(device.id);
    const card = document.createElement('div');
    card.className = `device-card${trusted ? ' trusted-device' : ''}`;

    const isAndroid = (device.os || '').toLowerCase() === 'android';
    const osIcon = isAndroid 
      ? `<svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2"><rect x="5" y="2" width="14" height="20" rx="2" ry="2"></rect><line x1="12" y1="18" x2="12.01" y2="18"></line></svg>`
      : `<svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="3" width="20" height="14" rx="2" ry="2"></rect><line x1="8" y1="21" x2="16" y2="21"></line><line x1="12" y1="17" x2="12" y2="21"></line></svg>`;

    const trustBadge = trusted ? `<span class="device-trusted-pill">✓ Saved • No Code</span>` : '';
    const actionLabel = trusted ? 'Send Instantly &rarr;' : 'Send Files &rarr;';

    card.innerHTML = `
      <div class="device-card-top">
        <div class="device-avatar">${osIcon}</div>
        <div class="device-details">
          <h4>${escapeHtml(device.name)}</h4>
          <span class="device-os-tag">${escapeHtml(device.os || 'Device')}</span>
        </div>
        ${trustBadge}
      </div>
      <div class="device-ip-info">${escapeHtml(device.ip)}:${device.port}</div>
      <div class="device-send-action">
        <span>${actionLabel}</span>
      </div>
    `;

    // Saved trusted devices skip the 4-digit pairing code modal; untrusted devices prompt for code
    card.addEventListener('click', () => {
      if (trusted) {
        initiateTransferToDevice(device, '', false);
      } else {
        promptPairCode(device);
      }
    });

    grid.appendChild(card);
  });
}

// Initiate Transfer from Sender with 4-Digit Security Code (or Saved Trust Token)
async function initiateTransferToDevice(targetDevice, pairCode, rememberDevice = false) {
  State.lastTargetDevice = targetDevice;
  resetTransferUI();
  const transferTitle = document.getElementById('transferTitle');
  const transferTargetSub = document.getElementById('transferTargetSub');
  if (transferTitle) transferTitle.textContent = 'Sending Files...';
  if (transferTargetSub) transferTargetSub.textContent = `Streaming to ${targetDevice.name} (${targetDevice.ip})`;

  switchView('viewTransferActive');

  try {
    await window.ezshare.sendFiles(targetDevice, State.stagedFiles, pairCode, rememberDevice);
  } catch (err) {
    const msg = err.message || String(err);
    resetTransferUI();
    switchView('viewSenderDiscovery');

    if (msg.startsWith('TRUST_REVOKED:')) {
      const cleanMsg = msg.replace('TRUST_REVOKED:', '').trim();
      showToast(cleanMsg || 'Saved trust was removed on receiver. Please enter the 4-digit code.', 'info');
      renderDiscoveredDevices(State.discoveredDevices);
      promptPairCode(targetDevice);
      return;
    }

    showToast(`Transfer error: ${msg}`, 'error');
  }
}

// Setup IPC Listeners from Backend
function setupIPCListeners() {
  // Discovery updates
  window.ezshare.onDevicesUpdated((devices) => {
    State.discoveredDevices = devices;
    if (State.currentView === 'viewSenderDiscovery') {
      renderDiscoveredDevices(devices);
    }
  });

  // Transfer requested by remote sender
  window.ezshare.onTransferRequested((data) => {
    resetTransferUI();
    const transferTitle = document.getElementById('transferTitle');
    const transferTargetSub = document.getElementById('transferTargetSub');
    if (transferTitle) transferTitle.textContent = 'Receiving Files...';
    if (transferTargetSub) transferTargetSub.textContent = `Incoming from ${data.senderName} (${data.totalFiles} files, ${formatBytes(data.totalSizeBytes)})`;

    switchView('viewTransferActive');
  });

  // Live telemetry
  window.ezshare.onTransferProgress((p) => {
    const speedEl = document.getElementById('metricSpeed');
    const etaEl = document.getElementById('metricEta');
    const filesEl = document.getElementById('metricFilesProgress');
    const progressFill = document.getElementById('progressBarFill');
    const progressBytes = document.getElementById('progressBytesText');
    const progressPercent = document.getElementById('progressPercentText');
    const currentFileName = document.getElementById('currentFileNameText');

    if (speedEl) speedEl.textContent = formatSpeed(p.speedBytesPerSec);
    if (etaEl) etaEl.textContent = formatTime(p.etaSeconds);
    if (filesEl && p.currentFileIndex) {
      filesEl.textContent = `${p.currentFileIndex} / ${p.totalFiles} Files`;
    }

    const pct = Math.round(p.progressPercent || 0);
    if (progressFill) progressFill.style.width = `${pct}%`;
    if (progressPercent) progressPercent.textContent = `${pct}%`;

    const transferred = p.totalBytesSentSoFar || p.totalSessionBytesReceived || 0;
    const total = p.totalSizeBytes || p.totalSessionBytes || 0;
    if (progressBytes) {
      progressBytes.textContent = `${formatBytes(transferred)} / ${formatBytes(total)}`;
    }

    if (currentFileName && (p.currentFileName || p.filename)) {
      currentFileName.textContent = `Writing: ${p.currentFileName || p.filename}`;
    }
  });

  // Transfer Cancelled (from remote peer or self)
  if (window.ezshare.onTransferCancelled) {
    window.ezshare.onTransferCancelled((data) => {
      const reason = (data && data.reason) ? data.reason : 'Transfer cancelled. Incomplete file removed.';
      showToast(reason, 'info');
      resetTransferUI();
      if (State.mode === 'receiver') {
        switchView('viewReceiverReady');
      } else {
        switchView('viewSenderFiles');
      }
    });
  }

  // Transfer Failed
  if (window.ezshare.onTransferFailed) {
    window.ezshare.onTransferFailed((data) => {
      const reason = (data && data.reason) ? data.reason : 'Transfer failed.';
      if (String(reason).startsWith('TRUST_REVOKED:')) {
        if ((State.localInfo.os || '').toLowerCase() === 'android') {
          const cleanMsg = String(reason).replace('TRUST_REVOKED:', '').trim();
          resetTransferUI();
          switchView('viewSenderDiscovery');
          showToast(cleanMsg || 'Saved trust was removed on receiver. Please enter the 4-digit code.', 'info');
          renderDiscoveredDevices(State.discoveredDevices);
          if (State.lastTargetDevice) promptPairCode(State.lastTargetDevice);
        }
        return;
      }
      showToast(reason, 'error');
      resetTransferUI();
      if (State.mode === 'receiver') {
        switchView('viewReceiverReady');
      } else {
        switchView('viewSenderFiles');
      }
    });
  }

  // Transfer Complete
  window.ezshare.onTransferComplete((summary) => {
    State.transferSummary = summary;
    const completeSubtitle = document.getElementById('completeSubtitle');
    const statsBox = document.getElementById('completeStatsBox');
    const openDirBtn = document.getElementById('btnOpenSaveDirectory');

    if (completeSubtitle) {
      completeSubtitle.textContent = State.mode === 'sender' 
        ? `Successfully sent ${summary.totalFiles} files.`
        : `Successfully received and saved ${summary.totalFiles} files.`;
    }

    if (openDirBtn) {
      openDirBtn.style.display = (State.mode === 'receiver' && State.receiverFolder) ? 'inline-flex' : 'none';
    }

    if (statsBox) {
      const duration = summary.totalDurationSec ? `${summary.totalDurationSec.toFixed(1)}s` : 'Instant';
      const avgSpeed = summary.avgSpeedBytesPerSec ? formatSpeed(summary.avgSpeedBytesPerSec) : '--';
      const totalSize = formatBytes(summary.totalSizeBytes || summary.totalBytes || 0);

      statsBox.innerHTML = `
        <div class="stat-item">
          <span class="stat-label">Total Files</span>
          <span class="stat-val">${summary.totalFiles}</span>
        </div>
        <div class="stat-item">
          <span class="stat-label">Total Transferred</span>
          <span class="stat-val">${totalSize}</span>
        </div>
        <div class="stat-item">
          <span class="stat-label">Duration</span>
          <span class="stat-val">${duration}</span>
        </div>
        <div class="stat-item">
          <span class="stat-label">Average Speed</span>
          <span class="stat-val">${avgSpeed}</span>
        </div>
      `;
    }

    switchView('viewTransferComplete');
  });

  // Error notifications
  window.ezshare.onError((err) => {
    showToast(`Error: ${err}`, 'error');
  });

  // Live network interface updates (Windows)
  if (window.ezshare.onNetworkStatusUpdated) {
    window.ezshare.onNetworkStatusUpdated((netStatus) => {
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
      updateNetworkBadgeUI();
      const modal = document.getElementById('networkModal');
      if (modal && modal.style.display === 'flex') {
        renderNetworkModal();
      }
    });
  }

  // Live firewall status updates (Windows)
  if (window.ezshare.onFirewallStatusUpdated) {
    window.ezshare.onFirewallStatusUpdated((fwStatus) => {
      updateFirewallUI(fwStatus);
    });
  }

  // Live trusted/saved devices updates (Windows)
  if (window.ezshare.onTrustedDevicesUpdated) {
    window.ezshare.onTrustedDevicesUpdated((devices) => {
      State.trustedDevices = Array.isArray(devices) ? devices : [];
      updateSavedDevicesBadge();
      const modal = document.getElementById('trustedDevicesModal');
      if (modal && modal.style.display === 'flex') {
        renderTrustedDevicesModal();
      }
      if (State.currentView === 'viewSenderDiscovery') {
        renderDiscoveredDevices(State.discoveredDevices);
      }
    });
  }

  // Live GitHub auto-update status updates (Windows)
  if (window.ezshare.onUpdateStatusUpdated) {
    window.ezshare.onUpdateStatusUpdated((status) => {
      updateAutoUpdateUI(status);
    });
  }
}

// Start app on DOM load
window.addEventListener('DOMContentLoaded', initApp);
