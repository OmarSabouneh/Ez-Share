package com.ezshare.app;

import android.content.ClipData;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import androidx.appcompat.app.AppCompatActivity;
import androidx.core.content.pm.ShortcutManagerCompat;

import com.google.android.material.bottomsheet.BottomSheetDialog;

import java.util.ArrayList;
import java.util.List;

/**
 * Lightweight translucent Share Sheet target activity.
 * Never loads WebView or opens the main EzShare app when sending to a Saved Device!
 */
public class QuickShareActivity extends AppCompatActivity {

    public static final String EXTRA_TARGET_DEVICE_ID = "com.ezshare.app.EXTRA_TARGET_DEVICE_ID";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        Intent intent = getIntent();
        ArrayList<Uri> sharedUris = extractSharedUris(intent);
        if (sharedUris.isEmpty()) {
            finish();
            return;
        }

        // Preserve read URI permissions when handing off to EzShareBackgroundService
        for (Uri u : sharedUris) {
            try {
                grantUriPermission(getPackageName(), u, Intent.FLAG_GRANT_READ_URI_PERMISSION);
            } catch (Exception ignored) {}
        }

        // 1. Check if user tapped a Direct Share saved-device shortcut directly in Android's Share Sheet
        String targetDeviceId = intent != null ? intent.getStringExtra(EXTRA_TARGET_DEVICE_ID) : null;
        if ((targetDeviceId == null || targetDeviceId.isEmpty()) && intent != null) {
            String shortcutId = intent.getStringExtra(ShortcutManagerCompat.EXTRA_SHORTCUT_ID);
            targetDeviceId = EzShareShortcuts.extractDeviceIdFromShortcutId(shortcutId);
        }

        EzShareRuntime runtime = EzShareRuntime.getInstance(this);
        if (targetDeviceId != null && !targetDeviceId.isEmpty() && runtime.getTrustedDeviceStore().isTrusted(targetDeviceId)) {
            TrustedDeviceStore.TrustedDevice peer = runtime.getTrustedDeviceStore().getById(targetDeviceId);
            String label = (peer != null && peer.deviceName != null) ? peer.deviceName : "Saved Device";
            EzShareBackgroundService.startQuickSend(this, targetDeviceId, sharedUris);
            Toast.makeText(this, "Sending to " + label + "...", Toast.LENGTH_SHORT).show();
            finish();
            return;
        }

        // 2. Otherwise show a lightweight translucent bottom sheet of Saved Devices right over the current app
        List<TrustedDeviceStore.TrustedDevice> saved = runtime.getTrustedDeviceStore().getAllSnapshot();
        if (saved.isEmpty()) {
            forwardToMainActivity(intent, sharedUris);
            finish();
            return;
        }

