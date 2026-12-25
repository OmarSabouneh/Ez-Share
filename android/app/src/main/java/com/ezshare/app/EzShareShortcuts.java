package com.ezshare.app;

import android.content.Context;
import android.content.Intent;

import androidx.core.content.pm.ShortcutInfoCompat;
import androidx.core.content.pm.ShortcutManagerCompat;
import androidx.core.graphics.drawable.IconCompat;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

public final class EzShareShortcuts {
    public static final String SHARE_CATEGORY = "com.ezshare.app.category.SHARE_TARGET";
    public static final String SHORTCUT_PREFIX = "ezshare_peer_";

    private EzShareShortcuts() {}

    public static void syncSavedDeviceShortcuts(Context ctx, List<TrustedDeviceStore.TrustedDevice> savedDevices) {
        try {
            List<ShortcutInfoCompat> shortcuts = new ArrayList<>();
            Set<String> categories = new HashSet<>(Collections.singletonList(SHARE_CATEGORY));
            int max = Math.min(4, ShortcutManagerCompat.getMaxShortcutCountPerActivity(ctx));
            if (max <= 0) max = 4;

            IconCompat icon = IconCompat.createWithResource(ctx, R.mipmap.ic_launcher);

            for (int i = 0; i < savedDevices.size() && i < max; i++) {
                TrustedDeviceStore.TrustedDevice d = savedDevices.get(i);
                if (d == null || d.deviceId == null || d.deviceId.trim().isEmpty()) continue;

                String label = (d.deviceName != null && !d.deviceName.trim().isEmpty()) ? d.deviceName.trim() : "Saved Device";
                Intent intent = new Intent(ctx, QuickShareActivity.class);
                intent.setAction(Intent.ACTION_SEND);
                intent.putExtra(QuickShareActivity.EXTRA_TARGET_DEVICE_ID, d.deviceId);

                ShortcutInfoCompat sc = new ShortcutInfoCompat.Builder(ctx, SHORTCUT_PREFIX + d.deviceId)
                        .setShortLabel(label)
                        .setLongLabel("Send to " + label)
                        .setIcon(icon)
                        .setCategories(categories)
                        .setLongLived(true)
                        .setIntent(intent)
                        .build();
                shortcuts.add(sc);
            }

            ShortcutManagerCompat.setDynamicShortcuts(ctx, shortcuts);
        } catch (Exception ignored) {}
    }

    public static String extractDeviceIdFromShortcutId(String shortcutId) {
        if (shortcutId != null && shortcutId.startsWith(SHORTCUT_PREFIX)) {
            return shortcutId.substring(SHORTCUT_PREFIX.length());
        }
        return "";
    }
}
