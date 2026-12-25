package com.ezshare.app;

import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.provider.OpenableColumns;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

public class TransferClient {

    public interface ClientCallback {
        void onTransferProgress(String json);
        void onTransferComplete(String json);
        void onTransferCancelled(String reason);
        void onError(String message);
    }

    public static class FileItem {
        public Uri uri;
        public String name;
        public long size;
    }

    private final Context context;
    private final ClientCallback callback;
    private final TrustedDeviceStore trustedDevices;
    private final String senderId;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private volatile boolean isCancelled = false;
    private String currentTargetIp;
    private int currentTargetPort;

    public TransferClient(Context context, ClientCallback callback, TrustedDeviceStore trustedDevices, String senderId) {
        this.context = context;
        this.callback = callback;
        this.trustedDevices = trustedDevices;
        this.senderId = senderId;
    }

    public void cancel() {
        this.isCancelled = true;
        if (currentTargetIp != null && currentTargetPort > 0) {
            final String ip = currentTargetIp;
            final int p = currentTargetPort;
            new Thread(() -> {
                try {
                    postJson("http://" + ip + ":" + p + "/api/transfer/cancel", "{\"cancelled\":true}");
                } catch (Exception ignored) {}
            }).start();
        }
    }

    public void sendFiles(
            String targetIp,
            int targetPort,
            List<Uri> uris,
            String senderName,
            String pairCode,
            String targetDeviceId,
            String targetDeviceName,
            String targetDeviceOs,
            boolean rememberDevice) {
        this.currentTargetIp = targetIp;
        this.currentTargetPort = targetPort;
        isCancelled = false;
        new Thread(() -> {
            try {
                List<FileItem> files = new ArrayList<>();
                long totalSizeBytes = 0;

                for (Uri uri : uris) {
                    FileItem item = getFileInfo(uri);
                    files.add(item);
                    totalSizeBytes += item.size;
                }

                String savedToken = trustedDevices != null ? trustedDevices.getTokenFor(targetDeviceId) : null;
                boolean usingSavedTrust = savedToken != null && !savedToken.isEmpty() && (pairCode == null || pairCode.trim().isEmpty());
                String proposedToken = (!usingSavedTrust && rememberDevice) ? TrustedDeviceStore.generateTrustToken() : null;

                // 1. Handshake
                JSONObject handshake = new JSONObject();
                handshake.put("senderName", senderName);
                handshake.put("senderId", senderId);
                handshake.put("senderOs", "android");
                handshake.put("totalFiles", files.size());
                handshake.put("totalSizeBytes", totalSizeBytes);

                JSONArray fileArray = new JSONArray();
                for (int i = 0; i < files.size(); i++) {
                    JSONObject fObj = new JSONObject();
                    fObj.put("id", String.valueOf(i));
                    fObj.put("name", files.get(i).name);
                    fObj.put("size", files.get(i).size);
                    fileArray.put(fObj);
                }
                handshake.put("files", fileArray);
                handshake.put("pairCode", pairCode != null ? pairCode : "");
                if (usingSavedTrust) {
                    handshake.put("trustToken", savedToken);
                }
                handshake.put("rememberDevice", !usingSavedTrust && rememberDevice);
                if (proposedToken != null) {
                    handshake.put("proposedTrustToken", proposedToken);
                }

                HttpResult hsRes = postJsonWithBody("http://" + targetIp + ":" + targetPort + "/api/transfer/handshake", handshake.toString());
                if (hsRes.code == 403) {
                    boolean trustRevoked = false;
                    String serverErr = null;
                    try {
                        JSONObject errObj = new JSONObject(hsRes.body);
                        trustRevoked = errObj.optBoolean("trustRevoked", false);
                        serverErr = errObj.optString("error", "");
                    } catch (Exception ignored) {}

                    if (trustRevoked || usingSavedTrust) {
                        if (trustedDevices != null && targetDeviceId != null && !targetDeviceId.isEmpty()) {
                            trustedDevices.remove(targetDeviceId);
                        }
                        throw new Exception("TRUST_REVOKED:" + ((serverErr != null && !serverErr.isEmpty())
                                ? serverErr
                                : "Saved device trust was removed on the receiving device. Please enter the 4-digit pairing code."));
                    }
                    throw new Exception((serverErr != null && !serverErr.isEmpty())
                            ? serverErr
                            : "Invalid 4-digit pairing code. Please verify the code shown on the receiving device.");
                }
                if (hsRes.code < 200 || hsRes.code >= 300) {
                    throw new Exception("Handshake failed with status: " + hsRes.code);
                }

                // Persist mutual trust if confirmed by receiver
                try {
                    JSONObject okObj = new JSONObject(hsRes.body);
                    boolean peerTrusted = okObj.optBoolean("trusted", false);
                    String returnedToken = okObj.optString("trustToken", "");
                    String peerId = okObj.optString("receiverId", targetDeviceId != null ? targetDeviceId : "");
                    String peerName = okObj.optString("receiverName", targetDeviceName != null ? targetDeviceName : "Device");
                    String peerOs = okObj.optString("receiverOs", targetDeviceOs != null ? targetDeviceOs : "windows");

                    if (usingSavedTrust && trustedDevices != null) {
                        trustedDevices.touchLastUsed(peerId, peerName);
                    } else if (rememberDevice && peerTrusted && trustedDevices != null && !peerId.isEmpty()) {
                        String finalToken = !returnedToken.isEmpty() ? returnedToken : (proposedToken != null ? proposedToken : "");
                        if (!finalToken.isEmpty()) {
                            trustedDevices.addOrUpdate(peerId, peerName, peerOs, finalToken);
                        }
                    }
                } catch (Exception ignored) {}

                // 2. Stream Files over raw tuned TCP Socket (bypasses HttpURLConnection 8KB Okio overhead!)
                long totalSentSoFar = 0;
                long startTime = System.currentTimeMillis();
                long lastTelemetry = System.currentTimeMillis();
                long bytesSinceTelemetry = 0;

                for (int i = 0; i < files.size(); i++) {
                    if (isCancelled) throw new Exception("Transfer cancelled by user");

                    FileItem file = files.get(i);
                    String encName = URLEncoder.encode(file.name, "UTF-8");
                    String pathAndQuery = "/api/transfer/file?id=" + i + "&name=" + encName;

                    Socket socket = new Socket();
                    try {
                        socket.setPerformancePreferences(0, 1, 2);
                        socket.setTcpNoDelay(true);
                        socket.setSendBufferSize(2 * 1024 * 1024);
                        socket.setReceiveBufferSize(256 * 1024);
                        socket.setSoTimeout(60000);
                        socket.connect(new InetSocketAddress(targetIp, targetPort), 10000);

                        OutputStream rawOut = socket.getOutputStream();
                        String httpHeader = "POST " + pathAndQuery + " HTTP/1.1\r\n" +
                                "Host: " + targetIp + ":" + targetPort + "\r\n" +
                                "Content-Type: application/octet-stream\r\n" +
                                "Content-Length: " + file.size + "\r\n" +
                                "Connection: close\r\n\r\n";
                        rawOut.write(httpHeader.getBytes(StandardCharsets.UTF_8));

                        try (InputStream rawIn = context.getContentResolver().openInputStream(file.uri);
                             BufferedInputStream in = rawIn != null ? new BufferedInputStream(rawIn, 512 * 1024) : null) {

                            if (in == null) throw new Exception("Cannot read file: " + file.name);

                            byte[] buffer = new byte[512 * 1024];
                            int bytesRead;

                            while ((bytesRead = in.read(buffer)) != -1) {
                                if (isCancelled) {
                                    throw new Exception("Transfer cancelled");
                                }

                                rawOut.write(buffer, 0, bytesRead);
                                totalSentSoFar += bytesRead;
                                bytesSinceTelemetry += bytesRead;

                                long now = System.currentTimeMillis();
                                double elapsed = (now - lastTelemetry) / 1000.0;
                                if (elapsed >= 0.35) {
                                    double speed = bytesSinceTelemetry / elapsed;
                                    long remaining = Math.max(0, totalSizeBytes - totalSentSoFar);
                                    int eta = speed > 0 ? (int) Math.round(remaining / speed) : 0;
                                    double pct = totalSizeBytes > 0 ? Math.min(100.0, ((double) totalSentSoFar / totalSizeBytes) * 100.0) : 100;

                                    JSONObject prog = new JSONObject();
                                    prog.put("filename", file.name);
                                    prog.put("totalBytesSentSoFar", totalSentSoFar);
                                    prog.put("totalSizeBytes", totalSizeBytes);
                                    prog.put("speedBytesPerSec", speed);
                                    prog.put("progressPercent", pct);
                                    prog.put("etaSeconds", eta);
                                    prog.put("currentFileIndex", i + 1);
                                    prog.put("totalFiles", files.size());

                                    final String progStr = prog.toString();
                                    mainHandler.post(() -> callback.onTransferProgress(progStr));

                                    lastTelemetry = now;
                                    bytesSinceTelemetry = 0;
                                }
                            }
                            rawOut.flush();
                        }

                        // Read HTTP status line from receiver
                        InputStream respIn = socket.getInputStream();
                        String statusLine = readLine(respIn);
                        if (statusLine == null || !statusLine.contains(" 200")) {
                            throw new Exception("Receiver error: " + (statusLine != null ? statusLine : "connection closed"));
                        }
                    } finally {
                        try { socket.close(); } catch (Exception ignored) {}
                    }
                }

                // 3. Complete
                postJson("http://" + targetIp + ":" + targetPort + "/api/transfer/complete", "{\"success\":true}");

                double duration = (System.currentTimeMillis() - startTime) / 1000.0;
                double avgSpeed = duration > 0 ? totalSizeBytes / duration : 0;

                JSONObject summary = new JSONObject();
                summary.put("totalFiles", files.size());
                summary.put("totalSizeBytes", totalSizeBytes);
                summary.put("totalDurationSec", duration);
                summary.put("avgSpeedBytesPerSec", avgSpeed);

                final String sumStr = summary.toString();
                mainHandler.post(() -> callback.onTransferComplete(sumStr));

            } catch (Exception ex) {
                if (isCancelled || (ex.getMessage() != null && ex.getMessage().toLowerCase().contains("cancel"))) {
                    mainHandler.post(() -> callback.onTransferCancelled("Transfer cancelled by user."));
                } else {
                    mainHandler.post(() -> callback.onError(ex.getMessage()));
                }
            } finally {
                currentTargetIp = null;
                currentTargetPort = 0;
            }
        }).start();
    }

