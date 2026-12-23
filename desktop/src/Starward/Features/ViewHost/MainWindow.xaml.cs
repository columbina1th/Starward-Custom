using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Starward.Features.Background;
using Starward.Features.GameLauncher;
using Starward.Features.Overlay;
using Starward.Features.Screenshot;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vanara.PInvoke;
using Windows.Graphics;


namespace Starward.Features.ViewHost;

[INotifyPropertyChanged]
public sealed partial class MainWindow : WindowBase
{


    public static new MainWindow Current { get; private set; }


    // 模糊壁纸属性已移除：标题栏 hover 用纯色蒙版，不再需要图像源。


    public MainWindow()
    {
        Current = this;
        MainWindowId = AppWindow.Id;
        this.InitializeComponent();
        InitializeMainWindow();
        App.Current.EnsureSystemTray();
        WeakReferenceMessenger.Default.Register<AccentColorChangedMessage>(this, OnAccentColorChanged);
        WeakReferenceMessenger.Default.Register<GameStartedMessage>(this, OnGameStarted);
        // 模糊壁纸消息链路已停用（hover 改用纯色蒙版），不再注册接收。
        // 背景取色消息可能早于此处注册发出（MainView 在 XAML 里构造更早），
        // 启动时按当前强调色主动应用一次，避免深色背景配黑符号看不清。
        ApplyCaptionColorsFromCurrentAccent();
        // 标题栏右上角被 WinUI 的 Non Client Input Sink Window 接管，XAML Pointer 事件不稳定。
        // 用定时器轮询鼠标位置驱动模糊层，保证 hover 反馈始终可靠。
        _captionHoverTimer = DispatcherQueue.CreateTimer();
        _captionHoverTimer.Interval = TimeSpan.FromMilliseconds(50);
        _captionHoverTimer.IsRepeating = true;
        _captionHoverTimer.Tick += (_, _) => UpdateCaptionHoverByCursor();
        _captionHoverTimer.Start();
    }


    // 模糊壁纸消息链路已停用（hover 改用纯色蒙版），handler 一并移除。


    private void ApplyCaptionColorsFromCurrentAccent()
    {
        try
        {
            // 优先用取色时记录的感知亮度（蓝色系更准），没有则用强调色 V 粗判
            double lum = AccentColorHelper.GetLastLuminance();
            if (lum >= 0)
            {
                _wallpaperIsDark = lum < 128;
            }
            else if (Application.Current.Resources["SystemAccentColor"] is Windows.UI.Color accent)
            {
                int v = Math.Max(Math.Max(accent.R, accent.G), accent.B);
                _wallpaperIsDark = v < 128;
            }
            ScheduleCaptionColorRefresh();
        }
        catch { }
    }



    private void InitializeMainWindow()
    {
        Title = "Starward";
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.IconShowOptions = IconShowOptions.ShowIconAndSystemMenu;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.Closing += AppWindow_Closing;
        Content.KeyDown += Content_KeyDown;
        CenterInScreen(1200, 676);
        AdaptTitleBarButtonColorToActuallTheme();
        // 去掉系统最小化/最大化按钮，避免 Win10 DWM 在悬停时画强调色青块；
        // 这两个按钮改由 XAML 自绘（CaptionMinButton / CaptionMaxButton），关闭按钮保留系统原样。
        nint style = User32.GetWindowLong(WindowHandle, User32.WindowLongFlags.GWL_STYLE);
        style &= ~(nint)User32.WindowStyles.WS_MINIMIZEBOX;
        style &= ~(nint)User32.WindowStyles.WS_MAXIMIZEBOX;
        User32.SetWindowLong(WindowHandle, User32.WindowLongFlags.GWL_STYLE, style);
        // 拖动区只覆盖标题栏左侧，给右上角自绘按钮留出点击空间。
        int dragWidth = AppWindow.Size.Width - (int)(150 * UIScale);
        SetDragRectangles(new RectInt32(0, 0, dragWidth, (int)(48 * UIScale)));
        SetIcon();
        WindowAppId.SetForWindow(WindowHandle);
        WTSRegisterSessionNotification(WindowHandle, 0);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
    }



    public override void Show()
    {
        double uiScale = UIScale;
        if (Math.Abs(AppWindow.Size.Width - 1200 * uiScale) > 10 || Math.Abs(AppWindow.Size.Height - 676 * uiScale) > 10)
        {
            CenterInScreen(1200, 676);
        }
        base.Show();
        // 窗口刚显示时屏幕采样才可用，按当前真实背景刷新一次三键符号颜色。
        ScheduleCaptionColorRefresh();
    }



