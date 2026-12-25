package com.ezshare.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.os.Build;

import androidx.core.app.NotificationCompat;

import java.util.Locale;

public final class EzShareNotifications {
    public static final String CHANNEL_STANDBY = "ezshare_standby";
    public static final String CHANNEL_TRANSFERS = "ezshare_transfers";

    public static final int NOTIF_ID_STANDBY = 4101;
    public static final int NOTIF_ID_SEND_PROGRESS = 4102;
    private static int nextEventNotifId = 4200;

    private EzShareNotifications() {}

    public static void ensureChannels(Context ctx) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return;
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;

        NotificationChannel standby = new NotificationChannel(
                CHANNEL_STANDBY,
                "Background Ready (Saved Devices)",
                NotificationManager.IMPORTANCE_MIN
        );
        standby.setDescription("Keeps EzShare ready to receive files silently from your saved devices.");
        standby.setShowBadge(false);
        nm.createNotificationChannel(standby);

        NotificationChannel transfers = new NotificationChannel(
                CHANNEL_TRANSFERS,
                "File Transfers",
                NotificationManager.IMPORTANCE_HIGH
        );
        transfers.setDescription("Notifications when files are sent or received via EzShare.");
        nm.createNotificationChannel(transfers);
    }

    public static Notification buildStandbyNotification(Context ctx, String statusText) {
        ensureChannels(ctx);

        Intent openIntent = new Intent(ctx, MainActivity.class);
        openIntent.setFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent openPi = PendingIntent.getActivity(
                ctx, 0, openIntent, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        Intent stopIntent = new Intent(ctx, EzShareBackgroundService.class);
        stopIntent.setAction(EzShareBackgroundService.ACTION_STOP_STANDBY);
        PendingIntent stopPi = PendingIntent.getService(
                ctx, 1, stopIntent, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        return new NotificationCompat.Builder(ctx, CHANNEL_STANDBY)
                .setSmallIcon(R.drawable.ic_launcher_monochrome)
                .setContentTitle("EzShare Ready")
                .setContentText(statusText != null ? statusText : "Ready for saved devices on local Wi-Fi")
                .setOngoing(true)
                .setSilent(true)
                .setPriority(NotificationCompat.PRIORITY_MIN)
                .setContentIntent(openPi)
                .addAction(0, "Stop", stopPi)
                .build();
    }

    public static void showReceiveComplete(Context ctx, String senderName, int totalFiles, long totalBytes) {
        ensureChannels(ctx);
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;

        Intent openDownloads = new Intent(android.app.DownloadManager.ACTION_VIEW_DOWNLOADS);
        openDownloads.setFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        PendingIntent pi = PendingIntent.getActivity(
                ctx, nextEventNotifId, openDownloads, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        String who = (senderName != null && !senderName.trim().isEmpty()) ? senderName.trim() : "Saved Device";
        String body = String.format(Locale.US, "Saved %d file%s (%s) to Downloads/EzShare",
                totalFiles, totalFiles == 1 ? "" : "s", formatSize(totalBytes));

        Notification n = new NotificationCompat.Builder(ctx, CHANNEL_TRANSFERS)
                .setSmallIcon(R.drawable.ic_launcher_monochrome)
                .setContentTitle("Received from " + who)
                .setContentText(body)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .setContentIntent(pi)
                .build();

        nm.notify(nextEventNotifId++, n);
    }

    public static void showSendProgress(Context ctx, String targetName, int percent, String subtitle) {
        ensureChannels(ctx);
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;

        Notification n = new NotificationCompat.Builder(ctx, CHANNEL_TRANSFERS)
                .setSmallIcon(R.drawable.ic_launcher_monochrome)
                .setContentTitle("Sending to " + targetName)
                .setContentText(subtitle)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setSilent(true)
                .setProgress(100, Math.max(0, Math.min(100, percent)), percent <= 0)
                .build();

        nm.notify(NOTIF_ID_SEND_PROGRESS, n);
    }

    public static void showSendComplete(Context ctx, String targetName, int totalFiles, long totalBytes) {
        ensureChannels(ctx);
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;

        nm.cancel(NOTIF_ID_SEND_PROGRESS);

        String body = String.format(Locale.US, "Sent %d file%s (%s)",
                totalFiles, totalFiles == 1 ? "" : "s", formatSize(totalBytes));

        Notification n = new NotificationCompat.Builder(ctx, CHANNEL_TRANSFERS)
                .setSmallIcon(R.drawable.ic_launcher_monochrome)
                .setContentTitle("Sent to " + targetName)
                .setContentText(body)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_DEFAULT)
                .build();

        nm.notify(nextEventNotifId++, n);
    }

    public static void showSendError(Context ctx, String title, String message) {
        ensureChannels(ctx);
        NotificationManager nm = (NotificationManager) ctx.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;

        nm.cancel(NOTIF_ID_SEND_PROGRESS);

        Notification n = new NotificationCompat.Builder(ctx, CHANNEL_TRANSFERS)
                .setSmallIcon(R.drawable.ic_launcher_monochrome)
                .setContentTitle(title)
                .setContentText(message)
                .setStyle(new NotificationCompat.BigTextStyle().bigText(message))
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .build();

        nm.notify(nextEventNotifId++, n);
    }

    public static String formatSize(long bytes) {
        if (bytes >= 1024L * 1024L * 1024L) {
            return String.format(Locale.US, "%.2f GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }
        if (bytes >= 1024L * 1024L) {
            return String.format(Locale.US, "%.1f MB", bytes / (1024.0 * 1024.0));
        }
        if (bytes >= 1024L) {
            return String.format(Locale.US, "%.1f KB", bytes / 1024.0);
        }
        return bytes + " B";
    }
}