    private FileItem getFileInfo(Uri uri) {
        FileItem item = new FileItem();
        item.uri = uri;
        item.name = "file_" + System.currentTimeMillis();
        item.size = 0;

        try (Cursor cursor = context.getContentResolver().query(uri, null, null, null, null)) {
            if (cursor != null && cursor.moveToFirst()) {
                int nameIndex = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                int sizeIndex = cursor.getColumnIndex(OpenableColumns.SIZE);

                if (nameIndex != -1) item.name = cursor.getString(nameIndex);
                if (sizeIndex != -1 && !cursor.isNull(sizeIndex)) item.size = cursor.getLong(sizeIndex);
            }
        } catch (Exception ignored) {}

        // Fallback to AssetFileDescriptor / ParcelFileDescriptor stat size if cursor omitted size
        if (item.size <= 0) {
            try (android.content.res.AssetFileDescriptor afd = context.getContentResolver().openAssetFileDescriptor(uri, "r")) {
                if (afd != null && afd.getLength() > 0) {
                    item.size = afd.getLength();
                } else if (afd != null && afd.getParcelFileDescriptor() != null && afd.getParcelFileDescriptor().getStatSize() > 0) {
                    item.size = afd.getParcelFileDescriptor().getStatSize();
                }
            } catch (Exception ignored) {}
        }
        return item;
    }