    public void ShowByGamepad()
    {
        CenterInScreen(1200, 676);
        User32.SetCursorPos(AppWindow.Position.X + AppWindow.Size.Width / 2, AppWindow.Position.Y + AppWindow.Size.Height / 2);
        base.Show();
        ScheduleCaptionColorRefresh();
    }



    private void OnGameStarted(object _, GameStartedMessage __)
    {
        StartGameAction action = AppConfig.StartGameAction;
        if (action is StartGameAction.Hide)
        {
            this.Hide();
        }
        else if (action is StartGameAction.Minimize)
        {
            this.Minimize();
        }
    }



    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            args.Cancel = true;
            MainWindowCloseOption option = AppConfig.CloseWindowOption;
            if (option is not MainWindowCloseOption.Hide and not MainWindowCloseOption.Exit)
            {
                var dialog = new MainWindowCloseDialog
                {
                    Title = Lang.ExperienceSettingPage_CloseWindowOption,
                    PrimaryButtonText = Lang.Common_Confirm,
                    CloseButtonText = Lang.Common_Cancel,
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Content.XamlRoot,
                };
                var result = await dialog.ShowAsync();
                if (result is not ContentDialogResult.Primary)
                {
                    return;
                }
                option = dialog.MainWindowCloseOption.Value;
                AppConfig.CloseWindowOption = option;
            }
            if (option is MainWindowCloseOption.Hide)
            {
                Hide();
            }
            if (option is MainWindowCloseOption.Exit)
            {
                App.Current.Exit();
            }
        }
        catch { }
    }



    private void OnAccentColorChanged(object _, AccentColorChangedMessage message)
    {
        // 侧边栏画刷绑定 {ThemeResource SystemAccentColor}，AccentColorHelper 现在直接写
        // Light/Dark 主题字典，ThemeResource 会自动刷新，无需切换 RequestedTheme。
        // 旧的 RequestedTheme 来回切换 hack 在快速切换界面时会交错执行，导致侧边栏
        // 画刷短暂解析失败 → 透明（露出桌面模糊）并闪出上一个界面的颜色，已移除。

        // 取色结果只作兜底；优先采样标题栏区域实际显示的像素来判断符号颜色。
        _wallpaperIsDark = message.IsDarkBackground;
        ScheduleCaptionColorRefresh();
    }


    // 壁纸本身的明暗（仅指背景图片，不含页面遮罩）。取色消息更新，仅作采样失败时的兜底。
    private bool _wallpaperIsDark;

    // 当前页面是否盖了全屏深色遮罩（抽卡记录、账号记录、设置等内页）。同样仅作兜底。
    private bool _captionHasDarkMask;

    /// <summary>
    /// 由 MainView 在页面切换时调用，告知当前页面是否盖了深色遮罩。
    /// 符号颜色优先按屏幕采样判断，这里只更新兜底用的遮罩状态。
    /// </summary>
    public void SetCaptionDarkMask(bool hasDarkMask)
    {
        _captionHasDarkMask = hasDarkMask;
        ScheduleCaptionColorRefresh();
    }


    // 采样防抖：多个触发点连续到来时只有最后一次的结果生效，旧的直接作废，避免重复采样堆积
    private int _captionSampleGeneration;

    /// <summary>
    /// 页面切换/取色后刷新符号颜色。
    /// 屏幕取像素极慢，绝不能放在 UI 线程，否则窗口弹出会黑屏、拖动会卡顿。
    /// 放到后台线程只采一次，延迟等窗口渲染稳定；结果再切回 UI 线程设色。
    /// </summary>
    private async void ScheduleCaptionColorRefresh()
    {
        int gen = System.Threading.Interlocked.Increment(ref _captionSampleGeneration);
        await Task.Delay(250);
        if (System.Threading.Volatile.Read(ref _captionSampleGeneration) != gen) return;
        try
        {
            var result = await Task.Run(() => SampleCaptionBackground());
            if (System.Threading.Volatile.Read(ref _captionSampleGeneration) != gen) return;
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (System.Threading.Volatile.Read(ref _captionSampleGeneration) != gen) return;
                if (result.ok)
                {
                    UpdateCaptionButtonColors(result.dark);
                }
                else
                {
                    // 采样不到（窗口最小化/被遮挡/隐藏）时退回按壁纸明暗+页面遮罩判断
                    UpdateCaptionButtonColors(_captionHasDarkMask || _wallpaperIsDark);
                }
            });
        }
        catch { }
    }

    /// <summary>
    /// 采样屏幕上「标题栏三个键所在区域」的实际像素亮度来判断深浅。
    /// 先把整块标题栏一次 BitBlt 到内存位图（GPU 只同步一次），之后所有取值都在内存 DC 上做，
    /// 不再逐点读屏幕——逐点 GetPixel 每次都要等 GPU 同步，是黑屏和拖动卡顿的根源。
    /// 判断逻辑不变：采样点固定在三键按钮区内（lx=8/40/92、y=6/42），取亮度平均值 <128 判深色。
    /// </summary>
    private (bool ok, bool dark) SampleCaptionBackground()
    {
        try
        {
            if (WindowHandle == IntPtr.Zero || IsIconic(WindowHandle) || _minHovered)
            {
                return (false, false);
            }
            User32.GetWindowRect(WindowHandle, out var winRect);
            User32.GetClientRect(WindowHandle, out var clientRect);
            double scale = UIScale;
            double borderX = ((winRect.right - winRect.left) - (clientRect.right - clientRect.left)) / 2.0;
            double borderY = ((winRect.bottom - winRect.top) - (clientRect.bottom - clientRect.top)) / 2.0;
            double clientW = (clientRect.right - clientRect.left) / scale;
            double layerLeft = clientW - 150;
            int originX = winRect.left + (int)borderX;
            int originY = winRect.top + (int)borderY;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                return (false, false);
            }
            IntPtr memDc = IntPtr.Zero;
            IntPtr bitmap = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;
            try
            {
                // 把标题栏 150x48 逻辑区域一次拷到内存位图，之后从内存读，不再逐点读屏幕
                int capW = (int)Math.Round(150 * scale);
                int capH = (int)Math.Round(48 * scale);
                int capX = originX + (int)Math.Round(layerLeft * scale);
                int capY = originY;
                memDc = CreateCompatibleDC(screenDc);
                bitmap = CreateCompatibleBitmap(screenDc, capW, capH);
                oldObj = SelectObject(memDc, bitmap);
                if (!BitBlt(memDc, 0, 0, capW, capH, screenDc, capX, capY, SRCCOPY))
                {
                    return (false, false);
                }

                long sum = 0;
                int count = 0;
                foreach (int lx in new[] { 8, 40, 92 })
                {
                    foreach (int ly in new[] { 6, 42 })
                    {
                        int px = (int)Math.Round(lx * scale);
                        int py = (int)Math.Round(ly * scale);
                        if (px < 0 || px >= capW || py < 0 || py >= capH) continue;
                        uint c = GetPixel(memDc, px, py);
                        int r = (int)(c & 0xFF);
                        int g = (int)((c >> 8) & 0xFF);
                        int b = (int)((c >> 16) & 0xFF);
                        sum += (long)(0.2126 * r + 0.7152 * g + 0.0722 * b);
                        count++;
                    }
                }
                if (count == 0)
                {
                    return (false, false);
                }
                return (true, (double)sum / count < 128);
            }
            finally
            {
                if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        catch { return (false, false); }
    }

    // 当前实际生效的背景是否深色；符号用哪套、hover 用哪套底都由它决定
    private bool _captionDarkBackground;

    private void UpdateCaptionButtonColors(bool darkBackground)
    {
        try
        {
            _captionDarkBackground = darkBackground;

            // 项目开启 trimming，Border 的 CLR setter / DependencyProperty getter 都可能被裁掉，
            // 直接改 Background/BorderBrush 会抛 MissingMethodException 打断背景加载链。
            // 所以 XAML 里预置黑/白两套符号，这里只切 Opacity。
            CaptionMinGlyphLight.Opacity = darkBackground ? 0 : 1;
            CaptionMinGlyphDark.Opacity = darkBackground ? 1 : 0;
            CaptionMaxGlyphLight.Opacity = darkBackground ? 0 : 1;
            CaptionMaxGlyphDark.Opacity = darkBackground ? 1 : 0;

            // 系统 close 叉号：前景色 API（不动背景/pressed，避免 Win10 青块）
            Windows.UI.Color glyph = darkBackground
                ? Microsoft.UI.Colors.White
                : Microsoft.UI.Colors.Black;
            if (AppWindowTitleBar.IsCustomizationSupported() && AppWindow.TitleBar.ExtendsContentIntoTitleBar)
            {
                AppWindow.TitleBar.ButtonForegroundColor = glyph;
                AppWindow.TitleBar.ButtonInactiveForegroundColor = darkBackground
                    ? Windows.UI.Color.FromArgb(0xFF, 0xB0, 0xB0, 0xB0)
                    : Windows.UI.Color.FromArgb(0xFF, 0x66, 0x66, 0x66);
            }
        }
        catch { }
    }



    private void Content_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key is Windows.System.VirtualKey.Escape)
        {
            Hide();
        }
    }



    public override void Hide()
    {
        base.Hide();
        WeakReferenceMessenger.Default.Send(new MainWindowStateChangedMessage { Hide = true, CurrentTime = DateTimeOffset.Now });
        // 启动游戏后窗口自动隐藏也会走到这里。同步全代 GC 会停住所有线程几百毫秒，
        // 正好卡在游戏启动瞬间；改成非阻塞的后台回收，内存照样释放但不抢游戏帧。
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
    }



    private DateTimeOffset _lastActivatedTime = DateTimeOffset.Now;


    private const int HTMAXBUTTON = 9;
    private const int HTCLOSE = 20;

    // 自绘标题栏按钮：系统 min/max 样式已去掉，用 XAML 事件控制真模糊层显隐，
    // 悬停时露出壁纸对应区域的高斯模糊纹理，符号保持清晰；关闭按钮保留系统红底反馈。
    private bool _minHovered;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _captionHoverTimer;

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    // 采样标题栏实际显示像素用的 GDI 接口
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hDC, int x, int y);

    // 一次把标题栏区域 BitBlt 到内存位图，避免逐点 GetPixel 反复等 GPU 同步导致卡顿
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hDC, int w, int h);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hDest, int x, int y, int w, int h, IntPtr hSrc, int sx, int sy, uint rop);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    private const uint SRCCOPY = 0x00CC0020;

    /// <summary>
    /// 轮询光标位置，直接控制两块模糊层的显隐（不依赖被非客户区吞掉的 Pointer 事件）。
    /// 按钮逻辑坐标：最小化 1050..1096，最大化 1101..1147，y 0..48。
    /// </summary>
    /// <summary>
    /// 把屏幕坐标换算成标题栏客户区逻辑坐标，并判断是否落在最小化按钮区域。
    /// 窗口外框与客户区之间有 DWM 边框（实测每边 8px），按客户区宽度动态算按钮位置，避免写死坐标。
    /// </summary>
    private bool IsInCaptionMinButton(int screenX, int screenY)
    {
        if (WindowHandle == IntPtr.Zero || IsIconic(WindowHandle)) return false;
        User32.GetWindowRect(WindowHandle, out Vanara.PInvoke.RECT winRect);
        User32.GetClientRect(WindowHandle, out Vanara.PInvoke.RECT clientRect);
        double scale = UIScale;
        double borderX = ((winRect.right - winRect.left) - (clientRect.right - clientRect.left)) / 2.0;
        double borderY = ((winRect.bottom - winRect.top) - (clientRect.bottom - clientRect.top)) / 2.0;
        double lx = (screenX - winRect.left - borderX) / scale;
        double ly = (screenY - winRect.top - borderY) / scale;
        double clientW = (clientRect.right - clientRect.left) / scale;
        double layerLeft = clientW - 150; // CaptionButtonsLayer 靠右，宽 150
        return lx >= layerLeft && lx < layerLeft + 46 && ly >= 0 && ly < 48;
    }

    private void UpdateCaptionHoverByCursor()
    {
        try
        {
            User32.GetCursorPos(out Vanara.PInvoke.POINT pt);
            bool inMin = IsInCaptionMinButton(pt.X, pt.Y);
            // 最大化按钮永久禁用：不给任何 hover 反馈。
            // hover 用纯色蒙版，不再依赖模糊图，随时可用。
            if (inMin == _minHovered) return;
            _minHovered = inMin;
            CaptionMinBlur.Opacity = inMin ? 1 : 0;
            // hover 蒙版会改变按钮区像素；鼠标移出后重新采样，恢复按真实背景判断符号颜色。
            if (!inMin)
            {
                ScheduleCaptionColorRefresh();
            }
        }
        catch { }
    }

    private void CaptionButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender == CaptionMinButton)
        {
            _minHovered = true;
            CaptionMinBlur.Opacity = 1;
        }
    }

    private void CaptionButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender == CaptionMinButton)
        {
            _minHovered = false;
            CaptionMinBlur.Opacity = 0;
        }
    }

    private void CaptionMinButton_Click(object sender, RoutedEventArgs e)
    {
        Minimize();
    }

    /// <summary>
    /// 标题栏右上角由 WinUI 的 InputSiteWindowClass 独立窗口接管，XAML 按钮点击只有正中一小条能收到。
    /// 在这个输入站点窗口的消息层直接拦截左键按下，用屏幕坐标判断整个最小化按钮区域，覆盖全部 46px。
    /// </summary>
    protected override unsafe nint InputSiteSubclassProc(HWND hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nint dwRefData)
    {
        if (uMsg == 0x0201 /* WM_LBUTTONDOWN */ || uMsg == 0x00A1 /* WM_NCLBUTTONDOWN */)
        {
            int sx = (short)(lParam & 0xFFFF);
            int sy = (short)((lParam >> 16) & 0xFFFF);
            if (IsInCaptionMinButton(sx, sy))
            {
                Minimize();
                return IntPtr.Zero;
            }
        }
        return ComCtl32.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    protected override nint WindowSubclassProc(HWND hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nint dwRefData)
    {
        // 标题栏点击（含自绘最小化按钮）走主窗口的 WM_NCLBUTTONDOWN，
        // 但 wParam 恒为 HTCAPTION(2) 而非 HTMINBUTTON，所以必须按坐标判断整个按钮区域。
        if (uMsg == 0x00A1 /* WM_NCLBUTTONDOWN */)
        {
            int sx = (short)(lParam & 0xFFFF);
            int sy = (short)((lParam >> 16) & 0xFFFF);
            if (IsInCaptionMinButton(sx, sy))
            {
                Minimize();
                return IntPtr.Zero;
            }
            // 最大化按钮永久禁用，吞掉点击避免误触；关闭按钮(HTCLOSE)放行保留红底反馈。
            if (wParam == HTMAXBUTTON)
            {
                return IntPtr.Zero;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_ACTIVATE || uMsg == (uint)User32.WindowMessage.WM_POINTERACTIVATE)
        {
            // 窗口激活
            if (wParam is 0x1 or 0x2)
            {
                // WA_ACTIVE or WA_CLICKACTIVE
                var now = DateTimeOffset.Now;
                WeakReferenceMessenger.Default.Send(new MainWindowStateChangedMessage
                {
                    Activate = true,
                    CurrentTime = now,
                    LastActivatedTime = _lastActivatedTime,
                });
                _lastActivatedTime = now;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_SYSCOMMAND)
        {
            if (wParam == 0xF030)
            {
                // SC_MAXIMIZE
                // 防止双击标题栏使窗口最大化，WinAppSDK 某个版本的 Bug
                return IntPtr.Zero;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_WTSSESSION_CHANGE)
        {
            if (wParam == 0x7)
            {
                // WTS_SESSION_LOCK
                // 锁屏，暂停视频背景
                WeakReferenceMessenger.Default.Send(new MainWindowStateChangedMessage { SessionLock = true, CurrentTime = DateTimeOffset.Now });
            }
            else if (wParam == 0x8)
            {
                // WTS_SESSION_UNLOCK 
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_DEVICECHANGE)
        {
            // 存储设备插入/拔出
            if (wParam == 0x8000)
            {
                // DBT_DEVICEARRIVAL
                User32.DEV_BROADCAST_HDR dev = Marshal.PtrToStructure<User32.DEV_BROADCAST_HDR>(lParam);
                if (dev.dbch_devicetype is User32.DBT_DEVTYPE.DBT_DEVTYP_VOLUME)
                {
                    WeakReferenceMessenger.Default.Send(new RemovableStorageDeviceChangedMessage());
                }
            }
            else if (wParam == 0x8004)
            {
                // DBT_DEVICEREMOVECOMPLETE
                User32.DEV_BROADCAST_HDR dev = Marshal.PtrToStructure<User32.DEV_BROADCAST_HDR>(lParam);
                if (dev.dbch_devicetype is User32.DBT_DEVTYPE.DBT_DEVTYP_VOLUME)
                {
                    WeakReferenceMessenger.Default.Send(new RemovableStorageDeviceChangedMessage());
                }
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_HOTKEY)
        {
            if (wParam == 44444)
            {
                if (!RunningGameService.OpenOverlayWindow())
                {
                    this.Show();
                }
            }
            else if (wParam == 44445)
            {
                // 截图
                ScreenCaptureService.Capture();
            }
        }
        return base.WindowSubclassProc(hWnd, uMsg, wParam, lParam, uIdSubclass, dwRefData);
    }



    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);


}
