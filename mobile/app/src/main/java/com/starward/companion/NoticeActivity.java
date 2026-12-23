package com.starward.companion;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

// 应用内公告弹窗：独立 Activity 加载官方公告页，与电脑端 GameNoticeWindow 同源，
// 不跳系统浏览器、不占用主界面 WebView，公告与全文都在本窗口内打开。
public class NoticeActivity extends Activity {

    public static final String EXTRA_URL = "noticeUrl";
    private static final String PC_USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.6422.112 Safari/537.36";

    // 与电脑端 GameNoticeWindow.CoreWebView2_DOMContentLoaded 注入的脚本一致
    private static final String NOTICE_BRIDGE_SCRIPT = """
        document.onkeydown=(e)=>{if(e.key==='Escape')NoticeBridge.close();};
        window.miHoYoGameJSSDK=window.miHoYoGameJSSDK||{};
        miHoYoGameJSSDK.closeWebview=()=>NoticeBridge.close();
        miHoYoGameJSSDK.openInBrowser=(u)=>NoticeBridge.openInApp(u);
        miHoYoGameJSSDK.openInWebview=(u)=>NoticeBridge.openInApp(u);
        function RemoveBg(){let n=0;(function f(){let root=document.getElementById("root");if(root===null){if(n++<40)window.setTimeout(f,100);return;}root.style.background="transparent";let home=document.getElementsByClassName("home");let mask=document.getElementsByClassName("home__mask");if(mask.length>0){mask[0].remove();}else if(home.length>0){home[0].style.background="transparent";}else if(n++<40){window.setTimeout(f,100);}})();}
        function modifyAllFontFaces(){for(let sheet of document.styleSheets){try{for(let i=sheet.cssRules.length-1;i>=0;i--){const rule=sheet.cssRules[i];if(rule instanceof CSSFontFaceRule){if(rule.style.fontFamily.includes("bh3")){let src=rule.style.getPropertyValue("src").replace("http://127.0.0.1:1221/font","https://webstatic.mihoyo.com/bh3/upload/announcement/font");rule.style.setProperty("src",src);}else if(rule.style.fontFamily.includes("ys")){let src=rule.style.getPropertyValue("src").replace("http://127.0.0.1:1221/font","https://sdk.mihoyo.com/hk4e/fonts");rule.style.setProperty("src",src);}else if(rule.style.fontFamily.includes("rpg")){let src=rule.style.getPropertyValue("src").replace("http://127.0.0.1:1221/font","https://sdk.mihoyo.com/hkrpg/fonts");rule.style.setProperty("src",src);}else if(rule.style.fontFamily.includes("hyg")){let src=rule.style.getPropertyValue("src").replace("http://127.0.0.1:1221/font","https://sdk.mihoyo.com/hyg/fonts");rule.style.setProperty("src",src);}}}}catch(e){}}}
        function StopAnim(){let st=document.createElement("style");st.textContent="*,*::before,*::after{animation:none!important;transition:none!important;}";(document.head||document.documentElement).appendChild(st);}
        RemoveBg();modifyAllFontFaces();StopAnim();
        """;

    private WebView webView;
    private ViewGroup webHost;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private boolean closing;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().setStatusBarColor(0x99000000);
        getWindow().setNavigationBarColor(0x99000000);

        float d = getResources().getDisplayMetrics().density;
        int dp = Math.round(d);

        // 半透明遮罩，点击官方公告卡片外关闭；不再套自造深色圆角框、也不加自造标题栏，
        // 直接呈现官方公告页原本的样子（官方卡片自带标题栏和 × 关闭）
        FrameLayout layer = new FrameLayout(this);
        layer.setBackgroundColor(0x77000000);
        layer.setOnClickListener(v -> finishWithCleanup());

        int cardW = Math.max(1, getResources().getDisplayMetrics().widthPixels);
        int webH = Math.max(1, Math.round(cardW * 0.57f));
        webHost = new FrameLayout(this);
        FrameLayout.LayoutParams hostLp = new FrameLayout.LayoutParams(cardW, webH);
        hostLp.gravity = Gravity.CENTER;
        webHost.setLayoutParams(hostLp);
        webHost.setOnClickListener(v -> {});
        layer.addView(webHost);
        setContentView(layer);