    private static String readLine(InputStream in) throws Exception {
        StringBuilder sb = new StringBuilder();
        int c;
        while ((c = in.read()) != -1) {
            if (c == '\n') break;
            if (c != '\r') sb.append((char) c);
        }
        return sb.length() == 0 && c == -1 ? null : sb.toString();
    }

    private static class HttpResult {
        int code;
        String body;
    }

    private HttpResult postJsonWithBody(String urlStr, String json) throws Exception {
        HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
        conn.setConnectTimeout(8000);
        conn.setReadTimeout(15000);
        conn.setRequestProperty("Expect", "");
        conn.setRequestMethod("POST");
        conn.setRequestProperty("Content-Type", "application/json");
        conn.setDoOutput(true);
        byte[] bytes = json.getBytes(StandardCharsets.UTF_8);
        conn.setFixedLengthStreamingMode(bytes.length);

        try (OutputStream out = conn.getOutputStream()) {
            out.write(bytes);
            out.flush();
        }

        HttpResult res = new HttpResult();
        res.code = conn.getResponseCode();
        InputStream stream = (res.code >= 200 && res.code < 400) ? conn.getInputStream() : conn.getErrorStream();
        if (stream != null) {
            try (InputStream in = stream) {
                byte[] buf = new byte[4096];
                StringBuilder sb = new StringBuilder();
                int r;
                while ((r = in.read(buf)) != -1) {
                    sb.append(new String(buf, 0, r, StandardCharsets.UTF_8));
                }
                res.body = sb.toString();
            }
        } else {
            res.body = "";
        }
        return res;
    }

    private void postJson(String urlStr, String json) throws Exception {
        HttpResult res = postJsonWithBody(urlStr, json);
        if (res.code == 403) {
            throw new Exception("Invalid 4-digit pairing code. Please verify the code shown on the receiving device.");
        }
        if (res.code < 200 || res.code >= 300) {
            throw new Exception("HTTP request failed with status: " + res.code);
        }
    }
}
