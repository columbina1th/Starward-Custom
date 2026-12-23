package com.starward.companion;

import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Rect;
import android.hardware.Camera;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.view.Gravity;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.MultiFormatReader;
import com.google.zxing.NotFoundException;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.Result;
import com.google.zxing.common.HybridBinarizer;
import java.util.ArrayList;
import java.util.EnumMap;
import java.util.List;
import java.util.Map;

public class ScannerActivity extends Activity implements SurfaceHolder.Callback, Camera.PreviewCallback {

    public static final String EXTRA_RESULT = "scan_result";
    public static final String EXTRA_ERROR = "scan_error";

    // 按相机预览的真实宽高比等比居中显示，避免把画面拉伸变形
    private static class AspectFrameLayout extends FrameLayout {
        private float aspect = 0;
        AspectFrameLayout(Activity ctx) { super(ctx); }
        void setAspect(float a) {
            if (Math.abs(a - aspect) > 0.0001f) { aspect = a; requestLayout(); }
        }
        @Override
        protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
            int w = MeasureSpec.getSize(widthMeasureSpec);
            int h = MeasureSpec.getSize(heightMeasureSpec);
            if (aspect > 0 && w > 0 && h > 0) {
                if (w / (float) h > aspect) {
                    widthMeasureSpec = MeasureSpec.makeMeasureSpec(Math.round(h * aspect), MeasureSpec.EXACTLY);
                } else {
                    heightMeasureSpec = MeasureSpec.makeMeasureSpec(Math.round(w / aspect), MeasureSpec.EXACTLY);
                }
            }
            super.onMeasure(widthMeasureSpec, heightMeasureSpec);
        }
    }

    private Camera camera;
    private SurfaceView surfaceView;
    private AspectFrameLayout content;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private long lastDecodeAt = 0;
    private boolean finished = false;
    private int previewW = 0, previewH = 0;

    private static class FrameView extends View {
        FrameView(Activity ctx) { super(ctx); }
        @Override
        protected void onDraw(Canvas c) {
            super.onDraw(c);
            int w = getWidth(), h = getHeight();
            int size = Math.min(w, h) * 3 / 5;
            int left = (w - size) / 2, top = (h - size) / 2;
            Rect rect = new Rect(left, top, left + size, top + size);
            Paint dim = new Paint();
            dim.setColor(Color.parseColor("#99000000"));
            c.drawRect(0, 0, w, rect.top, dim);
            c.drawRect(0, rect.bottom, w, h, dim);
            c.drawRect(0, rect.top, rect.left, rect.bottom, dim);
            c.drawRect(rect.right, rect.top, w, rect.bottom, dim);
            Paint line = new Paint(Paint.ANTI_ALIAS_FLAG);
            line.setStyle(Paint.Style.STROKE);
            line.setStrokeWidth(6);
            line.setColor(Color.parseColor("#66D9FF"));
            c.drawRect(rect, line);
            int corner = Math.min(46, size / 6);
            Paint accent = new Paint(Paint.ANTI_ALIAS_FLAG);
            accent.setStyle(Paint.Style.STROKE);
            accent.setStrokeWidth(10);
            accent.setColor(Color.parseColor("#4CC2FF"));
            c.drawLine(rect.left, rect.top, rect.left + corner, rect.top, accent);
            c.drawLine(rect.left, rect.top, rect.left, rect.top + corner, accent);
            c.drawLine(rect.right, rect.top, rect.right - corner, rect.top, accent);
            c.drawLine(rect.right, rect.top, rect.right, rect.top + corner, accent);
            c.drawLine(rect.left, rect.bottom, rect.left + corner, rect.bottom, accent);
            c.drawLine(rect.left, rect.bottom, rect.left, rect.bottom - corner, accent);
            c.drawLine(rect.right, rect.bottom, rect.right - corner, rect.bottom, accent);
            c.drawLine(rect.right, rect.bottom, rect.right, rect.bottom - corner, accent);
        }
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (checkSelfPermission(android.Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            finishWithError("没有相机权限");
            return;
        }
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#101622"));
        root.setGravity(Gravity.CENTER);

        TextView tip = new TextView(this);
        tip.setText("把电脑上的配对二维码放进框内");
        tip.setTextColor(Color.WHITE);
        tip.setTextSize(16);
        tip.setGravity(Gravity.CENTER);
        tip.setPadding(20, 32, 20, 16);

        FrameLayout holder = new FrameLayout(this);
        content = new AspectFrameLayout(this);
        surfaceView = new SurfaceView(this);
        content.addView(surfaceView, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        content.addView(new FrameView(this), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        holder.addView(content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT, Gravity.CENTER));
        surfaceView.getHolder().addCallback(this);

        Button cancel = new Button(this);
        cancel.setText("取消");
        cancel.setOnClickListener(v -> finish());

        root.addView(tip, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        root.addView(holder, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1));
        root.addView(cancel, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        setContentView(root);
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        try {
            camera = Camera.open();
            Camera.Parameters p = camera.getParameters();
            p.setPreviewFormat(android.graphics.ImageFormat.NV21);
            List<Camera.Size> sizes = p.getSupportedPreviewSizes();
            Camera.Size best = null;
            for (Camera.Size s : sizes) {
                if (s.width <= 1280 && s.height <= 1280 && (best == null || s.width * s.height > best.width * best.height)) best = s;
            }
            if (best != null) p.setPreviewSize(best.width, best.height);
            camera.setParameters(p);
            Camera.Size sz = camera.getParameters().getPreviewSize();
            previewW = sz.width;
            previewH = sz.height;
            camera.setDisplayOrientation(90);
            // 旋转 90° 后显示宽高为 sz.height × sz.width，按该比例等比显示，避免压扁/拉长
            content.setAspect((float) sz.height / (float) sz.width);
            camera.setPreviewDisplay(holder);
            camera.setPreviewCallback(this);
            camera.startPreview();
        } catch (Exception e) {
            Log.e("StarwardCompanion", "camera open: " + e.getMessage());
            Toast.makeText(this, "无法打开相机：" + e.getMessage(), Toast.LENGTH_SHORT).show();
            finishWithError("无法打开相机：" + e.getMessage());
        }
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int w, int h) {
        if (camera == null) return;
        try { camera.stopPreview(); camera.setPreviewDisplay(holder); camera.startPreview(); }
        catch (Exception ignored) {}
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        releaseCamera();
    }

    private void releaseCamera() {
        if (camera != null) {
            try { camera.setPreviewCallback(null); camera.stopPreview(); camera.release(); }
            catch (Exception ignored) {}
            camera = null;
        }
    }

    @Override
    public void onPreviewFrame(byte[] data, Camera cam) {
        long now = System.currentTimeMillis();
        if (finished || now - lastDecodeAt < 220 || previewW <= 0 || previewH <= 0) return;
        lastDecodeAt = now;
        try {
            Map<DecodeHintType, Object> hints = new EnumMap<>(DecodeHintType.class);
            List<com.google.zxing.BarcodeFormat> formats = new ArrayList<>();
            formats.add(com.google.zxing.BarcodeFormat.QR_CODE);
            hints.put(DecodeHintType.POSSIBLE_FORMATS, formats);
            hints.put(DecodeHintType.TRY_HARDER, Boolean.FALSE);
            PlanarYUVLuminanceSource src = new PlanarYUVLuminanceSource(data, previewW, previewH, 0, 0, previewW, previewH, false);
            BinaryBitmap bmp = new BinaryBitmap(new HybridBinarizer(src));
            Result result = new MultiFormatReader().decode(bmp, hints);
            if (result != null && result.getText() != null) {
                finished = true;
                Intent out = new Intent();
                out.putExtra(EXTRA_RESULT, result.getText());
                setResult(RESULT_OK, out);
                finish();
            }
        } catch (NotFoundException ignored) {
        } catch (Exception e) {
            Log.d("StarwardCompanion", "decode: " + e.getMessage());
        }
    }

    private void finishWithError(String msg) {
        finished = true;
        Intent out = new Intent();
        out.putExtra(EXTRA_ERROR, msg);
        setResult(RESULT_CANCELED, out);
        finish();
    }

    @Override
    protected void onDestroy() {
        releaseCamera();
        super.onDestroy();
    }
}
