package com.ezshare.app;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;

public class DiscoveryService {
    public static final int DISCOVERY_PORT = 53317;
    public static final String PROTOCOL_TAG = "EZSHARE_V1";

    public interface DiscoveryCallback {
        void onDevicesUpdated(String devicesJson);
    }

    private final Context context;
    private final String deviceId;
    private final String deviceName;
    private final DiscoveryCallback callback;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());

    private DatagramSocket socket;
    private Thread listenThread;
    private Thread probeThread;
    private Thread cleanupThread;

    private volatile boolean isRunning = false;
    private volatile boolean isSearching = false;
    private volatile boolean isReceiving = false;
    private volatile boolean isTrustedStandby = false;
    private int receiverPort = 53318;
    private int standbyPort = 53318;
    private TrustedDeviceStore trustedDevices;

    private WifiManager.MulticastLock multicastLock;
    private final Map<String, DeviceInfo> discoveredDevices = new ConcurrentHashMap<>();

    public static class DeviceInfo {
        public String id;
        public String name;
        public String os;
        public String ip;
        public int port;
        public boolean supportsTrust;
        public long lastSeen;
    }

    public DiscoveryService(Context context, DiscoveryCallback callback) {
        this.context = context;
        this.callback = callback;
        this.deviceId = loadOrCreatePersistentDeviceId(context);
        this.deviceName = Build.MANUFACTURER + " " + Build.MODEL;
    }

    private static String loadOrCreatePersistentDeviceId(Context ctx) {
        try {
            android.content.SharedPreferences prefs = ctx.getSharedPreferences("ezshare_prefs", Context.MODE_PRIVATE);
            String saved = prefs.getString("persistent_device_id", "");
            if (saved != null && !saved.isEmpty()) {
                return saved;
            }
            String created = "android_" + Build.MODEL.replaceAll("\\s+", "_") + "_" + UUID.randomUUID().toString().substring(0, 8);
            prefs.edit().putString("persistent_device_id", created).apply();
            return created;
        } catch (Exception ignored) {
            return "android_" + Build.MODEL.replaceAll("\\s+", "_") + "_" + UUID.randomUUID().toString().substring(0, 8);
        }
    }

    public String getDeviceId() { return deviceId; }
    public String getDeviceName() { return deviceName; }

    public synchronized void start() {
        if (isRunning) return;
        isRunning = true;

        try {
            WifiManager wifi = (WifiManager) context.getApplicationContext().getSystemService(Context.WIFI_SERVICE);
            if (wifi != null) {
                multicastLock = wifi.createMulticastLock("EzShareMulticastLock");
                multicastLock.setReferenceCounted(true);
                multicastLock.acquire();
            }
        } catch (Exception ignored) {}

        listenThread = new Thread(this::listenLoop);
        listenThread.start();

        cleanupThread = new Thread(this::cleanupLoop);
        cleanupThread.start();
    }

    public synchronized void setTrustedDeviceStore(TrustedDeviceStore store) {
        this.trustedDevices = store;
    }

    public synchronized void setReceiverReady(boolean ready, int port) {
        this.isReceiving = ready;
        this.receiverPort = port;
    }

    public synchronized void setTrustedStandby(boolean enabled, int port) {
        this.isTrustedStandby = enabled;
        this.standbyPort = port;
    }

    public synchronized void startSearching() {
        isSearching = true;
        discoveredDevices.clear();
        notifyDevicesUpdated();

        if (probeThread != null && probeThread.isAlive()) return;

        probeThread = new Thread(() -> {
            int[] burstDelaysMs = {200, 350, 700};
            int attempt = 0;
            while (isRunning && isSearching) {
                sendProbe();
                int delay = attempt < burstDelaysMs.length ? burstDelaysMs[attempt] : 1500;
                attempt++;
                try {
                    Thread.sleep(delay);
                } catch (InterruptedException e) {
                    break;
                }
            }
        });
        probeThread.start();
    }

    public synchronized void stopSearching() {
        isSearching = false;
    }

    private void sendProbe() {
        try {
            JSONObject senderObj = new JSONObject();
            senderObj.put("id", deviceId);
            senderObj.put("name", deviceName);
            senderObj.put("os", "android");

            JSONObject probe = new JSONObject();
            probe.put("protocol", PROTOCOL_TAG);
            probe.put("action", "DISCOVER_RECEIVERS");
            probe.put("sender", senderObj);

            byte[] data = probe.toString().getBytes(StandardCharsets.UTF_8);

            List<InetAddress> broadcasts = getBroadcastAddresses();
            for (InetAddress bcast : broadcasts) {
                try {
                    DatagramPacket packet = new DatagramPacket(data, data.length, bcast, DISCOVERY_PORT);
                    if (socket != null && !socket.isClosed()) {
                        socket.send(packet);
                    }
                } catch (Exception ignored) {}
            }
        } catch (Exception ignored) {}
    }

    private void listenLoop() {
        try {
            socket = new DatagramSocket(DISCOVERY_PORT);
            socket.setBroadcast(true);
            socket.setReuseAddress(true);

            byte[] buffer = new byte[4096];
            while (isRunning && !socket.isClosed()) {
                DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                socket.receive(packet);

                String msg = new String(packet.getData(), 0, packet.getLength(), StandardCharsets.UTF_8);
                handleMessage(msg, packet.getAddress(), packet.getPort());
            }
        } catch (Exception ignored) {}
    }

    private void handleMessage(String msg, InetAddress senderIp, int senderPort) {
        try {
            JSONObject obj = new JSONObject(msg);
            if (!PROTOCOL_TAG.equals(obj.optString("protocol"))) return;

            String action = obj.optString("action");

            // 1. In Receive mode OR Trusted Standby for a saved device
            if ("DISCOVER_RECEIVERS".equals(action) && (isReceiving || isTrustedStandby)) {
                JSONObject sender = obj.optJSONObject("sender");
                String senderId = sender != null ? sender.optString("id", "") : "";
                if (deviceId.equals(senderId)) return;

                boolean allowed = isReceiving || (isTrustedStandby && trustedDevices != null && trustedDevices.isTrusted(senderId));
                if (!allowed) return;

                JSONObject dev = new JSONObject();
                dev.put("id", deviceId);
                dev.put("name", deviceName);
                dev.put("os", "android");
                dev.put("ip", getLocalIpAddress());
                dev.put("port", isReceiving ? receiverPort : standbyPort);
                dev.put("supportsTrust", true);

                JSONObject reply = new JSONObject();
                reply.put("protocol", PROTOCOL_TAG);
                reply.put("action", "RECEIVER_READY");
                reply.put("device", dev);

                byte[] replyData = reply.toString().getBytes(StandardCharsets.UTF_8);
                DatagramPacket replyPacket = new DatagramPacket(replyData, replyData.length, senderIp, senderPort);
                if (socket != null && !socket.isClosed()) {
                    socket.send(replyPacket);
                }
            }
            // 2. In Searching mode and received response
            else if ("RECEIVER_READY".equals(action) && isSearching) {
                JSONObject dev = obj.optJSONObject("device");
                if (dev != null) {
                    String id = dev.optString("id");
                    if (!deviceId.equals(id)) {
                        DeviceInfo info = new DeviceInfo();
                        info.id = id;
                        info.name = dev.optString("name", "Device");
                        info.os = dev.optString("os", "unknown");
                        // Always use the physical network packet source address for 100% reliable LAN connection
                        info.ip = senderIp.getHostAddress();
                        info.port = dev.optInt("port", 53318);
                        info.supportsTrust = dev.optBoolean("supportsTrust", false);
                        info.lastSeen = System.currentTimeMillis();

                        discoveredDevices.put(id, info);
                        notifyDevicesUpdated();
                    }
                }
            }
        } catch (Exception ignored) {}
    }

    private void cleanupLoop() {
        while (isRunning) {
            try {
                Thread.sleep(2000);
                long now = System.currentTimeMillis();
                boolean changed = false;

                for (Map.Entry<String, DeviceInfo> entry : discoveredDevices.entrySet()) {
                    if (now - entry.getValue().lastSeen > 4500) {
                        discoveredDevices.remove(entry.getKey());
                        changed = true;
                    }
                }

                if (changed) {
                    notifyDevicesUpdated();
                }
            } catch (InterruptedException e) {
                break;
            }
        }
    }

    private void notifyDevicesUpdated() {
        try {
            org.json.JSONArray array = new org.json.JSONArray();
            for (DeviceInfo info : discoveredDevices.values()) {
                JSONObject o = new JSONObject();
                o.put("id", info.id);
                o.put("name", info.name);
                o.put("os", info.os);
                o.put("ip", info.ip);
                o.put("port", info.port);
                o.put("supportsTrust", info.supportsTrust);
                array.put(o);
            }
            final String json = array.toString();
            mainHandler.post(() -> callback.onDevicesUpdated(json));
        } catch (Exception ignored) {}
    }

    private static boolean isIgnoredInterface(NetworkInterface intf) {
        String name = (intf.getName() != null ? intf.getName() : "").toLowerCase();
        String display = (intf.getDisplayName() != null ? intf.getDisplayName() : "").toLowerCase();
        String combined = name + " " + display;
        return combined.contains("tun") ||
               combined.contains("tap") ||
               combined.contains("ppp") ||
               combined.contains("vpn") ||
               combined.contains("wg") ||
               combined.contains("wireguard") ||
               combined.contains("tailscale") ||
               combined.contains("zerotier") ||
               combined.contains("hamachi") ||
               combined.contains("radmin") ||
               combined.contains("rmnet") ||
               combined.contains("dummy") ||
               combined.contains("p2p");
    }

    private static boolean isIgnoredIpv4(InetAddress addr) {
        byte[] b = addr.getAddress();
        if (b == null || b.length != 4) return true;
        int b0 = b[0] & 0xFF;
        int b1 = b[1] & 0xFF;
        if (b0 == 127) return true; // Loopback
        if (b0 == 169 && b1 == 254) return true; // APIPA
        if (b0 == 25 || b0 == 26) return true; // Hamachi / Radmin VPN
        if (b0 == 100 && (b1 & 0xC0) == 64) return true; // Tailscale / CGNAT
        return false;
    }

    public static String getLocalIpAddress() {
        String fallbackIp = null;
        try {
            for (Enumeration<NetworkInterface> en = NetworkInterface.getNetworkInterfaces(); en.hasMoreElements();) {
                NetworkInterface intf = en.nextElement();
                if (!intf.isUp() || intf.isLoopback() || isIgnoredInterface(intf)) continue;

                String ifName = intf.getName() != null ? intf.getName().toLowerCase() : "";
                boolean isWifiOrEth = ifName.startsWith("wlan") || ifName.startsWith("eth") || ifName.startsWith("ap");

                for (Enumeration<InetAddress> enumIp = intf.getInetAddresses(); enumIp.hasMoreElements();) {
                    InetAddress addr = enumIp.nextElement();
                    if (!addr.isLoopbackAddress() && addr.getAddress().length == 4 && !isIgnoredIpv4(addr)) {
                        if (isWifiOrEth) {
                            return addr.getHostAddress();
                        }
                        if (fallbackIp == null) {
                            fallbackIp = addr.getHostAddress();
                        }
                    }
                }
            }
        } catch (Exception ignored) {}
        return fallbackIp != null ? fallbackIp : "127.0.0.1";
    }

    public static String getActiveNetworkName() {
        try {
            for (Enumeration<NetworkInterface> en = NetworkInterface.getNetworkInterfaces(); en.hasMoreElements();) {
                NetworkInterface intf = en.nextElement();
                if (!intf.isUp() || intf.isLoopback() || isIgnoredInterface(intf)) continue;
                String ifName = intf.getName() != null ? intf.getName().toLowerCase() : "";
                for (Enumeration<InetAddress> enumIp = intf.getInetAddresses(); enumIp.hasMoreElements();) {
                    InetAddress addr = enumIp.nextElement();
                    if (!addr.isLoopbackAddress() && addr.getAddress().length == 4 && !isIgnoredIpv4(addr)) {
                        if (ifName.startsWith("wlan") || ifName.startsWith("ap")) return "Wi-Fi";
                        if (ifName.startsWith("eth")) return "Ethernet";
                    }
                }
            }
        } catch (Exception ignored) {}
        return "Wi-Fi";
    }

    private List<InetAddress> getBroadcastAddresses() {
        List<InetAddress> list = new ArrayList<>();
        try {
            list.add(InetAddress.getByName("255.255.255.255"));
            for (Enumeration<NetworkInterface> en = NetworkInterface.getNetworkInterfaces(); en.hasMoreElements();) {
                NetworkInterface intf = en.nextElement();
                if (!intf.isUp() || intf.isLoopback() || isIgnoredInterface(intf)) continue;

                for (InterfaceAddress ifa : intf.getInterfaceAddresses()) {
                    InetAddress addr = ifa.getAddress();
                    InetAddress bcast = ifa.getBroadcast();
                    if (addr != null && bcast != null && !isIgnoredIpv4(addr)) {
                        list.add(bcast);
                    }
                }
            }
        } catch (Exception ignored) {}
        return list;
    }

    public synchronized void stop() {
        isRunning = false;
        isSearching = false;
        isReceiving = false;

        if (socket != null) {
            try { socket.close(); } catch (Exception ignored) {}
            socket = null;
        }

        if (multicastLock != null && multicastLock.isHeld()) {
            try { multicastLock.release(); } catch (Exception ignored) {}
            multicastLock = null;
        }

        discoveredDevices.clear();
    }
}
