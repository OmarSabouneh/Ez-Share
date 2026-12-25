package com.ezshare.app;

import android.annotation.SuppressLint;
import android.content.ClipData;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.provider.OpenableColumns;
import android.view.Window;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Toast;

import androidx.activity.result.ActivityResultLauncher;
import androidx.activity.result.contract.ActivityResultContracts;
import androidx.appcompat.app.AppCompatActivity;
import androidx.core.view.WindowCompat;
import androidx.core.view.WindowInsetsControllerCompat;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.util.ArrayList;
import java.util.List;

public class MainActivity extends AppCompatActivity {

    private WebView webView;
    private DiscoveryService discoveryService;
    private TransferServer transferServer;
    private TransferClient transferClient;
    private TrustedDeviceStore trustedDeviceStore;

    private final List<Uri> selectedFileUris = new ArrayList<>();
    private Uri selectedFolderUri;
    private int currentReqId = 0;
    private boolean webViewLoaded = false;
    private String pendingQuickSendJson = null;

    private ActivityResultLauncher<String[]> filePickerLauncher;
    private ActivityResultLauncher<Uri> folderPickerLauncher;

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        webView = new WebView(this);
        setContentView(webView);

        WebSettings settings = webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setAllowFileAccess(true);
        settings.setAllowContentAccess(true);