        showSavedDevicesBottomSheet(saved, sharedUris, intent);
    }

    private void showSavedDevicesBottomSheet(
            List<TrustedDeviceStore.TrustedDevice> saved,
            ArrayList<Uri> sharedUris,
            Intent originalIntent) {

        BottomSheetDialog dialog = new BottomSheetDialog(this);
        dialog.setOnCancelListener(d -> finish());
        dialog.setOnDismissListener(d -> {
            if (!isFinishing()) finish();
        });

        int pad = dp(20);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(pad, dp(18), pad, dp(22));
        root.setBackgroundColor(Color.parseColor("#FFFFFF"));

        // Drag handle pill
        View handle = new View(this);
        LinearLayout.LayoutParams hLp = new LinearLayout.LayoutParams(dp(38), dp(4));
        hLp.gravity = Gravity.CENTER_HORIZONTAL;
        hLp.bottomMargin = dp(14);
        handle.setLayoutParams(hLp);
        GradientDrawable handleBg = new GradientDrawable();
        handleBg.setColor(Color.parseColor("#D4D0C5"));
        handleBg.setCornerRadius(dp(4));
        handle.setBackground(handleBg);
        root.addView(handle);

        // Title
        TextView title = new TextView(this);
        int count = sharedUris.size();
        title.setText("Send " + count + " file" + (count == 1 ? "" : "s") + " via EzShare");
        title.setTextSize(TypedValue.COMPLEX_UNIT_SP, 17);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setTextColor(Color.parseColor("#1C1B18"));
        root.addView(title);

        TextView subtitle = new TextView(this);
        subtitle.setText("Choose a saved device to send silently in the background");
        subtitle.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
        subtitle.setTextColor(Color.parseColor("#6E6A60"));
        LinearLayout.LayoutParams subLp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        subLp.topMargin = dp(3);
        subLp.bottomMargin = dp(14);
        subtitle.setLayoutParams(subLp);
        root.addView(subtitle);

        ScrollView scroll = new ScrollView(this);
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(list);

        for (TrustedDeviceStore.TrustedDevice dev : saved) {
            LinearLayout row = buildDeviceRow(
                    dev.deviceName != null ? dev.deviceName : "Saved Device",
                    (dev.os != null ? dev.os.toUpperCase() : "DEVICE") + " • Instant background send",
                    true
            );
            row.setOnClickListener(v -> {
                EzShareBackgroundService.startQuickSend(this, dev.deviceId, sharedUris);
                Toast.makeText(this, "Sending to " + dev.deviceName + "...", Toast.LENGTH_SHORT).show();
                dialog.dismiss();
                finish();
            });
            list.addView(row);
        }

        // Fallback button to open full EzShare app for an untrusted/new device
        LinearLayout otherRow = buildDeviceRow(
                "Choose Another Device...",
                "Open EzShare to scan for new devices",
                false
        );
        otherRow.setOnClickListener(v -> {
            forwardToMainActivity(originalIntent, sharedUris);
            dialog.dismiss();
            finish();
        });
        list.addView(otherRow);

        root.addView(scroll);
        dialog.setContentView(root);
        dialog.show();
    }

    private LinearLayout buildDeviceRow(String name, String sub, boolean isSaved) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.VERTICAL);
        row.setPadding(dp(14), dp(12), dp(14), dp(12));

        GradientDrawable bg = new GradientDrawable();
        bg.setColor(Color.parseColor(isSaved ? "#F6F4EF" : "#FFFFFF"));
        bg.setCornerRadius(dp(10));
        bg.setStroke(dp(1), Color.parseColor(isSaved ? "#1F5E4B" : "#E2DDD2"));
        row.setBackground(bg);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(9);
        row.setLayoutParams(lp);

        TextView t1 = new TextView(this);
        t1.setText(name);
        t1.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
        t1.setTypeface(Typeface.DEFAULT_BOLD);
        t1.setTextColor(Color.parseColor(isSaved ? "#1F5E4B" : "#1C1B18"));
        row.addView(t1);

        TextView t2 = new TextView(this);
        t2.setText(sub);
        t2.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        t2.setTextColor(Color.parseColor("#6E6A60"));
        row.addView(t2);

        return row;
    }

    private void forwardToMainActivity(Intent originalIntent, ArrayList<Uri> sharedUris) {
        Intent fwd = new Intent(this, MainActivity.class);
        fwd.setAction(sharedUris.size() == 1 ? Intent.ACTION_SEND : Intent.ACTION_SEND_MULTIPLE);
        if (sharedUris.size() == 1) {
            fwd.putExtra(Intent.EXTRA_STREAM, sharedUris.get(0));
        } else {
            fwd.putParcelableArrayListExtra(Intent.EXTRA_STREAM, sharedUris);
        }
        if (originalIntent != null && originalIntent.getClipData() != null) {
            fwd.setClipData(originalIntent.getClipData());
        }
        fwd.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_GRANT_READ_URI_PERMISSION);
        startActivity(fwd);
    }

    @SuppressWarnings("deprecation")
    private ArrayList<Uri> extractSharedUris(Intent intent) {
        ArrayList<Uri> result = new ArrayList<>();
        if (intent == null) return result;
        String action = intent.getAction();
        if (Intent.ACTION_SEND.equals(action)) {
            Uri u = intent.getParcelableExtra(Intent.EXTRA_STREAM);
            if (u != null) result.add(u);
        } else if (Intent.ACTION_SEND_MULTIPLE.equals(action)) {
            ArrayList<Uri> list = intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (list != null) result.addAll(list);
        }
        if (result.isEmpty() && intent.getClipData() != null) {
            ClipData clip = intent.getClipData();
            for (int i = 0; i < clip.getItemCount(); i++) {
                Uri u = clip.getItemAt(i).getUri();
                if (u != null) result.add(u);
            }
        }
        return result;
    }

    private int dp(int val) {
        return Math.round(TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP, val, getResources().getDisplayMetrics()));
    }
}
