package com.ezshare.app;

import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.Uri;
import android.os.Build;
import android.os.IBinder;

import java.util.ArrayList;

public class EzShareBackgroundService extends Service {
    public static final String ACTION_START_STANDBY = "com.ezshare.app.ACTION_START_STANDBY";
    public static final String ACTION_STOP_STANDBY = "com.ezshare.app.ACTION_STOP_STANDBY";
    public static final String ACTION_QUICK_SEND = "com.ezshare.app.ACTION_QUICK_SEND";

    public static final String EXTRA_TARGET_DEVICE_ID = "extra_target_device_id";
    public static final String EXTRA_URIS = "extra_uris";

    public static void startStandby(Context ctx) {
        try {
            Intent intent = new Intent(ctx, EzShareBackgroundService.class);
            intent.setAction(ACTION_START_STANDBY);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                ctx.startForegroundService(intent);
            } else {
                ctx.startService(intent);
            }
        } catch (Exception ignored) {}
    }

    public static void startQuickSend(Context ctx, String targetDeviceId, ArrayList<Uri> uris) {
        try {
            Intent intent = new Intent(ctx, EzShareBackgroundService.class);
            intent.setAction(ACTION_QUICK_SEND);
            intent.putExtra(EXTRA_TARGET_DEVICE_ID, targetDeviceId);
            intent.putParcelableArrayListExtra(EXTRA_URIS, uris);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                ctx.startForegroundService(intent);
            } else {
                ctx.startService(intent);
            }
        } catch (Exception ignored) {}
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent != null ? intent.getAction() : ACTION_START_STANDBY;

        if (ACTION_STOP_STANDBY.equals(action)) {
            stopForeground(true);
            stopSelf();
            return START_NOT_STICKY;
        }

        // Always promote to foreground immediately (Android 8+ requirement)
        startForegroundSafe("Ready for saved devices on local Wi-Fi");

        EzShareRuntime runtime = EzShareRuntime.getInstance(this);
        runtime.ensureStandbyStarted();

        if (ACTION_QUICK_SEND.equals(action) && intent != null) {
            String targetId = intent.getStringExtra(EXTRA_TARGET_DEVICE_ID);
            @SuppressWarnings("deprecation")
            ArrayList<Uri> uris = intent.getParcelableArrayListExtra(EXTRA_URIS);
            if (targetId != null && !targetId.isEmpty() && uris != null && !uris.isEmpty()) {
                runtime.executeSilentQuickSend(targetId, uris, null);
            }
        }

        return START_STICKY;
    }

    private void startForegroundSafe(String status) {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(
                        EzShareNotifications.NOTIF_ID_STANDBY,
                        EzShareNotifications.buildStandbyNotification(this, status),
                        ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
                );
            } else {
                startForeground(
                        EzShareNotifications.NOTIF_ID_STANDBY,
                        EzShareNotifications.buildStandbyNotification(this, status)
                );
            }
        } catch (Exception ignored) {}
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