        webView.setWebChromeClient(new WebChromeClient());
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public void onPageFinished(WebView view, String url) {
                super.onPageFinished(view, url);
                webViewLoaded = true;
                if (pendingQuickSendJson != null) {
                    String payload = pendingQuickSendJson;
                    pendingQuickSendJson = null;
                    dispatchJsEvent("quick-send-requested", payload);
                }
            }
        });

        // Setup Pickers
        filePickerLauncher = registerForActivityResult(
                new ActivityResultContracts.OpenMultipleDocuments(),
                uris -> {
                    selectedFileUris.clear();
                    JSONArray array = new JSONArray();
                    if (uris != null) {
                        for (Uri uri : uris) {
                            try {
                                getContentResolver().takePersistableUriPermission(
                                        uri, Intent.FLAG_GRANT_READ_URI_PERMISSION);
                            } catch (Exception ignored) {}

                            selectedFileUris.add(uri);
                            JSONObject obj = new JSONObject();
                            try {
                                obj.put("path", uri.toString());
                                obj.put("name", getDisplayName(uri));
                                obj.put("size", getFileSize(uri));
                                array.put(obj);
                            } catch (Exception ignored) {}
                        }
                    }
                    resolvePendingJs(currentReqId, array.toString());
                }
        );

        folderPickerLauncher = registerForActivityResult(
                new ActivityResultContracts.OpenDocumentTree(),
                uri -> {
                    if (uri != null) {
                        try {
                            getContentResolver().takePersistableUriPermission(
                                    uri,
                                    Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                            );
                        } catch (Exception ignored) {}
                        selectedFolderUri = uri;
                        saveDestinationFolder(uri.toString());
                        if (transferServer != null) {
                            transferServer.setDestinationFolder(uri.toString());
                        }
                        resolvePendingJs(currentReqId, "\"" + uri.toString() + "\"");
                    } else {
                        resolvePendingJs(currentReqId, "null");
                    }
                }
        );

        // Services
        trustedDeviceStore = new TrustedDeviceStore(this);
        trustedDeviceStore.setCallback(publicJson ->
                dispatchJsEvent("trusted-devices-updated", publicJson)
        );

        discoveryService = new DiscoveryService(this, devicesJson ->
                dispatchJsEvent("devices-updated", devicesJson)
        );
        discoveryService.setTrustedDeviceStore(trustedDeviceStore);

        transferServer = new TransferServer(this, new TransferServer.ServerCallback() {
            @Override
            public void onTransferRequested(String json) {
                dispatchJsEvent("transfer-requested", json);
            }

            @Override
            public void onTransferProgress(String json) {
                dispatchJsEvent("transfer-progress", json);
            }

            @Override
            public void onTransferComplete(String json) {
                dispatchJsEvent("transfer-complete", json);
            }

            @Override
            public void onTransferCancelled(String reason) {
                JSONObject obj = new JSONObject();
                try { obj.put("reason", reason); } catch (Exception ignored) {}
                dispatchJsEvent("transfer-cancelled", obj.toString());
            }

            @Override
            public void onError(String message) {
                dispatchJsEvent("error", JSONObject.quote(message));
            }
        }, trustedDeviceStore, discoveryService.getDeviceId(), discoveryService.getDeviceName());

        transferClient = new TransferClient(this, new TransferClient.ClientCallback() {
            @Override
            public void onTransferProgress(String json) {
                dispatchJsEvent("transfer-progress", json);
            }

            @Override
            public void onTransferComplete(String json) {
                dispatchJsEvent("transfer-complete", json);
            }

            @Override
            public void onTransferCancelled(String reason) {
                JSONObject obj = new JSONObject();
                try { obj.put("reason", reason); } catch (Exception ignored) {}
                dispatchJsEvent("transfer-cancelled", obj.toString());
            }

            @Override
            public void onError(String message) {
                JSONObject obj = new JSONObject();
                try { obj.put("reason", message); } catch (Exception ignored) {}
                dispatchJsEvent("transfer-failed", obj.toString());
            }
        }, trustedDeviceStore, discoveryService.getDeviceId());

        discoveryService.start();

        // Enable Trusted-Only Standby while app is open so saved devices can send seamlessly
        String savedDest = getSavedDestinationFolder();
        if (savedDest == null || savedDest.isEmpty()) {
            File defDir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "EzShare");
            savedDest = defDir.getAbsolutePath();
        }
        int standbyPort = transferServer.startStandby(savedDest, 53318);
        discoveryService.setTrustedStandby(true, standbyPort);

        // Inject JS interface
        webView.addJavascriptInterface(new AndroidBridge(), "AndroidHost");

        // Handle Android Share Sheet intent if launched via Share -> EzShare
        handleIncomingShareIntent(getIntent());

        // Load UI from assets
        webView.loadUrl("file:///android_asset/index.html");
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handleIncomingShareIntent(intent);
    }

    @SuppressWarnings("deprecation")
    private void handleIncomingShareIntent(Intent intent) {
        if (intent == null) return;
        String action = intent.getAction();
        if (!Intent.ACTION_SEND.equals(action) && !Intent.ACTION_SEND_MULTIPLE.equals(action)) {
            return;
        }

        List<Uri> sharedUris = new ArrayList<>();
        if (Intent.ACTION_SEND.equals(action)) {
            Uri uri = intent.getParcelableExtra(Intent.EXTRA_STREAM);
            if (uri != null) sharedUris.add(uri);
        } else if (Intent.ACTION_SEND_MULTIPLE.equals(action)) {
            ArrayList<Uri> list = intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (list != null) sharedUris.addAll(list);
        }

        if (sharedUris.isEmpty() && intent.getClipData() != null) {
            ClipData clip = intent.getClipData();
            for (int i = 0; i < clip.getItemCount(); i++) {
                Uri u = clip.getItemAt(i).getUri();
                if (u != null) sharedUris.add(u);
            }
        }

        if (sharedUris.isEmpty()) return;

        selectedFileUris.clear();
        JSONArray filesArr = new JSONArray();
        for (Uri uri : sharedUris) {
            selectedFileUris.add(uri);
            try {
                JSONObject f = new JSONObject();
                f.put("path", uri.toString());
                f.put("name", getDisplayName(uri));
                f.put("size", getFileSize(uri));
                filesArr.put(f);
            } catch (Exception ignored) {}
        }

        try {
            JSONObject payload = new JSONObject();
            payload.put("targetDeviceId", "");
            payload.put("targetDeviceName", "");
            payload.put("fromShareSheet", true);
            payload.put("files", filesArr);
            String json = payload.toString();

            if (webViewLoaded) {
                dispatchJsEvent("quick-send-requested", json);
            } else {
                pendingQuickSendJson = json;
            }
        } catch (Exception ignored) {}
    }

    private void dispatchJsEvent(String eventName, String jsonPayload) {
        runOnUiThread(() -> {
            String script = "if (window.__ezshare_dispatch) window.__ezshare_dispatch('" + eventName + "', " + jsonPayload + ");";
            webView.evaluateJavascript(script, null);
        });
    }

    private void resolvePendingJs(int reqId, String jsonResult) {
        runOnUiThread(() -> {
            String script = "if (window.__ezshare_resolve) window.__ezshare_resolve(" + reqId + ", " + jsonResult + ", null);";
            webView.evaluateJavascript(script, null);
        });
    }

    private String getDisplayName(Uri uri) {
        try (Cursor cursor = getContentResolver().query(uri, null, null, null, null)) {
            if (cursor != null && cursor.moveToFirst()) {
                int idx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                if (idx != -1) return cursor.getString(idx);
            }
        } catch (Exception ignored) {}
        return "file_" + System.currentTimeMillis();
    }

    private long getFileSize(Uri uri) {
        try (Cursor cursor = getContentResolver().query(uri, null, null, null, null)) {
            if (cursor != null && cursor.moveToFirst()) {
                int idx = cursor.getColumnIndex(OpenableColumns.SIZE);
                if (idx != -1) return cursor.getLong(idx);
            }
        } catch (Exception ignored) {}
        return 0;
    }

    public class AndroidBridge {
        @JavascriptInterface
        public void callNative(int id, String action, String payload) {
            currentReqId = id;
            runOnUiThread(() -> {
                try {
                    switch (action) {
                        case "selectFiles":
                            filePickerLauncher.launch(new String[]{"*/*"});
                            break;

                        case "selectDirectory":
                            folderPickerLauncher.launch(null);
                            break;

                        case "openFolder":
                            String folderToOpen = payload != null && !payload.isEmpty() && !"null".equals(payload) ? payload.replace("\"", "") : "";
                            if (folderToOpen.isEmpty()) {
                                folderToOpen = getSavedDestinationFolder();
                            }
                            boolean opened = false;
                            if (folderToOpen.startsWith("content://")) {
                                try {
                                    Intent intent = new Intent(Intent.ACTION_VIEW);
                                    intent.setDataAndType(Uri.parse(folderToOpen), "*/*");
                                    intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                                    startActivity(intent);
                                    opened = true;
                                } catch (Exception ignored) {}
                            } else {
                                try {
                                    Intent intent = new Intent(android.app.DownloadManager.ACTION_VIEW_DOWNLOADS);
                                    startActivity(intent);
                                    opened = true;
                                } catch (Exception ignored) {}
                            }
                            if (!opened) {
                                Toast.makeText(MainActivity.this, "Files saved in: " + folderToOpen, Toast.LENGTH_LONG).show();
                            }
                            resolvePendingJs(id, "true");
                            break;

                        case "getLocalInfo":
                            JSONObject info = new JSONObject();
                            info.put("deviceId", discoveryService.getDeviceId());
                            info.put("deviceName", discoveryService.getDeviceName());
                            info.put("ip", DiscoveryService.getLocalIpAddress());
                            info.put("networkName", DiscoveryService.getActiveNetworkName());
                            info.put("networkType", DiscoveryService.getActiveNetworkName());
                            info.put("trustedDevices", trustedDeviceStore.getAllPublicJsonArray());
                            info.put("os", "android");
                            resolvePendingJs(id, info.toString());
                            break;

                        case "getTrustedDevices":
                            resolvePendingJs(id, trustedDeviceStore.getAllPublicJson());
                            break;

                        case "removeTrustedDevice":
                            String remId = payload != null ? payload.replace("\"", "").trim() : "";
                            boolean removed = trustedDeviceStore.remove(remId);
                            resolvePendingJs(id, removed ? "true" : "false");
                            break;

                        case "clearTrustedDevices":
                            trustedDeviceStore.clearAll();
                            resolvePendingJs(id, "true");
                            break;

                        case "getPendingQuickSend":
                            String pq = pendingQuickSendJson;
                            pendingQuickSendJson = null;
                            resolvePendingJs(id, pq != null ? pq : "null");
                            break;

                        case "setTheme":
                            applySystemBarTheme(payload);
                            resolvePendingJs(id, "true");
                            break;

                        case "startDiscovery":
                            discoveryService.startSearching();
                            resolvePendingJs(id, "true");
                            break;

                        case "stopDiscovery":
                            discoveryService.stopSearching();
                            resolvePendingJs(id, "true");
                            break;

                        case "sendFiles":
                            JSONObject p = new JSONObject(payload);
                            JSONObject dev = p.getJSONObject("targetDevice");
                            String ip = dev.getString("ip");
                            int port = dev.getInt("port");
                            String targetId = dev.optString("id", "");
                            String targetName = dev.optString("name", "Device");
                            String targetOs = dev.optString("os", "windows");
                            String pairCode = p.optString("pairCode", "");
                            boolean rememberDevice = p.optBoolean("rememberDevice", false);
                            discoveryService.stopSearching();
                            transferClient.sendFiles(
                                    ip,
                                    port,
                                    selectedFileUris,
                                    discoveryService.getDeviceName(),
                                    pairCode,
                                    targetId,
                                    targetName,
                                    targetOs,
                                    rememberDevice);
                            resolvePendingJs(id, "true");
                            break;

                        case "cancelSend":
                        case "cancelTransfer":
                            transferClient.cancel();
                            transferServer.cancelActiveTransfer();
                            resolvePendingJs(id, "true");
                            break;

                        case "startReceiver":
                            String reqFolder = payload != null && !payload.isEmpty() && !"null".equals(payload) && !"\"\"".equals(payload)
                                    ? payload.replace("\"", "") : "";
                            String targetFolder = reqFolder;
                            if (targetFolder.isEmpty()) {
                                targetFolder = getSavedDestinationFolder();
                            }
                            if (targetFolder.isEmpty()) {
                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && !Environment.isExternalStorageManager()) {
                                    requestAllFilesAccess();
                                }
                                File defDir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "EzShare");
                                if (!defDir.exists()) defDir.mkdirs();
                                targetFolder = defDir.getAbsolutePath();
                                saveDestinationFolder(targetFolder);
                            }

                            int assignedPort = transferServer.start(targetFolder, 53318);
                            discoveryService.setReceiverReady(true, assignedPort);
                            JSONObject res = new JSONObject();
                            res.put("port", assignedPort);
                            res.put("destinationFolder", targetFolder);
                            res.put("pairCode", transferServer.getPairCode());
                            resolvePendingJs(id, res.toString());
                            break;

                        case "stopReceiver":
                            discoveryService.setReceiverReady(false, 53318);
                            transferServer.enterStandbyMode();
                            resolvePendingJs(id, "true");
                            break;

                        case "changeDestinationFolder":
                            String newPath = payload != null && !payload.isEmpty() && !"null".equals(payload) ? payload.replace("\"", "") : "";
                            if (!newPath.isEmpty()) {
                                saveDestinationFolder(newPath);
                                transferServer.setDestinationFolder(newPath);
                                resolvePendingJs(id, "true");
                            } else {
                                folderPickerLauncher.launch(null);
                            }
                            break;

                        default:
                            resolvePendingJs(id, "null");
                            break;
                    }
                } catch (Exception ex) {
                    resolvePendingJs(id, "null");
                }
            });
        }
    }

    private void applySystemBarTheme(String payloadJson) {
        try {
            JSONObject obj = new JSONObject(payloadJson);
            String surfaceHex = obj.optString("surface", "#FFFFFF");
            String bgHex = obj.optString("bg", "#F6F4EF");
            boolean isLight = obj.optBoolean("isLight", true);

            Window window = getWindow();
            if (window != null) {
                window.setStatusBarColor(Color.parseColor(surfaceHex));
                window.setNavigationBarColor(Color.parseColor(surfaceHex));
                WindowInsetsControllerCompat controller = WindowCompat.getInsetsController(window, window.getDecorView());
                if (controller != null) {
                    controller.setAppearanceLightStatusBars(isLight);
                    controller.setAppearanceLightNavigationBars(isLight);
                }
            }
            if (webView != null) {
                webView.setBackgroundColor(Color.parseColor(bgHex));
            }
        } catch (Exception ignored) {}
    }

    private void saveDestinationFolder(String folder) {
        getSharedPreferences("ezshare_prefs", MODE_PRIVATE)
                .edit()
                .putString("destination_folder", folder)
                .apply();
    }

    private String getSavedDestinationFolder() {
        return getSharedPreferences("ezshare_prefs", MODE_PRIVATE)
                .getString("destination_folder", "");
    }

    private void requestAllFilesAccess() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            try {
                if (!Environment.isExternalStorageManager()) {
                    Intent intent = new Intent(android.provider.Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION);
                    intent.setData(Uri.parse("package:" + getPackageName()));
                    startActivity(intent);
                    Toast.makeText(this, "Please enable All Files Access to save files in Downloads", Toast.LENGTH_LONG).show();
                }
            } catch (Exception e) {
                try {
                    Intent intent = new Intent(android.provider.Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION);
                    startActivity(intent);
                } catch (Exception ignored) {}
            }
        }
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        if (discoveryService != null) discoveryService.stop();
        if (transferServer != null) transferServer.stop();
        if (transferClient != null) transferClient.cancel();
    }
}
