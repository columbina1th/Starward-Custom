package com.starward.companion;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.ViewGroup;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;

public class EndfieldLoginActivity extends Activity {

    public static final String EXTRA_TOKEN = "loginToken";
    public static final String EXTRA_ERROR = "loginError";

    private static final String LOGIN_ORIGIN = "https://user.hypergryph.com";
    private static final String PROVIDER_DOMAIN = "hypergryph.com";
    private static final String USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.6422.112 Safari/537.36";

    // 与桌面端 EndfieldLoginDialog 的捕获逻辑一致：抓 /user/auth 响应或轮询账号令牌接口
    private static final String CAPTURE_SCRIPT = """
        (() => {
            if (window.__starwardEndfieldLoginInstalled) return;
            window.__starwardEndfieldLoginInstalled = true;
            const sentTokens = new Map();

            function isAuthUrl(value) {
                try {
                    const url = new URL(value, window.location.href);
                    return url.origin === 'https://as.hypergryph.com' && url.pathname === '/user/auth';
                } catch (_) { return false; }
            }

            function sendToken(token) {
                if (typeof token !== 'string' || token.trim().length === 0) return;
                const now = Date.now();
                if (now - (sentTokens.get(token) ?? 0) < 15000) return;
                sentTokens.set(token, now);
                try { window.StarwardLogin.onToken(token); } catch (_) {}
            }

            const originalOpen = XMLHttpRequest.prototype.open;
            const originalSend = XMLHttpRequest.prototype.send;
            XMLHttpRequest.prototype.open = function(method, url) {
                this.__starwardUrl = String(url || '');
                return originalOpen.apply(this, arguments);
            };
            XMLHttpRequest.prototype.send = function(body) {
                this.addEventListener('load', function() {
                    try {
                        if (isAuthUrl(this.__starwardUrl)) {
                            const result = JSON.parse(this.responseText);
                            if (result.status === 0 && result.data && result.data.token) sendToken(result.data.token);
                        }
                    } catch (_) {}
                });
                return originalSend.apply(this, arguments);
            };

            const originalFetch = window.fetch.bind(window);
            window.fetch = async function(...args) {
                const response = await originalFetch(...args);
                try {
                    if (isAuthUrl(response.url)) {
                        response.clone().json().then(result => {
                            if (result.status === 0 && result.data && result.data.token) sendToken(result.data.token);
                        }).catch(() => {});
                    }
                } catch (_) {}
                return response;
            };

            window.setInterval(() => {
                originalFetch('https://web-api.hypergryph.com/account/info/hg', {
                    method: 'GET',
                    credentials: 'include'
                }).then(response => response.json()).then(result => {
                    if (result.code === 0 && result.data && result.data.content) sendToken(result.data.content);
                }).catch(() => {});
            }, 1500);
        })();
        """;

    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private WebView webView;
    private ProgressBar progress;
    private boolean finished;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().setStatusBarColor(Color.parseColor("#121826"));
        getWindow().setNavigationBarColor(Color.parseColor("#121826"));
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#121826"));

        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setPadding(16, 12, 12, 12);
        bar.setBackgroundColor(Color.parseColor("#1B2436"));
        TextView label = new TextView(this);
        label.setText("登录鹰角账号（仅本机保存凭据）");
        label.setTextColor(Color.parseColor("#E8EEF8"));
        label.setTextSize(13);
        label.setLayoutParams(new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        Button cancel = new Button(this);
        cancel.setText("取消");
        cancel.setTextSize(12);
        cancel.setOnClickListener(v -> finish());
        bar.addView(label);
        bar.addView(cancel);
        root.addView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progress.setMax(100);
        root.addView(progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 6));

        webView = new WebView(this);
        root.addView(webView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);
        initWebView();
    }

    @SuppressLint({"SetJavaScriptEnabled", "JavascriptInterface"})
    private void initWebView() {
        WebSettings settings = webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setUserAgentString(USER_AGENT);
        webView.addJavascriptInterface(new LoginBridge(), "StarwardLogin");
        webView.setWebChromeClient(new WebChromeClient() {
            @Override
            public void onProgressChanged(WebView view, int newProgress) {
                progress.setProgress(newProgress);
            }
        });
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, String url) {
                return !isAllowed(url);
            }

            @Override
            public void onPageStarted(WebView view, String url, android.graphics.Bitmap favicon) {
                view.evaluateJavascript(CAPTURE_SCRIPT, null);
            }

            @Override
            public void onPageFinished(WebView view, String url) {
                view.evaluateJavascript(CAPTURE_SCRIPT, null);
            }
        });
        webView.loadUrl(LOGIN_ORIGIN);
        mainHandler.postDelayed(this::injectPeriodically, 1500);
    }

    private void injectPeriodically() {
        if (finished) return;
        try {
            webView.evaluateJavascript(CAPTURE_SCRIPT, null);
        } catch (Exception ignored) {}
        mainHandler.postDelayed(this::injectPeriodically, 2000);
    }

    private static boolean isAllowed(String url) {
        if (url == null) return false;
        try {
            android.net.Uri uri = android.net.Uri.parse(url);
            if (!"https".equalsIgnoreCase(uri.getScheme())) return false;
            String host = uri.getHost();
            if (host == null) return false;
            host = host.toLowerCase(java.util.Locale.ROOT);
            return host.equals(PROVIDER_DOMAIN) || host.endsWith("." + PROVIDER_DOMAIN);
        } catch (Exception e) {
            return false;
        }
    }

    private class LoginBridge {
        @JavascriptInterface
        public void onToken(String token) {
            if (finished || token == null || token.trim().isEmpty()) return;
            String value = token.trim();
            mainHandler.post(() -> {
                if (finished) return;
                finished = true;
                Intent data = new Intent();
                data.putExtra(EXTRA_TOKEN, value);
                setResult(RESULT_OK, data);
                finish();
            });
        }
    }

    @Override
    public void onBackPressed() {
        if (webView != null && webView.canGoBack()) webView.goBack();
        else super.onBackPressed();
    }

    @Override
    protected void onDestroy() {
        finished = true;
        try {
            if (webView != null) webView.destroy();
        } catch (Exception ignored) {}
        super.onDestroy();
    }
}