        String url = getIntent().getStringExtra(EXTRA_URL);
        if (url == null || url.isEmpty()) {
            finishWithCleanup();
            return;
        }
        try {
            createNoticeWebView(url);
        } catch (Throwable t) {
            TextView err = new TextView(this);
            err.setText("公告加载失败：" + t.getMessage());
            err.setTextColor(Color.WHITE);
            err.setTextSize(14);
            err.setPadding(24 * dp, 24 * dp, 24 * dp, 24 * dp);
            webHost.addView(err, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        }
    }

    private int systemDimenPx(String name) {
        int id = getResources().getIdentifier(name, "dimen", "android");
        return id > 0 ? getResources().getDimensionPixelSize(id) : 0;
    }

    @SuppressLint({"SetJavaScriptEnabled", "JavascriptInterface"})
    private void createNoticeWebView(String url) {
        webView = new WebView(this);
        webView.setBackgroundColor(Color.TRANSPARENT);
        webView.setOverScrollMode(View.OVER_SCROLL_NEVER);
        WebSettings s = webView.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setDatabaseEnabled(true);
        s.setJavaScriptCanOpenWindowsAutomatically(false);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        // 官方按横版设计的公告字较小，允许双指放大阅读
        s.setSupportZoom(true);
        s.setBuiltInZoomControls(false);
        s.setDisplayZoomControls(false);
        // 与电脑端一致的桌面 UA，让公告页按官方 PC 版渲染，注入脚本才能匹配到对应 DOM
        s.setUserAgentString(PC_USER_AGENT);
        webView.addJavascriptInterface(new NoticeBridge(), "NoticeBridge");
        webView.setWebChromeClient(new WebChromeClient() {
            @Override public boolean onJsAlert(WebView v, String url, String msg, android.webkit.JsResult r) { r.cancel(); return true; }
            @Override public boolean onJsConfirm(WebView v, String url, String msg, android.webkit.JsResult r) { r.cancel(); return true; }
            @Override public boolean onJsPrompt(WebView v, String url, String msg, String def, android.webkit.JsPromptResult r) { r.cancel(); return true; }
        });
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                String target = request.getUrl().toString();
                if (!request.isForMainFrame()) return false;
                // 公告与全文链接都在本窗口内打开，不跳外部浏览器
                if (target.startsWith("http://") || target.startsWith("https://")) {
                    return false;
                }
                try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(target))); }
                catch (Exception ignored) {}
                return true;
            }

            @Override
            public void onPageStarted(WebView view, String pageUrl, android.graphics.Bitmap favicon) {
                if (!closing) {
                    view.evaluateJavascript(
                        "try{var s=document.createElement('style');s.textContent='*,*::before,*::after{animation:none!important;transition:none!important}';" +
                        "(document.head||document.documentElement).appendChild(s);}catch(e){}", null);
                }
            }

            @Override
            public void onPageFinished(WebView view, String pageUrl) {
                if (!closing && !"about:blank".equals(pageUrl)) {
                    view.evaluateJavascript(NOTICE_BRIDGE_SCRIPT, null);
                }
            }
        });
        webHost.addView(webView, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        webView.loadUrl(url);
    }

    private class NoticeBridge {
        @JavascriptInterface
        public void close() { mainHandler.post(NoticeActivity.this::finishWithCleanup); }

        @JavascriptInterface
        public void openInApp(String target) {
            mainHandler.post(() -> {
                if (target != null && target.startsWith("http") && webView != null) {
                    webView.loadUrl(target);
                }
            });
        }
    }

    private void finishWithCleanup() {
        if (closing) return;
        closing = true;
        try {
            if (webView != null) {
                webHost.removeView(webView);
                webView.stopLoading();
                webView.destroy();
                webView = null;
            }
        } catch (Throwable ignored) {}
        mainHandler.postDelayed(() -> {
            finish();
            overridePendingTransition(0, 0);
        }, 60);
    }

    @Override
    public void onBackPressed() {
        if (webView != null && webView.canGoBack()) webView.goBack();
        else finishWithCleanup();
    }

    @Override
    protected void onPause() {
        super.onPause();
        if (webView != null) webView.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (webView != null) webView.onResume();
    }

    @Override
    protected void onDestroy() {
        if (!closing) {
            closing = true;
            try {
                if (webView != null) {
                    webView.stopLoading();
                    webView.destroy();
                    webView = null;
                }
            } catch (Throwable ignored) {}
        }
        super.onDestroy();
    }
}
