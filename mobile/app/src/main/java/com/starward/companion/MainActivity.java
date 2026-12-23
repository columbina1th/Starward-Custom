package com.starward.companion;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.graphics.drawable.ColorDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.util.Base64;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsetsController;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.webkit.ConsoleMessage;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import javax.crypto.Cipher;
import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.PBEKeySpec;
import javax.crypto.spec.SecretKeySpec;

public class MainActivity extends Activity {

    private WebView webView;
    private ViewGroup rootView;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final ExecutorService executor = Executors.newFixedThreadPool(4);
    private File prefsFile;
    private File dataFile;
    private File authFile;
    private File crashFile;
    private String pendingBgKey = "";
    private static final int REQ_APP_LIST_PERM = 1004;
    private AlertDialog appListDialog;
    private boolean appListDialogShown;
    private boolean appListDeclined;
    private boolean resumedOnce;

    // 国服官服优先，其后是常见渠道服；与手机端 GAMES 中的 packages 顺序保持一致
    private static final Map<String, String[]> GAME_PACKAGES = new HashMap<>();
    static {
        GAME_PACKAGES.put("hk4e", new String[]{
                "com.miHoYo.Yuanshen", "com.miHoYo.GenshinImpact",
                "com.miHoYo.ys.bilibili", "com.miHoYo.ys.mi", "com.miHoYo.ys.huawei",
                "com.miHoYo.ys.oppo", "com.miHoYo.ys.vivo", "com.miHoYo.ys.xiaomi"});
        GAME_PACKAGES.put("hkrpg", new String[]{
                "com.miHoYo.hkrpg", "com.miHoYo.hkrpg.bilibili",
                "com.miHoYo.hkrpg.mi", "com.miHoYo.hkrpg.huawei", "com.miHoYo.hkrpg.oppo"});
        GAME_PACKAGES.put("nap", new String[]{
                "com.miHoYo.Nap", "com.mihoyo.nap.bilibili", "com.miHoYo.Nap.mi"});
        GAME_PACKAGES.put("endfield", new String[]{
                "com.hypergryph.endfield", "com.hypergryph.endfield.bilibili"});
    }

    private int systemDimenPx(String name) {
        int id = getResources().getIdentifier(name, "dimen", "android");
        return id > 0 ? getResources().getDimensionPixelSize(id) : 0;
    }

    // WebView 铺满整屏（含状态栏与手势条区域），系统栏与窗口背景透明，
    // 让网页底层的模糊背景自然延伸到最上最下；真实系统栏高度经 NativeBridge 交给页面做内容留白。
    private float safeTopDp = 0f;
    private float safeBottomDp = 0f;

    private ViewGroup buildRoot() {
        getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        getWindow().setStatusBarColor(Color.TRANSPARENT);
        getWindow().setNavigationBarColor(Color.TRANSPARENT);
        getWindow().getDecorView().setSystemUiVisibility(0);
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
            getWindow().getInsetsController().setSystemBarsAppearance(
                    0, WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS);
        } else {
            getWindow().getDecorView().setSystemUiVisibility(
                    View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                            | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
        }
        float d = getResources().getDisplayMetrics().density;
        int top = Math.min(Math.max(systemDimenPx("status_bar_height"), (int) (20 * d)), (int) (36 * d));
        int bottom = Math.min(Math.max(systemDimenPx("navigation_bar_height"), (int) (16 * d)), (int) (48 * d));
        safeTopDp = top / d;
        safeBottomDp = bottom / d;
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.TRANSPARENT);
        root.addView(webView, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        return root;
    }

