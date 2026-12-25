package com.ezshare.app;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Handler;
import android.os.Looper;

import org.json.JSONArray;
import org.json.JSONObject;

import java.security.SecureRandom;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Date;
import java.util.List;
import java.util.Locale;
import java.util.TimeZone;

public class TrustedDeviceStore {

    public interface StoreCallback {
        void onDevicesChanged(String publicJsonArray);
    }

    public static class TrustedDevice {
        public String deviceId;
        public String deviceName;
        public String os;
        public String trustToken;
        public String pairedAtUtc;
        public String lastUsedUtc;
    }

    private static final String PREFS_NAME = "ezshare_prefs";
    private static final String KEY_TRUSTED = "trusted_devices_json";

    private final SharedPreferences prefs;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final List<TrustedDevice> devices = new ArrayList<>();
    private StoreCallback callback;

    public TrustedDeviceStore(Context context) {
        this.prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE);
        load();
    }

    public void setCallback(StoreCallback callback) {
        this.callback = callback;
    }

    public static String generateTrustToken() {
        byte[] bytes = new byte[32];
        new SecureRandom().nextBytes(bytes);
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) {
            sb.append(String.format(Locale.US, "%02x", b & 0xFF));
        }
        return sb.toString();
    }

    private static String nowIsoUtc() {
        SimpleDateFormat sdf = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US);
        sdf.setTimeZone(TimeZone.getTimeZone("UTC"));
        return sdf.format(new Date());
    }

    public synchronized JSONArray getAllPublicJsonArray() {
        List<TrustedDevice> sorted = new ArrayList<>(devices);
        Collections.sort(sorted, (a, b) -> {
            String la = a.lastUsedUtc != null ? a.lastUsedUtc : "";
            String lb = b.lastUsedUtc != null ? b.lastUsedUtc : "";
            return lb.compareTo(la);
        });

        JSONArray arr = new JSONArray();
        for (TrustedDevice d : sorted) {
            try {
                JSONObject o = new JSONObject();
                o.put("deviceId", d.deviceId);
                o.put("deviceName", d.deviceName);
                o.put("os", d.os);
                o.put("pairedAtUtc", d.pairedAtUtc);
                o.put("lastUsedUtc", d.lastUsedUtc);
                arr.put(o);
            } catch (Exception ignored) {}
        }
        return arr;
    }

    public synchronized String getAllPublicJson() {
        return getAllPublicJsonArray().toString();
    }

    public synchronized String getTokenFor(String deviceId) {
        if (deviceId == null || deviceId.trim().isEmpty()) return null;
        for (TrustedDevice d : devices) {
            if (d.deviceId.equalsIgnoreCase(deviceId.trim())) {
                return d.trustToken;
            }
        }
        return null;
    }

    public synchronized boolean isTrusted(String deviceId) {
        return getTokenFor(deviceId) != null;
    }

    public synchronized TrustedDevice getById(String deviceId) {
        if (deviceId == null || deviceId.trim().isEmpty()) return null;
        for (TrustedDevice d : devices) {
            if (d.deviceId.equalsIgnoreCase(deviceId.trim())) {
                return d;
            }
        }
        return null;
    }

    public synchronized List<TrustedDevice> getAllSnapshot() {
        List<TrustedDevice> sorted = new ArrayList<>(devices);
        Collections.sort(sorted, (a, b) -> {
            String la = a.lastUsedUtc != null ? a.lastUsedUtc : "";
            String lb = b.lastUsedUtc != null ? b.lastUsedUtc : "";
            return lb.compareTo(la);
        });
        return sorted;
    }

    public synchronized boolean validateToken(String deviceId, String token, String updatedName, String updatedOs) {
        if (deviceId == null || token == null || deviceId.trim().isEmpty() || token.trim().isEmpty()) {
            return false;
        }
        for (TrustedDevice d : devices) {
            if (d.deviceId.equalsIgnoreCase(deviceId.trim()) && constantTimeEquals(d.trustToken, token.trim())) {
                d.lastUsedUtc = nowIsoUtc();
                if (updatedName != null && !updatedName.trim().isEmpty()) d.deviceName = updatedName.trim();
                if (updatedOs != null && !updatedOs.trim().isEmpty()) d.os = updatedOs.trim();
                save();
                notifyChanged();
                return true;
            }
        }
        return false;
    }

    public synchronized void addOrUpdate(String deviceId, String deviceName, String os, String trustToken) {
        if (deviceId == null || trustToken == null || deviceId.trim().isEmpty() || trustToken.trim().isEmpty()) {
            return;
        }
        String cleanId = deviceId.trim();
        String now = nowIsoUtc();

        for (TrustedDevice d : devices) {
            if (d.deviceId.equalsIgnoreCase(cleanId)) {
                if (deviceName != null && !deviceName.trim().isEmpty()) d.deviceName = deviceName.trim();
                if (os != null && !os.trim().isEmpty()) d.os = os.trim();
                d.trustToken = trustToken.trim();
                d.lastUsedUtc = now;
                save();
                notifyChanged();
                return;
            }
        }

        TrustedDevice item = new TrustedDevice();
        item.deviceId = cleanId;
        item.deviceName = (deviceName != null && !deviceName.trim().isEmpty()) ? deviceName.trim() : "Device";
        item.os = (os != null && !os.trim().isEmpty()) ? os.trim() : "windows";
        item.trustToken = trustToken.trim();
        item.pairedAtUtc = now;
        item.lastUsedUtc = now;
        devices.add(item);
        save();
        notifyChanged();
    }

    public synchronized void touchLastUsed(String deviceId, String updatedName) {
        if (deviceId == null || deviceId.trim().isEmpty()) return;
        for (TrustedDevice d : devices) {
            if (d.deviceId.equalsIgnoreCase(deviceId.trim())) {
                d.lastUsedUtc = nowIsoUtc();
                if (updatedName != null && !updatedName.trim().isEmpty()) d.deviceName = updatedName.trim();
                save();
                notifyChanged();
                return;
            }
        }
    }

    public synchronized boolean remove(String deviceId) {
        if (deviceId == null || deviceId.trim().isEmpty()) return false;
        boolean removed = false;
        for (int i = devices.size() - 1; i >= 0; i--) {
            if (devices.get(i).deviceId.equalsIgnoreCase(deviceId.trim())) {
                devices.remove(i);
                removed = true;
            }
        }
        if (removed) {
            save();
            notifyChanged();
        }
        return removed;
    }

    public synchronized void clearAll() {
        devices.clear();
        save();
        notifyChanged();
    }

    private void load() {
        devices.clear();
        try {
            String raw = prefs.getString(KEY_TRUSTED, "[]");
            JSONArray arr = new JSONArray(raw);
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.optJSONObject(i);
                if (o == null) continue;
                String id = o.optString("deviceId", "");
                String tok = o.optString("trustToken", "");
                if (id.isEmpty() || tok.isEmpty()) continue;
                TrustedDevice d = new TrustedDevice();
                d.deviceId = id;
                d.deviceName = o.optString("deviceName", "Device");
                d.os = o.optString("os", "windows");
                d.trustToken = tok;
                d.pairedAtUtc = o.optString("pairedAtUtc", "");
                d.lastUsedUtc = o.optString("lastUsedUtc", "");
                devices.add(d);
            }
        } catch (Exception ignored) {}
    }

    private void save() {
        try {
            JSONArray arr = new JSONArray();
            for (TrustedDevice d : devices) {
                JSONObject o = new JSONObject();
                o.put("deviceId", d.deviceId);
                o.put("deviceName", d.deviceName);
                o.put("os", d.os);
                o.put("trustToken", d.trustToken);
                o.put("pairedAtUtc", d.pairedAtUtc);
                o.put("lastUsedUtc", d.lastUsedUtc);
                arr.put(o);
            }
            prefs.edit().putString(KEY_TRUSTED, arr.toString()).apply();
        } catch (Exception ignored) {}
    }

    private void notifyChanged() {
        if (callback == null) return;
        final String json = getAllPublicJson();
        mainHandler.post(() -> callback.onDevicesChanged(json));
    }

    private static boolean constantTimeEquals(String a, String b) {
        if (a == null || b == null || a.length() != b.length()) return false;
        int diff = 0;
        for (int i = 0; i < a.length(); i++) {
            diff |= a.charAt(i) ^ b.charAt(i);
        }
        return diff == 0;
    }
}
