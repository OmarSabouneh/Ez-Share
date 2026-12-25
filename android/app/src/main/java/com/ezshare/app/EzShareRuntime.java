package com.ezshare.app;

import android.content.Context;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Environment;
import android.os.PowerManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;

public final class EzShareRuntime {

    public interface UiBridge {
        void onDevicesUpdated(String devicesJson);
        void onTrustedDevicesUpdated(String trustedJson);
        void onTransferRequested(String json);
        void onTransferProgress(String json);
        void onTransferComplete(String json);
        void onTransferCancelled(String reason);
        void onTransferFailed(String reason);
        void onError(String message);
    }

    private static volatile EzShareRuntime instance;

    private final Context appContext;
    private final TrustedDeviceStore trustedDeviceStore;
    private final DiscoveryService discoveryService;
    private final TransferServer transferServer;
    private final TransferClient transferClient;

    private volatile UiBridge uiBridge;
    private volatile String lastReceivedSenderName = "Peer Device";
    private volatile boolean started = false;
    private volatile DiscoveryListener silentDiscoveryListener;

    private interface DiscoveryListener {
        void onDevices(String json);
    }

    private EzShareRuntime(Context context) {
        this.appContext = context.getApplicationContext();

        this.trustedDeviceStore = new TrustedDeviceStore(appContext);
        this.trustedDeviceStore.setCallback(publicJson -> {
            EzShareShortcuts.syncSavedDeviceShortcuts(appContext, trustedDeviceStore.getAllSnapshot());
            UiBridge ui = uiBridge;
            if (ui != null) ui.onTrustedDevicesUpdated(publicJson);
        });

        this.discoveryService = new DiscoveryService(appContext, devicesJson -> {
            DiscoveryListener silent = silentDiscoveryListener;
            if (silent != null) silent.onDevices(devicesJson);
            UiBridge ui = uiBridge;
            if (ui != null) ui.onDevicesUpdated(devicesJson);
        });
        this.discoveryService.setTrustedDeviceStore(trustedDeviceStore);

        this.transferServer = new TransferServer(appContext, new TransferServer.ServerCallback() {
            @Override
            public void onTransferRequested(String json) {
                try {
                    JSONObject obj = new JSONObject(json);
                    String name = obj.optString("senderName", "").trim();
                    if (!name.isEmpty()) lastReceivedSenderName = name;
                } catch (Exception ignored) {}
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferRequested(json);
            }

            @Override
            public void onTransferProgress(String json) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferProgress(json);
            }

            @Override
            public void onTransferComplete(String json) {
                try {
                    JSONObject summary = new JSONObject(json);
                    int files = summary.optInt("totalFiles", 1);
                    long bytes = summary.optLong("totalSizeBytes", 0);
                    EzShareNotifications.showReceiveComplete(appContext, lastReceivedSenderName, files, bytes);
                } catch (Exception ignored) {}
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferComplete(json);
            }

            @Override
            public void onTransferCancelled(String reason) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferCancelled(reason);
            }

            @Override
            public void onError(String message) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onError(message);
            }
        }, trustedDeviceStore, discoveryService.getDeviceId(), discoveryService.getDeviceName());

        this.transferClient = new TransferClient(appContext, new TransferClient.ClientCallback() {
            @Override
            public void onTransferProgress(String json) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferProgress(json);
            }

            @Override
            public void onTransferComplete(String json) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferComplete(json);
            }

            @Override
            public void onTransferCancelled(String reason) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferCancelled(reason);
            }

            @Override
            public void onError(String message) {
                UiBridge ui = uiBridge;
                if (ui != null) ui.onTransferFailed(message);
            }
        }, trustedDeviceStore, discoveryService.getDeviceId());

        EzShareShortcuts.syncSavedDeviceShortcuts(appContext, trustedDeviceStore.getAllSnapshot());
    }

    public static EzShareRuntime getInstance(Context context) {
        if (instance == null) {
            synchronized (EzShareRuntime.class) {
                if (instance == null) {
                    instance = new EzShareRuntime(context);
                }
            }
        }
        return instance;
    }

    public synchronized void ensureStandbyStarted() {
        if (!started) {
            discoveryService.start();
            started = true;
        }
        String dest = getSavedDestinationFolder();
        int port = transferServer.startStandby(dest, TransferServer.DEFAULT_PORT);
        discoveryService.setTrustedStandby(true, port);
    }

    public void setUiBridge(UiBridge bridge) {
        this.uiBridge = bridge;
    }

    public TrustedDeviceStore getTrustedDeviceStore() { return trustedDeviceStore; }
    public DiscoveryService getDiscoveryService() { return discoveryService; }
    public TransferServer getTransferServer() { return transferServer; }
    public TransferClient getTransferClient() { return transferClient; }

    public String getSavedDestinationFolder() {
        String saved = appContext.getSharedPreferences("ezshare_prefs", Context.MODE_PRIVATE)
                .getString("destination_folder", "");
        if (saved != null && !saved.isEmpty()) return saved;
        File defDir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "EzShare");
        if (!defDir.exists()) defDir.mkdirs();
        return defDir.getAbsolutePath();
    }

    public void saveDestinationFolder(String folder) {
        appContext.getSharedPreferences("ezshare_prefs", Context.MODE_PRIVATE)
                .edit()
                .putString("destination_folder", folder)
                .apply();
    }

    /**
     * Completely headless high-speed background send from Android Share Sheet / Direct Share to a Saved Device.
     * Acquires Wi-Fi High-Perf/Low-Latency lock & CPU wake lock during active transfer so background Wi-Fi is never throttled!
     */
    public void executeSilentQuickSend(String targetDeviceId, List<Uri> uris, Runnable onFinished) {
        new Thread(() -> {
            android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY);
            TrustedDeviceStore.TrustedDevice peer = trustedDeviceStore.getById(targetDeviceId);
            String peerName = (peer != null && peer.deviceName != null && !peer.deviceName.isEmpty())
                    ? peer.deviceName : "Saved Device";

            WifiManager.WifiLock wifiLock = null;
            PowerManager.WakeLock wakeLock = null;

            try {
                try {
                    WifiManager wm = (WifiManager) appContext.getSystemService(Context.WIFI_SERVICE);
                    if (wm != null) {
                        int lockMode = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
                                ? WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                                : WifiManager.WIFI_MODE_FULL_HIGH_PERF;
                        wifiLock = wm.createWifiLock(lockMode, "EzShare:HighSpeedTransfer");
                        wifiLock.setReferenceCounted(false);
                        wifiLock.acquire();
                    }
                    PowerManager pm = (PowerManager) appContext.getSystemService(Context.POWER_SERVICE);
                    if (pm != null) {
                        wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "EzShare:TransferCpuLock");
                        wakeLock.setReferenceCounted(false);
                        wakeLock.acquire(30 * 60 * 1000L);
                    }
                } catch (Exception ignored) {}

                ensureStandbyStarted();
                EzShareNotifications.showSendProgress(appContext, peerName, 0, "Connecting on local Wi-Fi...");

                CountDownLatch foundLatch = new CountDownLatch(1);
                AtomicReference<JSONObject> foundPeer = new AtomicReference<>(null);

                silentDiscoveryListener = devicesJson -> {
                    try {
                        JSONArray arr = new JSONArray(devicesJson);
                        for (int i = 0; i < arr.length(); i++) {
                            JSONObject d = arr.optJSONObject(i);
                            if (d != null && targetDeviceId.equalsIgnoreCase(d.optString("id", ""))) {
                                foundPeer.set(d);
                                foundLatch.countDown();
                                break;
                            }
                        }
                    } catch (Exception ignored) {}
                };

                discoveryService.startSearching();
                boolean found = foundLatch.await(8500, TimeUnit.MILLISECONDS);
                discoveryService.stopSearching();
                silentDiscoveryListener = null;

                JSONObject live = foundPeer.get();
                if (!found || live == null) {
                    EzShareNotifications.showSendError(
                            appContext,
                            "Could not reach " + peerName,
                            "Make sure EzShare is running on " + peerName + " on the same Wi-Fi.");
                    return;
                }

                String ip = live.optString("ip", "");
                int port = live.optInt("port", 53318);
                String os = live.optString("os", "windows");
                String liveName = live.optString("name", peerName);

                final long[] lastNotifTime = {0L};
                final int[] lastNotifPct = {-1};
                CountDownLatch sendLatch = new CountDownLatch(1);
                TransferClient bgClient = new TransferClient(appContext, new TransferClient.ClientCallback() {
                    @Override
                    public void onTransferProgress(String json) {
                        try {
                            long now = System.currentTimeMillis();
                            JSONObject p = new JSONObject(json);
                            int pct = (int) Math.round(p.optDouble("progressPercent", 0));
                            // Throttle NotificationManager Binder IPC to max 1/sec so SystemUI never stalls streaming
                            if (now - lastNotifTime[0] >= 1000 && Math.abs(pct - lastNotifPct[0]) >= 4) {
                                lastNotifTime[0] = now;
                                lastNotifPct[0] = pct;
                                double speedMb = p.optDouble("speedBytesPerSec", 0) / (1024.0 * 1024.0);
                                String fn = p.optString("filename", "Streaming files...");
                                String sub = String.format(java.util.Locale.US, "%s • %d%% (%.1f MB/s)", fn, pct, speedMb);
                                EzShareNotifications.showSendProgress(appContext, liveName, pct, sub);
                            }
                        } catch (Exception ignored) {}
                    }

                    @Override
                    public void onTransferComplete(String json) {
                        try {
                            JSONObject s = new JSONObject(json);
                            int files = s.optInt("totalFiles", uris.size());
                            long bytes = s.optLong("totalSizeBytes", 0);
                            EzShareNotifications.showSendComplete(appContext, liveName, files, bytes);
                        } catch (Exception ignored) {}
                        sendLatch.countDown();
                    }

                    @Override
                    public void onTransferCancelled(String reason) {
                        EzShareNotifications.showSendError(appContext, "Transfer Cancelled", reason);
                        sendLatch.countDown();
                    }

                    @Override
                    public void onError(String message) {
                        String clean = message != null ? message.replace("TRUST_REVOKED:", "").trim() : "Transfer failed";
                        EzShareNotifications.showSendError(appContext, "Failed sending to " + liveName, clean);
                        sendLatch.countDown();
                    }
                }, trustedDeviceStore, discoveryService.getDeviceId());

                bgClient.sendFiles(ip, port, uris, discoveryService.getDeviceName(), "", targetDeviceId, liveName, os, false);
                sendLatch.await(30, TimeUnit.MINUTES);
            } catch (Exception ex) {
                EzShareNotifications.showSendError(appContext, "Failed sending to " + peerName, ex.getMessage());
            } finally {
                silentDiscoveryListener = null;
                try { if (wifiLock != null && wifiLock.isHeld()) wifiLock.release(); } catch (Exception ignored) {}
                try { if (wakeLock != null && wakeLock.isHeld()) wakeLock.release(); } catch (Exception ignored) {}
                if (onFinished != null) onFinished.run();
            }
        }).start();
    }
}