    // 公告正文、活动链接与游戏官网统一交给系统浏览器，独立渲染，不占用启动器主 WebView
    private void openUrl(String url) {
        mainHandler.post(() -> {
            try {
                startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url)));
            } catch (Throwable t) {
                appendLog("openUrl: " + t.getMessage());
            }
        });
    }

    // 官方公告页在应用内弹窗打开，不跳系统浏览器、不占用主界面 WebView
    private void openNotice(String url) {
        mainHandler.post(() -> {
            try {
                Intent i = new Intent(this, NoticeActivity.class);
                i.putExtra(NoticeActivity.EXTRA_URL, url);
                startActivity(i);
                overridePendingTransition(0, 0);
            } catch (Throwable t) {
                appendLog("openNotice: " + t.getMessage());
                openUrl(url);
            }
        });
    }

    private File customBgFile(String key) {
        return new File(getFilesDir(), "custom_bg_" + key + ".jpg");
    }

    // 判断系统是否真的放开了整机应用列表：
    // 国内 ROM 会把「读取应用列表」做成独立隐私开关，即便声明 QUERY_ALL_PACKAGES，
    // 未开启时 getInstalledPackages 也只返回自身与系统应用，因此一并核查可见的第三方应用数
    private boolean hasAppListAccess() {
        try {
            if (checkSelfPermission(Manifest.permission.QUERY_ALL_PACKAGES) != PackageManager.PERMISSION_GRANTED) {
                return false;
            }
            PackageManager pm = getPackageManager();
            List<PackageInfo> pkgs = pm.getInstalledPackages(0);
            int thirdParty = 0;
            for (PackageInfo pi : pkgs) {
                if (pi == null || pi.packageName == null || pi.applicationInfo == null) continue;
                if (pi.packageName.equals(getPackageName())) continue;
                if ((pi.applicationInfo.flags & ApplicationInfo.FLAG_SYSTEM) == 0) thirdParty++;
            }
            return thirdParty > 0 || pkgs.size() >= 30;
        } catch (Throwable t) {
            appendLog("hasAppListAccess: " + t.getMessage());
            return false;
        }
    }

    private void notifyAppListChanged() {
        mainHandler.post(() -> {
            if (webView != null) {
                webView.evaluateJavascript("window.__appListChanged && window.__appListChanged();", null);
            }
        });
    }

    // 启动时静默刷新应用列表，不自动弹权限申请框：
    // AndroidManifest 的 <queries> 已声明四个游戏的全部官服/渠道服包名，
    // installedGamesJson 用 getPackageInfo 精确查询即可可靠判断安装状态，无需整机权限；
    // 整机应用列表权限（用于启动设置里挑选任意应用）只在用户手动点权限入口时才申请
    private void ensureAppListPermission() {
        notifyAppListChanged();
    }

    private void showAppListPermissionDialog() {
        if (isFinishing() || appListDialogShown || appListDeclined) return;
        appListDialogShown = true;
        getSharedPreferences("starward_app_perms", MODE_PRIVATE)
                .edit().putBoolean("app_list_perm_asked", true).apply();
        try {
            appListDialog = new AlertDialog.Builder(this)
                    .setTitle("申请读取应用列表权限")
                    .setMessage("Starward 需要读取本机应用列表，用于自动检测是否已安装原神、崩坏：星穹铁道、绝区零、明日方舟：终末地，并支持一键启动游戏。不会读取应用数据，也不会上传应用清单。")
                    .setPositiveButton("允许", (d, w) -> {
                        appListDeclined = false;
                        grantAppListAccess();
                    })
                    .setNegativeButton("暂不允许", (d, w) -> appListDeclined = true)
                    .setOnDismissListener(d -> appListDialogShown = false)
                    .show();
        } catch (Throwable t) {
            appListDialogShown = false;
            appendLog("showAppListPermissionDialog: " + t.getMessage());
        }
    }

    // 用户点了「允许」：优先走系统授权，系统不弹框的机型直接引导到「读取应用列表」开关
    private void grantAppListAccess() {
        if (hasAppListAccess()) {
            notifyAppListChanged();
            return;
        }
        if (checkSelfPermission(Manifest.permission.QUERY_ALL_PACKAGES) != PackageManager.PERMISSION_GRANTED) {
            try {
                requestPermissions(new String[]{Manifest.permission.QUERY_ALL_PACKAGES}, REQ_APP_LIST_PERM);
                return;
            } catch (Throwable t) {
                appendLog("requestAppListPerm: " + t.getMessage());
            }
        }
        openAppListSettings();
    }

    private void openAppListSettings() {
        try {
            Intent mi = new Intent("miui.intent.action.APP_PERM_EDITOR");
            mi.setClassName("com.miui.securitycenter", "com.miui.permcenter.permissions.PermissionsEditorActivity");
            mi.putExtra("extra_pkgname", getPackageName());
            mi.putExtra("extra_perm_key", "app_list");
            startActivity(mi);
            return;
        } catch (Throwable ignored) {}
        try {
            Intent mi = new Intent("miui.intent.action.APP_PERM_EDITOR");
            mi.putExtra("extra_pkgname", getPackageName());
            startActivity(mi);
            return;
        } catch (Throwable ignored) {}
        try {
            Intent i = new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName()));
            i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(i);
        } catch (Throwable t) {
            appendLog("openAppListSettings: " + t.getMessage());
        }
    }

    // 读取本机已安装应用，按官服优先顺序返回四个游戏的候选与安装状态
    private String installedGamesJson() {
        try {
            PackageManager pm = getPackageManager();
            Map<String, PackageInfo> installed = new HashMap<>();
            for (PackageInfo pi : pm.getInstalledPackages(0)) {
                if (pi != null && pi.packageName != null) installed.put(pi.packageName, pi);
            }
            JSONObject out = new JSONObject();
            for (Map.Entry<String, String[]> entry : GAME_PACKAGES.entrySet()) {
                JSONObject item = new JSONObject();
                List<JSONObject> cands = new ArrayList<>();
                for (String pkg : entry.getValue()) {
                    PackageInfo pi = installed.get(pkg);
                    // Android 11+ 对 Manifest <queries> 中声明的包名允许精确查询，作为整机列表被过滤时的兜底
                    if (pi == null) {
                        try { pi = pm.getPackageInfo(pkg, 0); } catch (Throwable ignored) {}
                    }
                    if (pi == null) continue;
                    JSONObject c = new JSONObject();
                    c.put("packageName", pkg);
                    c.put("versionName", pi.versionName == null ? "" : pi.versionName);
                    CharSequence label = pi.applicationInfo == null ? null : pi.applicationInfo.loadLabel(pm);
                    c.put("appName", label == null ? pkg : label.toString());
                    cands.add(c);
                }
                item.put("installed", !cands.isEmpty());
                item.put("candidates", new org.json.JSONArray(cands));
                if (!cands.isEmpty()) {
                    JSONObject best = cands.get(0);
                    item.put("packageName", best.getString("packageName"));
                    item.put("versionName", best.getString("versionName"));
                    item.put("appName", best.getString("appName"));
                }
                out.put(entry.getKey(), item);
            }
            return out.toString();
        } catch (Throwable t) {
            appendLog("installedGames: " + t.getMessage());
            return "{}";
        }
    }

    // 供启动设置里手动挑选启动包名：列出所有带桌面图标的第三方应用
    private String allInstalledAppsJson() {
        try {
            PackageManager pm = getPackageManager();
            org.json.JSONArray arr = new org.json.JSONArray();
            for (PackageInfo pi : pm.getInstalledPackages(0)) {
                if (pi == null || pi.packageName == null) continue;
                if (pi.applicationInfo == null) continue;
                if ((pi.applicationInfo.flags & ApplicationInfo.FLAG_SYSTEM) != 0) continue;
                if (pm.getLaunchIntentForPackage(pi.packageName) == null) continue;
                JSONObject c = new JSONObject();
                c.put("packageName", pi.packageName);
                c.put("versionName", pi.versionName == null ? "" : pi.versionName);
                CharSequence label = pi.applicationInfo.loadLabel(pm);
                c.put("appName", label == null ? pi.packageName : label.toString());
                arr.put(c);
            }
            return arr.toString();
        } catch (Throwable t) {
            appendLog("allInstalledApps: " + t.getMessage());
            return "[]";
        }
    }

    private void launchApp(String pkg) {
        mainHandler.post(() -> {
            try {
                Intent intent = getPackageManager().getLaunchIntentForPackage(pkg);
                if (intent == null) {
                    webView.evaluateJavascript("window.__launchError && window.__launchError('找不到可启动的游戏应用');", null);
                    return;
                }
                intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                startActivity(intent);
            } catch (Throwable t) {
                appendLog("launchApp: " + t.getMessage());
                webView.evaluateJavascript("window.__launchError && window.__launchError(" + JSONObject.quote("无法启动游戏：" + t.getMessage()) + ");", null);
            }
        });
    }

    private String customBgDataUrl(String key) {
        try {
            File f = customBgFile(key);
            if (!f.exists()) return "";
            byte[] bytes = readAll(new java.io.FileInputStream(f));
            return "data:image/jpeg;base64," + Base64.encodeToString(bytes, Base64.NO_WRAP);
        } catch (Throwable t) {
            return "";
        }
    }

    private void pickBackground(String key) {
        pendingBgKey = key == null ? "" : key;
        mainHandler.post(() -> {
            try {
                Intent intent = new Intent(Intent.ACTION_GET_CONTENT);
                intent.setType("image/*");
                intent.addCategory(Intent.CATEGORY_OPENABLE);
                intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                startActivityForResult(Intent.createChooser(intent, "选择启动界面背景"), 1004);
            } catch (Throwable t) {
                appendLog("pickBackground: " + t.getMessage());
            }
        });
    }

    private void savePickedBackground(Uri uri) {
        String key = pendingBgKey;
        pendingBgKey = "";
        if (key == null || key.isEmpty()) return;
        try {
            BitmapFactory.Options opt = new BitmapFactory.Options();
            opt.inJustDecodeBounds = true;
            try (InputStream in = getContentResolver().openInputStream(uri)) {
                BitmapFactory.decodeStream(in, null, opt);
            }
            int maxSide = 1080;
            int scale = 1;
            while (opt.outWidth / scale > maxSide || opt.outHeight / scale > maxSide) scale *= 2;
            opt.inJustDecodeBounds = false;
            opt.inSampleSize = scale;
            Bitmap src;
            try (InputStream in = getContentResolver().openInputStream(uri)) {
                src = BitmapFactory.decodeStream(in, null, opt);
            }
            if (src == null) throw new Exception("无法读取图片");
            float ratio = Math.min(1f, (float) maxSide / Math.max(src.getWidth(), src.getHeight()));
            Bitmap bmp = ratio < 1f ? Bitmap.createScaledBitmap(src, Math.max(1, Math.round(src.getWidth() * ratio)), Math.max(1, Math.round(src.getHeight() * ratio)), true) : src;
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            bmp.compress(Bitmap.CompressFormat.JPEG, 82, bos);
            byte[] bytes = bos.toByteArray();
            try (OutputStream out = new java.io.FileOutputStream(customBgFile(key), false)) {
                out.write(bytes);
            }
            String dataUrl = "data:image/jpeg;base64," + Base64.encodeToString(bytes, Base64.NO_WRAP);
            webView.evaluateJavascript("window.__bgPicked && window.__bgPicked(" + JSONObject.quote(key) + ", " + JSONObject.quote(dataUrl) + ");", null);
        } catch (Throwable t) {
            appendLog("savePickedBackground: " + t.getMessage());
            webView.evaluateJavascript("window.__bgPicked && window.__bgPicked(" + JSONObject.quote(key) + ", null);", null);
        }
    }

    @Override
    protected void onPause() {
        super.onPause();
        // 切到后台/被杀前再兜底保存一次当前界面状态
        if (webView != null) webView.evaluateJavascript("window.__saveUiState && window.__saveUiState();", null);
        if (webView != null) webView.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (webView != null) webView.onResume();
        if (resumedOnce) {
            // 从系统设置返回时自动重新扫描应用列表，不重复弹申请框
            notifyAppListChanged();
        }
        resumedOnce = true;
    }

    @Override
    protected void onDestroy() {
        if (webView != null) {
            try { webView.stopLoading(); webView.destroy(); } catch (Throwable ignored) {}
        }
        super.onDestroy();
    }

    @SuppressLint({"SetJavaScriptEnabled", "JavascriptInterface"})
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        prefsFile = new File(getFilesDir(), "prefs.json");
        dataFile = new File(getFilesDir(), "data.json");
        authFile = new File(getFilesDir(), "auth.json");
        crashFile = new File(getFilesDir(), "last_crash.txt");
        installCrashHandler();
        try {
            webView = new WebView(this);
            webView.setOverScrollMode(View.OVER_SCROLL_NEVER);
            rootView = buildRoot();
            setContentView(rootView);
            WebSettings settings = webView.getSettings();
            settings.setJavaScriptEnabled(true);
            settings.setDomStorageEnabled(true);
            settings.setAllowFileAccess(true);
            settings.setAllowContentAccess(true);
            settings.setAllowFileAccessFromFileURLs(true);
            settings.setAllowUniversalAccessFromFileURLs(true);
            settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
            settings.setUserAgentString(settings.getUserAgentString() + " StarwardCompanion/1.1");

            webView.setWebViewClient(new WebViewClient() {
                @Override
                public boolean shouldOverrideUrlLoading(WebView view, String url) {
                    return url != null && (url.startsWith("http://") || url.startsWith("https://"));
                }

                @Override
                public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                    appendLog("WEB_ERROR: " + error.getDescription() + " @ " + request.getUrl());
                }
            });
            webView.setWebChromeClient(new WebChromeClient() {
                @Override
                public boolean onConsoleMessage(ConsoleMessage msg) {
                    appendLog("JS: " + msg.message() + " (" + msg.lineNumber() + ")");
                    return true;
                }
            });
            webView.addJavascriptInterface(new Bridge(), "NativeBridge");
            webView.loadUrl("file:///android_asset/index.html");
            showPreviousCrashIfAny();
        } catch (Throwable t) {
            String text = describe(t);
            saveCrash(text);
            showFatal(text);
        }
    }

    private void installCrashHandler() {
        final Thread.UncaughtExceptionHandler prev = Thread.getDefaultUncaughtExceptionHandler();
        Thread.setDefaultUncaughtExceptionHandler((thread, throwable) -> {
            saveCrash("Thread: " + thread.getName() + "\n" + describe(throwable));
            if (prev != null) prev.uncaughtException(thread, throwable);
        });
    }

    private static byte[] readAll(java.io.InputStream in) throws Exception {
        try (java.io.InputStream s = in) {
            java.io.ByteArrayOutputStream bos = new java.io.ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = s.read(buf)) >= 0) bos.write(buf, 0, n);
            return bos.toByteArray();
        }
    }

    private static String readText(File f) throws Exception {
        return new String(readAll(new java.io.FileInputStream(f)), StandardCharsets.UTF_8);
    }

    private static void writeText(File f, String s) throws Exception {
        File parent = f.getParentFile();
        if (parent != null) parent.mkdirs();
        try (java.io.OutputStream out = new java.io.FileOutputStream(f, false)) {
            out.write(s.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static void appendText(File f, String s) throws Exception {
        File parent = f.getParentFile();
        if (parent != null) parent.mkdirs();
        try (java.io.OutputStream out = new java.io.FileOutputStream(f, true)) {
            out.write(s.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static String describe(Throwable t) {
        StringBuilder sb = new StringBuilder();
        Throwable cur = t;
        while (cur != null) {
            sb.append(cur.toString()).append('\n');
            StackTraceElement[] st = cur.getStackTrace();
            for (int i = 0; i < Math.min(st.length, 18); i++) {
                sb.append("  at ").append(st[i]).append('\n');
            }
            cur = cur.getCause();
            if (cur != null) sb.append("Caused by: ");
        }
        return sb.toString();
    }

    private void saveCrash(String text) {
        try {
            writeText(crashFile, text);
            File dir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
            if (dir.exists() || dir.mkdirs()) {
                writeText(new File(dir, "starward_crash.txt"), text);
            }
        } catch (Exception ignored) {}
    }

    private void appendLog(String line) {
        Log.d("StarwardCompanion", line);
        try {
            appendText(new File(getFilesDir(), "app.log"), line + "\n");
        } catch (Exception ignored) {}
    }

    private void showPreviousCrashIfAny() {
        if (!crashFile.exists()) return;
        String text;
        try { text = readText(crashFile); }
        catch (Exception e) { return; }
        if (text == null || text.trim().isEmpty()) return;
        crashFile.delete();
        showFatal("上次启动异常（已自动恢复）：\n\n" + text.substring(0, Math.min(text.length(), 4000)));
    }

    private void showFatal(String text) {
        ScrollView scroll = new ScrollView(this);
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setGravity(Gravity.TOP);
        box.setPadding(32, 32, 32, 32);
        TextView tv = new TextView(this);
        tv.setText(text);
        tv.setTextSize(12);
        tv.setTextColor(0xFFE8EEF8);
        Button btn = new Button(this);
        btn.setText("继续启动");
        btn.setOnClickListener(v -> setContentView(rootView != null ? rootView : webView));
        box.addView(tv);
        box.addView(btn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        scroll.addView(box);
        scroll.setBackgroundColor(0xFF121826);
        setContentView(scroll);
    }

    @Override
    public void onBackPressed() {
        if (webView != null && webView.canGoBack()) webView.goBack();
        else super.onBackPressed();
    }

    private void callback(int id, JSONObject result) {
        // 必须把 JSON 作为 JS 对象字面量注入，不能加引号变成字符串，否则 res.status / res.body 全为 undefined
        String literal = result.toString().replace("\u2028", "\\u2028").replace("\u2029", "\\u2029");
        mainHandler.post(() -> webView.evaluateJavascript(
                "window.__bridgeCallback && window.__bridgeCallback(" + id + ", " + literal + ");", null));
    }

    private void callbackError(int id, Exception e) {
        try {
            callback(id, new JSONObject().put("ok", false).put("error", String.valueOf(e.getMessage())));
        } catch (Exception ignored) {}
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == 1004) {
            if (resultCode == RESULT_OK && data != null && data.getData() != null) {
                savePickedBackground(data.getData());
            } else {
                String key = pendingBgKey;
                pendingBgKey = "";
                if (!key.isEmpty()) webView.evaluateJavascript("window.__bgPicked && window.__bgPicked(" + JSONObject.quote(key) + ", null);", null);
            }
            return;
        }
        if (requestCode == 1003) {
            if (resultCode == RESULT_OK && data != null) {
                String token = data.getStringExtra(EndfieldLoginActivity.EXTRA_TOKEN);
                if (token != null) {
                    webView.evaluateJavascript("window.__endfieldLoginCallback && window.__endfieldLoginCallback(" + JSONObject.quote(token) + ");", null);
                    return;
                }
            }
            String err = data == null ? "" : data.getStringExtra(EndfieldLoginActivity.EXTRA_ERROR);
            webView.evaluateJavascript("window.__endfieldLoginCallback && window.__endfieldLoginCallback(null, "
                    + JSONObject.quote(err == null || err.isEmpty() ? "已取消登录" : err) + ");", null);
            return;
        }
        if (requestCode != 1002) return;
        if (resultCode == RESULT_OK && data != null) {
            String text = data.getStringExtra(ScannerActivity.EXTRA_RESULT);
            if (text != null) {
                webView.evaluateJavascript("window.__scanCallback && window.__scanCallback(" + JSONObject.quote(text) + ");", null);
                return;
            }
        }
        String err = data == null ? "" : data.getStringExtra(ScannerActivity.EXTRA_ERROR);
        if (err != null && !err.isEmpty()) {
            webView.evaluateJavascript("window.__scanError && window.__scanError(" + JSONObject.quote(err) + ");", null);
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == REQ_APP_LIST_PERM) {
            if (hasAppListAccess()) notifyAppListChanged();
            else openAppListSettings();
            return;
        }
        if (requestCode != 1001) return;
        if (grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED) {
            startActivityForResult(new Intent(this, ScannerActivity.class), 1002);
        } else {
            webView.evaluateJavascript("window.__scanError && window.__scanError('需要相机权限才能扫码');", null);
        }
    }

    private static byte[] deriveKey(String code) throws Exception {
        String normalized = code.trim().toUpperCase(Locale.ROOT);
        byte[] salt = "starward-mobile-sync-v1".getBytes(StandardCharsets.UTF_8);
        PBEKeySpec spec = new PBEKeySpec(normalized.toCharArray(), salt, 100_000, 256);
        try {
            return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).getEncoded();
        } finally {
            spec.clearPassword();
        }
    }

    private static String aesEncrypt(byte[] key, byte[] plain) throws Exception {
        byte[] iv = new byte[12];
        new SecureRandom().nextBytes(iv);
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, iv));
        byte[] ct = cipher.doFinal(plain);
        byte[] out = new byte[iv.length + ct.length];
        System.arraycopy(iv, 0, out, 0, iv.length);
        System.arraycopy(ct, 0, out, iv.length, ct.length);
        return Base64.encodeToString(out, Base64.NO_WRAP);
    }

    private static String aesDecrypt(byte[] key, String blob) throws Exception {
        byte[] data = Base64.decode(blob, Base64.NO_WRAP);
        byte[] iv = new byte[12];
        System.arraycopy(data, 0, iv, 0, 12);
        byte[] ct = new byte[data.length - 12];
        System.arraycopy(data, 12, ct, 0, ct.length);
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, iv));
        return new String(cipher.doFinal(ct), StandardCharsets.UTF_8);
    }

    private class Bridge {

        @JavascriptInterface
        public void openNotice(String url) { MainActivity.this.openNotice(url); }

        @JavascriptInterface
        public void openUrl(String url) { MainActivity.this.openUrl(url); }

        @JavascriptInterface
        public String installedGames() { return MainActivity.this.installedGamesJson(); }

        @JavascriptInterface
        public String allInstalledApps() { return MainActivity.this.allInstalledAppsJson(); }

        @JavascriptInterface
        public boolean hasAppListPermission() { return MainActivity.this.hasAppListAccess(); }

        @JavascriptInterface
        public void autoRequestAppListPermission() {
            MainActivity.this.ensureAppListPermission();
        }

        @JavascriptInterface
        public void requestAppListPermission() {
            appListDeclined = false;
            mainHandler.post(MainActivity.this::showAppListPermissionDialog);
        }

        @JavascriptInterface
        public boolean isInstalled(String pkg) {
            try { return getPackageManager().getLaunchIntentForPackage(pkg) != null; }
            catch (Throwable t) { return false; }
        }

        @JavascriptInterface
        public void launchApp(String pkg) { MainActivity.this.launchApp(pkg); }

        @JavascriptInterface
        public void closeApp() { mainHandler.post(() -> finish()); }

        @JavascriptInterface
        public void pickBackground(String key) { MainActivity.this.pickBackground(key); }

        @JavascriptInterface
        public String customBackground(String key) { return MainActivity.this.customBgDataUrl(key); }

        @JavascriptInterface
        public void deleteCustomBackground(String key) {
            try { customBgFile(key).delete(); }
            catch (Throwable ignored) {}
        }

        @JavascriptInterface
        public String serverUrl() {
            try (InputStream in = getAssets().open("config.json")) {
                return new String(readAll(in), StandardCharsets.UTF_8);
            } catch (Exception e) {
                return "{}";
            }
        }

        @JavascriptInterface
        public double safeTop() {
            return safeTopDp;
        }

        @JavascriptInterface
        public double safeBottom() {
            return safeBottomDp;
        }

        @JavascriptInterface
        public String deviceName() {
            String brand = android.os.Build.BRAND == null ? "Android" : android.os.Build.BRAND;
            String model = android.os.Build.MODEL == null ? "Phone" : android.os.Build.MODEL;
            String s = brand + " " + model;
            return s.substring(0, Math.min(s.length(), 40));
        }

        @JavascriptInterface
        public String loadPrefs() {
            try {
                return prefsFile.exists() ? readText(prefsFile) : "{}";
            } catch (Exception e) {
                return "{}";
            }
        }

        @JavascriptInterface
        public void savePrefs(String json) {
            try { writeText(prefsFile, json); }
            catch (Exception e) { appendLog("savePrefs: " + e.getMessage()); }
        }

        @JavascriptInterface
        public String loadData() {
            try {
                return dataFile.exists() ? readText(dataFile) : "";
            } catch (Exception e) {
                return "";
            }
        }

        @JavascriptInterface
        public void saveData(String json) {
            try { writeText(dataFile, json); }
            catch (Exception e) { appendLog("saveData: " + e.getMessage()); }
        }

        @JavascriptInterface
        public void encrypt(int id, String code, String plain) {
            executor.execute(() -> {
                try {
                    String blob = aesEncrypt(deriveKey(code), plain.getBytes(StandardCharsets.UTF_8));
                    callback(id, new JSONObject().put("ok", true).put("blob", blob));
                } catch (Exception e) {
                    callbackError(id, e);
                }
            });
        }

        @JavascriptInterface
        public void decrypt(int id, String code, String blob) {
            executor.execute(() -> {
                try {
                    String plain = aesDecrypt(deriveKey(code), blob);
                    callback(id, new JSONObject().put("ok", true).put("plain", plain));
                } catch (Exception e) {
                    callbackError(id, e);
                }
            });
        }

        @JavascriptInterface
        public void httpRequest(int id, String url, String method, String headersJson, String body) {
            executor.execute(() -> {
                HttpURLConnection con = null;
                try {
                    con = (HttpURLConnection) new URL(url).openConnection();
                    con.setRequestMethod(method.toUpperCase(Locale.ROOT));
                    con.setConnectTimeout(15_000);
                    con.setReadTimeout(30_000);
                    con.setInstanceFollowRedirects(true);
                    JSONObject headers = new JSONObject(headersJson);
                    Iterator<String> keys = headers.keys();
                    while (keys.hasNext()) {
                        String k = keys.next();
                        con.setRequestProperty(k, headers.getString(k));
                    }
                    String m = method.toUpperCase(Locale.ROOT);
                    if (!body.isEmpty() && !"GET".equals(m) && !"HEAD".equals(m)) {
                        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
                        con.setDoOutput(true);
                        con.setFixedLengthStreamingMode(bytes.length);
                        try (OutputStream out = con.getOutputStream()) { out.write(bytes); }
                    }
                    int status = con.getResponseCode();
                    java.io.InputStream stream = status >= 400 ? con.getErrorStream() : con.getInputStream();
                    String respBody = "";
                    if (stream != null) {
                        respBody = new String(readAll(stream), StandardCharsets.UTF_8);
                    }
                    callback(id, new JSONObject().put("ok", true).put("status", status).put("body", respBody));
                } catch (Exception e) {
                    callbackError(id, e);
                } finally {
                    if (con != null) con.disconnect();
                }
            });
        }

        @JavascriptInterface
        public void startScan() {
            mainHandler.post(() -> {
                if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
                    requestPermissions(new String[]{Manifest.permission.CAMERA}, 1001);
                } else {
                    startActivityForResult(new Intent(MainActivity.this, ScannerActivity.class), 1002);
                }
            });
        }

        @JavascriptInterface
        public void startEndfieldLogin() {
            mainHandler.post(() -> startActivityForResult(new Intent(MainActivity.this, EndfieldLoginActivity.class), 1003));
        }

        @JavascriptInterface
        public String loadAuth() {
            try {
                return authFile.exists() ? readText(authFile) : "{}";
            } catch (Exception e) {
                return "{}";
            }
        }

        @JavascriptInterface
        public void saveAuth(String json) {
            try { writeText(authFile, json); }
            catch (Exception e) { appendLog("saveAuth: " + e.getMessage()); }
        }

        @JavascriptInterface
        public String sha256Hex(String text) {
            try {
                byte[] digest = MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8));
                StringBuilder sb = new StringBuilder(digest.length * 2);
                for (byte b : digest) sb.append(String.format(Locale.ROOT, "%02x", b & 0xff));
                return sb.toString();
            } catch (Exception e) {
                return "";
            }
        }
    }
}
