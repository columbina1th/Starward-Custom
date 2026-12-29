using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Starward.Core.HoYoPlay;
using Starward.Features.Codec;
using Starward.Features.GameSelector;
using Starward.Features.ViewHost;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT;


namespace Starward.Features.Background;

[INotifyPropertyChanged]
public sealed partial class AppBackground : UserControl
{

    public static AppBackground Current { get; private set; }


    private readonly ILogger<AppBackground> _logger = AppConfig.GetLogger<AppBackground>();

    private readonly BackgroundService _backgroundService = AppConfig.GetService<BackgroundService>();


    public AppBackground()
    {
        Current = this;
        this.InitializeComponent();
        this.Unloaded += AppBackground_Unloaded;
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, OnMainWindowStateChanged);
    }



    private void AppBackground_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        this.Unloaded -= AppBackground_Unloaded;
        CanvasDevice.GetSharedDevice().DeviceLost -= CanvasDevice_DeviceLost;
        DisposeVideoResource();
        _preloadCancellationTokenSource?.Cancel();
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }



    /// <summary>切游戏时由 MainView.CurrentGameId setter 同步调用，不依赖 x:Bind 的延迟更新。</summary>
    public void SetGameId(GameId? gameId)
    {
        CurrentGameId = gameId!;
    }

    public GameId CurrentGameId
    {
        get; set
        {
            // 定制：同值重复推送直接忽略，避免迟到的绑定更新再次取消/重启背景任务。
            if (field is not null && Equals(field, value))
            {
                return;
            }
            bool firstInit = field is null;
            field = value;
            if (firstInit)
            {
                InitializeBackgroundImage();
            }
            // 取色世代 +1，标记当前归属游戏：任何后台取色/背景/标题层任务写入前都要校验这两项，
            // 只有最新世代、且属于当前游戏的任务才允许写入，避免旧任务串色、串背景、串标题。
            Interlocked.Increment(ref _colorGeneration);
            _colorOwnerGameId = value;
            // 切游戏瞬间先撤掉旧标题层：底图常驻层保持上一张不露纯色，
            // 但绝不能让上一款游戏的标题层叠到新游戏背景上（一瞬间串标题的来源）。
            ThemeImageSource = null;
            // 切换瞬间同步把该游戏缓存色刷到画刷（只写画刷、不发消息，避免绑定链重入崩溃），
            // 颜色即时跟随；后台取色完成后再走完整链路精调并更新标题栏符号。
            AccentColorHelper.AccentDiag($"=== CurrentGameId setter -> {value} cached={AppConfig.GetAccentColor(value)} gen={_colorGeneration} ===");
            AccentColorHelper.ApplyCachedAccentBrush(AppConfig.GetAccentColor(value), AppConfig.GetAccentLuminance(value));
            _ = UpdateBackgroundAsync();
        }
    }

    // 按背景图 URI 常驻「已解码的全屏 Image 层」：每张图只解码一次，之后切回同图
    // 只瞬时互换 Opacity，既不重新解码（0.3~0.4 秒的旧背景顶替新内容），也不换源清空
    // （WinUI 3 Image 换 Source 会先擦掉画面，露出底层纯色矩形）。
    private const int MaxDecodedBgLayers = 8;
    private readonly Dictionary<string, Image> _decodedBgLayers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _readyBgUris = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _bgLayerUsage = new();
    private Image? _visibleBgLayer;
    private long _bgSwapSeq;
    private long _bgCommittedSeq;

    public ImageSource? BackgroundImageSource
    {
        get; set
        {
            AccentColorHelper.AccentDiag($"BG_SOURCE <- {(value is null ? "NULL" : (value is BitmapImage bi ? "BitmapImage(" + Path.GetFileName(bi.UriSource?.ToString() ?? "") + ")" : value.GetType().Name))} game={CurrentGameId}");
            SetProperty(ref field, value);
            SwapBackgroundLayer(value);
        }
    }

    private Image AcquireBackgroundLayer()
    {
        if (!_decodedBgLayers.ContainsValue(MainBackgroundImage) && !ReferenceEquals(MainBackgroundImage, _visibleBgLayer))
        {
            return MainBackgroundImage;
        }
        if (!_decodedBgLayers.ContainsValue(MainBackgroundImageAlt) && !ReferenceEquals(MainBackgroundImageAlt, _visibleBgLayer))
        {
            return MainBackgroundImageAlt;
        }
        return new Image
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            IsHitTestVisible = false,
            Stretch = Stretch.UniformToFill,
        };
    }

    private void SetVisibleBackgroundLayer(Image target)
    {
        foreach (UIElement child in BackgroundLayers.Children)
        {
            if (child is Image img)
            {
                img.Opacity = ReferenceEquals(img, target) ? 1 : 0;
            }
        }
        _visibleBgLayer = target;
    }

    private void TouchBackgroundLayerUsage(string? uri)
    {
        if (uri is null) return;
        _bgLayerUsage.Remove(uri);
        _bgLayerUsage.Add(uri);
        while (_decodedBgLayers.Count > MaxDecodedBgLayers)
        {
            string? victimUri = _bgLayerUsage.FirstOrDefault(u =>
                _decodedBgLayers.TryGetValue(u, out Image? img) &&
                !ReferenceEquals(img, _visibleBgLayer));
            if (victimUri is null) break;
            Image victim = _decodedBgLayers[victimUri];
            _decodedBgLayers.Remove(victimUri);
            _readyBgUris.Remove(victimUri);
            _bgLayerUsage.Remove(victimUri);
            if (ReferenceEquals(victim, MainBackgroundImage) || ReferenceEquals(victim, MainBackgroundImageAlt))
            {
                victim.Source = null;
            }
            else
            {
                BackgroundLayers.Children.Remove(victim);
                victim.Source = null;
            }
        }
    }

    private void SwapBackgroundLayer(ImageSource? source)
    {
        if (source is null)
        {
            // 绝不清空可见层：保持上一张图，避免露出 SidebarAcrylicBrush 纯色。
            return;
        }
        long seq = ++_bgSwapSeq;
        // 捕获本次切换对应的底图解码信号：旧切换请求的 commit 绝不能提前放行新请求的标题层。
        var signalAtRequest = _backgroundDecodedSignal;
        string? uri = (source as BitmapImage)?.UriSource?.ToString();
        Image? targetImg = null;
        bool cached = uri is not null && _readyBgUris.Contains(uri) && _decodedBgLayers.TryGetValue(uri, out targetImg);
        if (!cached)
        {
            targetImg = AcquireBackgroundLayer();
            if (!ReferenceEquals(targetImg, MainBackgroundImage) && !ReferenceEquals(targetImg, MainBackgroundImageAlt)
                && !BackgroundLayers.Children.Contains(targetImg))
            {
                BackgroundLayers.Children.Add(targetImg);
            }
            if (uri is not null)
            {
                if (_decodedBgLayers.TryGetValue(uri, out Image? prev) && !ReferenceEquals(prev, targetImg)
                    && !ReferenceEquals(prev, _visibleBgLayer)
                    && !ReferenceEquals(prev, MainBackgroundImage) && !ReferenceEquals(prev, MainBackgroundImageAlt))
                {
                    BackgroundLayers.Children.Remove(prev);
                    prev.Source = null;
                }
                _decodedBgLayers[uri] = targetImg;
            }
        }
        Image target = targetImg!;
        TouchBackgroundLayerUsage(uri);

        void commit()
        {
            if (seq != Volatile.Read(ref _bgSwapSeq) || seq <= Volatile.Read(ref _bgCommittedSeq)) return; // 已有更新的切换请求或已交换过
            Interlocked.Exchange(ref _bgCommittedSeq, seq);
            if (uri is not null) _readyBgUris.Add(uri);
            SetVisibleBackgroundLayer(target);
            // 底图常驻层已真正提交显示，放行标题层；预热过的 BitmapImage 再次绑定不会再触发 ImageOpened，
            // 标题层必须等这里的信号，否则每次都要白等 2 秒超时才出现。
            if (ReferenceEquals(signalAtRequest, _backgroundDecodedSignal))
            {
                signalAtRequest?.TrySetResult(true);
            }
            AccentColorHelper.AccentDiag($"BG_LAYER_SWAP -> {(uri is null ? "VIDEO" : Path.GetFileName(uri))} cached={cached} seq={seq} game={CurrentGameId}");
        }

        bool warmed = source is BitmapImage warm && _warmedBitmaps.Contains(warm);
        if (cached || warmed)
        {
            // 该图已解码常驻，或已离屏预热成热图：直接绑定热图本身、瞬时提交，
            // 不再另建 BitmapImage 重复解码，也不等 ImageOpened（可能不触发），
            // 杜绝「页面与配色已切到新游戏、底图仍停在上一款游戏」的串背景。
            if (!cached)
            {
                target.Source = source;
            }
            commit();
            return;
        }

        Microsoft.UI.Xaml.RoutedEventHandler? opened = null;
        Microsoft.UI.Xaml.ExceptionRoutedEventHandler? failed = null;
        opened = (_, _) => { target.ImageOpened -= opened; target.ImageFailed -= failed; commit(); };
        failed = (_, _) => { target.ImageOpened -= opened; target.ImageFailed -= failed; commit(); };
        target.ImageOpened += opened;
        target.ImageFailed += failed;
        // 首次绑定冷图时旧可见层保持不动，新层在隐藏状态解码完成后才交换；
        // 直接复用传入的 ImageSource，不再新建 BitmapImage 重复解码。
        target.Source = source;

        // 超时兜底：ImageOpened 因任何原因未触发时仍完成交换，不让界面停在旧图
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500);
            DispatcherQueue.TryEnqueue(() => commit());
        });
    }

    // 定制：把本地图片解码成「热图」再返回。WinUI 3 的 BitmapImage 没有 Decode()/DecodeAsync()，
    // new BitmapImage(Uri) 是懒解码——绑定到 Image 那一刻才解码，约 0.1 秒空窗，
    // 切游戏时页面内容瞬间切、背景却慢半拍，表现为串背景 / 闪纯色 / 切换不及时。
    // 这里先把图绑到 1x1 透明离屏 Image，等 ImageOpened（真正解码完成）后再返回同一张图；
    // 之后主图绑定的就是已解码热图，显示即时、无空窗，也不需要占位层。
    // 关键：WarmupImage 是全局唯一共享控件，多个预热并发时后一个会覆盖/摘掉前一个的图，
    // 打断前一个解码 → 那张图绑到主图后显示为空 → 露出兜底纯色（终末地大图最易踩中）。
    // 用信号量串行化整个预热过程，保证同一时刻只有一张图在用 WarmupImage 解码。
    private readonly SemaphoreSlim _warmupLock = new(1, 1);

    // 已离屏解码完成的热图集合：绑定这些图时无需再新建 BitmapImage 重复解码、也无需等 ImageOpened，
    // 直接同步提交可见层，消除「页面和侧边栏已切到新游戏、底图还停在上一款游戏」的串背景窗口。
    private readonly HashSet<BitmapImage> _warmedBitmaps = new(ReferenceEqualityComparer.Instance);

    private async Task<BitmapImage> CreateWarmBitmapImageAsync(string file, CancellationToken token = default)
    {
        var bitmap = new BitmapImage(new Uri(file));
        try
        {
            await _warmupLock.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return bitmap;
        }
        try
        {
            if (token.IsCancellationRequested)
            {
                return bitmap;
            }
            var decoded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Microsoft.UI.Xaml.RoutedEventHandler? opened = null;
            Microsoft.UI.Xaml.ExceptionRoutedEventHandler? failed = null;
            opened = (_, _) => { AccentColorHelper.AccentDiag($"WARM_OPENED {Path.GetFileName(file)}"); bitmap.ImageOpened -= opened; bitmap.ImageFailed -= failed; decoded.TrySetResult(true); };
            failed = (_, _) => { AccentColorHelper.AccentDiag($"WARM_FAILED {Path.GetFileName(file)}"); bitmap.ImageOpened -= opened; bitmap.ImageFailed -= failed; decoded.TrySetResult(true); };
            bitmap.ImageOpened += opened;
            bitmap.ImageFailed += failed;
            // 离屏绑定触发解码；1x1 透明不参与视觉，只借用 XAML 的解码管线。
            WarmupImage.Source = bitmap;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var delay = Task.Delay(1500, timeout.Token);
            await Task.WhenAny(decoded.Task, delay);
            timeout.Cancel();
            _ = delay.Exception;
            bitmap.ImageOpened -= opened;
            bitmap.ImageFailed -= failed;
            // 解码完成后立刻从离屏控件摘下，避免它长期持有这张图；图本身由缓存/主图持有。
            WarmupImage.Source = null;
            _warmedBitmaps.Add(bitmap);
        }
        catch
        {
            try { WarmupImage.Source = null; } catch { }
        }
        finally
        {
            _warmupLock.Release();
        }
        return bitmap;
    }

    // 标题层改为「下载到本地 + 解码完成后」再绑定，ImageEx 拿到的是内存中的 ImageSource，
    // 直接呈现、无网络请求、无 Loading 淡入，避免切到绝区零这类带独立标题层的版本图时"加载一下"。
    public ImageSource? ThemeImageSource { get; set => SetProperty(ref field, value); }

    public bool IsUpdateBackgroundRunning { get; set => SetProperty(ref field, value); }

    public ObservableCollection<GameBackgroundModel>? GameBackgrounds { get; set => SetProperty(ref field, value); }

    public GameBackgroundModel? CurrentGameBackground { get; set => SetProperty(ref field, value); }


    private string? _lastBackgroundUrl;

    private string? _lastBackgroundFile;

    // 底图解码完成信号：标题层需等底图真正显示后再叠加，避免小标题图先于大背景图蹦出。
    // 每次绑定底图时新建一个信号；ImageOpened/ImageFailed 触发即放行。
    private TaskCompletionSource<bool>? _backgroundDecodedSignal;


    private CancellationTokenSource? _updateCancelTokenSource;

    // 侧边栏取色世代：每次切换游戏递增；后台异步取色写色前校验，防止旧任务把颜色写到新界面。
    // 所有游戏（含终末地的本地背景分支）统一走这套校验，避免快速切换时冒出多个颜色。
    private int _colorGeneration;
    private GameId? _colorOwnerGameId;

    // 运行期背景缓存：同一进程内每个游戏首次加载后，把已解码的底图/标题层/列表留在内存，
    // 之后切回该游戏时直接套用，不再走网络请求与大图解码，消除"进度条 + 背景空窗 + 标题晚出现"。
    // 仅存于内存，重启进程即清空，因此版本更新后重新打开启动器仍会拉取最新背景。
    private sealed class BackgroundCache
    {
        public ImageSource? BackgroundImage;
        public ImageSource? ThemeImage;
        public string? BackgroundFile;
        public string? CustomBgPath;
        public ObservableCollection<GameBackgroundModel>? GameBackgrounds;
        public GameBackgroundModel? CurrentGameBackground;
    }
    private readonly Dictionary<string, BackgroundCache> _backgroundCache = new();

    // 缓存命中时套用；自定义背景文件发生变化（含视频背景）则判定缓存失效，走原流程。
    // gen/owner 是调用方进入流程时的世代快照：快速连续切换时，旧任务即便晚到也不能
    // 把已过期游戏的 ImageSource 套到当前界面（WinRT DependencyObject 跨状态串写会 failfast）。
    private bool TryApplyBackgroundCache(GameId gameId, int gen, GameId? owner)
    {
        if (!IsCurrentColorTask(owner, gen, CancellationToken.None))
        {
            return false;
        }
        if (!_backgroundCache.TryGetValue(gameId.ToString(), out var cache) || cache.BackgroundImage is null)
        {
            return false;
        }
        // 底图若不在常驻已解码层里（被 8 层上限淘汰等），走下方异步提交流程，
        // 绝不能先设标题、再等底图解码，否则标题会一瞬间叠在上一款游戏的背景上。
        string? cachedUri = (cache.BackgroundImage as BitmapImage)?.UriSource?.ToString();
        // 预加载缓存的热图从未走过 SwapBackgroundLayer，不在常驻层映射里；
        // 只要它是已离屏预热解码的热图，同样允许命中并同步提交显示。
        bool warmed = cache.BackgroundImage is BitmapImage warm && _warmedBitmaps.Contains(warm);
        if (!warmed && (cachedUri is null || !_readyBgUris.Contains(cachedUri) || !_decodedBgLayers.ContainsKey(cachedUri)))
        {
            return false;
        }
        bool hasCustom = BackgroundService.TryGetCustomBgFilePath(gameId, out string? customPath);
        string? currentCustom = hasCustom ? customPath : null;
        if (!string.Equals(cache.CustomBgPath, currentCustom, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (hasCustom && customPath is not null && BackgroundService.FileIsSupportedVideo(customPath))
        {
            return false;
        }
        AccentColorHelper.AccentDiag($"Cache HIT -> {gameId} (skip network/decode/progress)");
        // 缓存图全部是已解码的复用 BitmapImage，绑定即显示，没有"标题小图先解码"的竞态。
        // 直接同时设置底图与标题：绝不能先清空标题再延迟叠加 —— 快速切换时延迟任务的
        // 世代校验会把标题永久留在 null，且中间的 null 窗口会造成切换黑屏。
        BackgroundImageSource = cache.BackgroundImage;
        ThemeImageSource = cache.ThemeImage;
        GameBackgrounds = cache.GameBackgrounds;
        CurrentGameBackground = cache.CurrentGameBackground;
        _lastBackgroundFile = cache.BackgroundFile;
        return true;
    }

    private void StoreBackgroundCache(CancellationToken cancellationToken, int gen, GameId? owner)
    {
        if (cancellationToken.IsCancellationRequested || CurrentGameId is null || BackgroundImageSource is null)
        {
            return;
        }
        // 只缓存最新世代、当前归属游戏的完整结果，避免快速切换时旧任务把半成品写进字典。
        if (!IsCurrentColorTask(owner, gen, cancellationToken))
        {
            return;
        }
        if (BackgroundService.TryGetCustomBgFilePath(CurrentGameId, out string? customPath)
            && customPath is not null && BackgroundService.FileIsSupportedVideo(customPath))
        {
            return; // 自定义视频背景交给播放器，不做静态缓存
        }
        _backgroundCache[CurrentGameId.ToString()] = new BackgroundCache
        {
            BackgroundImage = BackgroundImageSource,
            ThemeImage = ThemeImageSource,
            BackgroundFile = _lastBackgroundFile,
            CustomBgPath = BackgroundService.TryGetCustomBgFilePath(CurrentGameId, out string? p) ? p : null,
            GameBackgrounds = GameBackgrounds,
            CurrentGameBackground = CurrentGameBackground,
        };
        AccentColorHelper.AccentDiag($"Cache STORE <- {CurrentGameId} gen={gen}");
    }

    // 取色专用缩放解码：平均色不依赖分辨率，缩到最长边 320 可把绝区零 2.3MB 大图的
    // 解码 + 逐像素采样从百万像素级降到万级，消除首次加载时全分辨率 BGRA8 解码造成的卡顿。
    // 注意：只用于取色；显示仍走全分辨率 new BitmapImage(Uri)，画面质量不受影响。
    // 若解码器不支持缩放（如未装 WebP 扩展）则回退全分辨率，保证取色不失效。
    private static async Task<SoftwareBitmap> DecodeForAccentAsync(BitmapDecoder decoder)
    {
        const uint maxSide = 320;
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
        if (scale >= 1.0)
        {
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }
        try
        {
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(w * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(h * scale)),
            };
            return await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        }
        catch
        {
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }
    }


    // 预加载：启动后把所有固定游戏的背景图/标题层提前下载、解码并建好 ImageSource 缓存，
    // 首次切到某游戏也能命中缓存，不必等网络下载 + 解码，消除"加载一下"。
    private CancellationTokenSource? _preloadCancellationTokenSource;

    /// <summary>
    /// 后台预加载所有固定游戏的静态背景到运行期缓存。
    /// 分层线程约束（前几轮崩溃都栽在跨线程 WinRT 对象上，务必遵守）：
    ///   1. 网络下载 / 文件读取 / BitmapDecoder 解码取色 → 线程池（纯数据对象，安全）；
    ///   2. new BitmapImage(Uri) 是 DependencyObject → 必须封送回 UI 线程创建；
    ///   3. 写 _backgroundCache 字典 → 也在 UI 线程，避免与切换流程并发写。
    /// 只预加载静态图；自定义背景/视频背景跳过（它们有自己的即时流程）。
    /// </summary>
    public async Task PreloadAllGameBackgroundsAsync()
    {
        CancellationTokenSource cts = new();
        _preloadCancellationTokenSource?.Cancel();
        _preloadCancellationTokenSource = cts;
        CancellationToken token = cts.Token;

        List<GameEntry> entries;
        try
        {
            entries = GameEntryService.GetPinnedEntries();
        }
        catch
        {
            return;
        }
        if (entries.Count == 0)
        {
            return;
        }

        // 等到首个游戏背景加载完成再预加载，避免和启动流程抢网络/解码资源。
        try
        {
            await Task.Delay(800, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Microsoft.UI.Dispatching.DispatcherQueue? dispatcher = this.DispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }

        foreach (GameEntry entry in entries)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            GameId gameId = new(entry.GameId, entry.GameBiz);
            string key = gameId.ToString();
            // 当前游戏 / 已缓存 / 自定义背景（含视频）都不重复预加载。
            if (string.Equals(key, CurrentGameId?.ToString(), StringComparison.Ordinal))
            {
                continue;
            }
            if (_backgroundCache.ContainsKey(key))
            {
                continue;
            }
            try
            {
                if (BackgroundService.TryGetCustomBgFilePath(gameId, out _))
                {
                    continue;
                }

                // 阶段 1：后台拿背景列表、下载图片到本地、解码取色（都不碰 UI 对象）。
                (List<GameBackgroundModel> models, GameBackgroundModel? selected) =
                    await _backgroundService.GetGameBackgroundsAsync(gameId, token).ConfigureAwait(false);
                if (selected is null || token.IsCancellationRequested)
                {
                    continue;
                }
                GameBackground gb = selected.GameBackground;
                string url = gb.Background?.Url;
                if (string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }
                // 优化：底图与标题层并行下载（绝区零这类双图版本图原本串行下载两段，
                // 缓存建立最慢）。并行后大图游戏的缓存更早就绪，切换时直接命中、无网络等待。
                string? themeUrl = gb.Theme?.Url;
                Task<string>? themeTask = string.IsNullOrWhiteSpace(themeUrl)
                    ? null
                    : _backgroundService.GetBackgroundFileAsync(themeUrl, token);
                string file = await _backgroundService.GetBackgroundFileAsync(url, token).ConfigureAwait(false);
                string? themeFile = null;
                if (themeTask is not null)
                {
                    try
                    {
                        themeFile = await themeTask.ConfigureAwait(false);
                    }
                    catch { }
                }
                if (token.IsCancellationRequested)
                {
                    return;
                }

                // 取色：解码器读像素，SoftwareBitmap 是数据对象，后台 using 及时释放安全。
                Color? color = null;
                try
                {
                    using var fs = File.OpenRead(file);
                    var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
                    using var bitmap = await DecodeForAccentAsync(decoder);
                    using BitmapBuffer bitmapBuffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
                    using IMemoryBufferReference memRef = bitmapBuffer.CreateReference();
                    memRef.As<AccentColorHelper.IMemoryBufferByteAccess>().GetBuffer(out nint ptr, out uint capacity);
                    color = AccentColorHelper.GetAccentColor(ptr, capacity, bitmap.PixelWidth, bitmap.PixelHeight);
                }
                catch { }

                string? colorHex = color?.ToHex();
                // GetAccentColor 会把原始平均亮度写进全局 _lastLuminance；foreach 串行执行，
                // 这里立即捕获并按游戏存档，供缓存命中时三键黑白判断使用（不能用全局过时值）。
                double luminance = color is not null ? AccentColorHelper.GetLastLuminance() : -1;
                bool hasVideo = selected.Type is 1; // 视频背景：静态底图/标题层仍可缓存，播放器流程即时接管。

                // 阶段 2：回到 UI 线程创建 BitmapImage 并写缓存。
                var storeDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dispatcher.TryEnqueue(async () =>
                {
                    try
                    {
                        if (!token.IsCancellationRequested && !_backgroundCache.ContainsKey(key))
                        {
                            // 定制：预加载时就把图解码成热图存入缓存，切换命中后绑定即显示、无空窗。
                            var warmBg = await CreateWarmBitmapImageAsync(file, token);
                            var warmTheme = themeFile is null ? null : await CreateWarmBitmapImageAsync(themeFile, token);
                            if (token.IsCancellationRequested)
                            {
                                return;
                            }
                            var cache = new BackgroundCache
                            {
                                BackgroundImage = warmBg,
                                ThemeImage = warmTheme,
                                BackgroundFile = file,
                                CustomBgPath = null,
                                GameBackgrounds = new(models),
                                CurrentGameBackground = selected,
                            };
                            _backgroundCache[key] = cache;
                            // 颜色与原始亮度都按游戏存好，切换瞬间即时染色 + 三键黑白判断。
                            if (!string.IsNullOrWhiteSpace(colorHex))
                            {
                                AppConfig.SetAccentColor(gameId, colorHex);
                            }
                            AppConfig.SetAccentLuminance(gameId, luminance);
                            AccentColorHelper.AccentDiag($"PRELOAD STORE <- {key} video={hasVideo} color={colorHex} lum={luminance:0}");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Preload cache store {game}", key);
                    }
                    finally
                    {
                        storeDone.TrySetResult();
                    }
                });
                await storeDone.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Preload background for {game}", key);
            }
        }
        AccentColorHelper.AccentDiag("PRELOAD DONE");
    }


    private bool IsCurrentColorTask(GameId? gameId, int generation, CancellationToken token)
    {
        return !token.IsCancellationRequested
            && generation == Volatile.Read(ref _colorGeneration)
            && string.Equals(gameId?.ToString(), _colorOwnerGameId?.ToString(), StringComparison.Ordinal);
    }

    // 定制：加载被取消后的底图兜底恢复。SetImageBackgroundAsync 开头 DisposeVideoResource
    // 会把 BackgroundImageSource 置空；若加载途中切走触发取消、又无人恢复，底图就永久是 null，
    // 露出 XAML 里的 SidebarAcrylicBrush 纯色（终末地自定义大图解码慢，最容易踩中，
    // 表现为“切游戏回到终末地抽卡页，背景变成整片土黄纯色”）。
    // 只在底图确实为 null 时恢复，绝不覆盖后续任务可能已经设好的新图。
    private void RestoreBackgroundAfterCancel(int gen, GameId? owner)
    {
        // 只有当前世代/当前游戏才允许兜底恢复：切走后的旧任务取消绝不能把上一张图顶到新界面上。
        if (BackgroundImageSource is not null || CurrentGameId is null
            || !IsCurrentColorTask(owner, gen, CancellationToken.None))
        {
            return;
        }
        try
        {
            // 优先复用该游戏已解码的热图，避免新建未预热的 BitmapImage 造成 0.1 秒串背景。
            if (_backgroundCache.TryGetValue(CurrentGameId.ToString(), out var cache) && cache.BackgroundImage is not null)
            {
                BackgroundImageSource = cache.BackgroundImage;
                AccentColorHelper.AccentDiag($"RestoreBackgroundAfterCancel -> {CurrentGameId} (cached warm image)");
                return;
            }
            string? file = BackgroundService.GetLastAppBackgroundFile(CurrentGameId);
            if (file is not null)
            {
                BackgroundImageSource = new BitmapImage(new Uri(file));
            }
            else
            {
                BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
            }
            AccentColorHelper.AccentDiag($"RestoreBackgroundAfterCancel -> {CurrentGameId} (avoid pure-color blank)");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Restore background after cancel");
        }
    }


    private CancellationToken RefreshCancellationToken()
    {
        _updateCancelTokenSource?.Cancel();
        _updateCancelTokenSource = new();
        return _updateCancelTokenSource.Token;
    }



    private void InitializeBackgroundImage()
    {
        try
        {
            var file = BackgroundService.GetLastAppBackgroundFile(CurrentGameId);
            if (file != null)
            {
                if (!BackgroundService.FileIsSupportedVideo(file))
                {
                    BackgroundImageSource = new BitmapImage(new Uri(file));
                    // 模糊壁纸链路已移除：界面 hover 用的是纯色蒙版，不再需要软件位图，
                    // 该链路在后台线程创建 SoftwareBitmapSource 会触发 combase failfast (0xc000027b)。
                }
                try
                {
                    // 优先用当前游戏缓存色，取不到再退回全局上次色
                    string? hex = AppConfig.GetAccentColor(CurrentGameId);
                    if (string.IsNullOrWhiteSpace(hex))
                    {
                        hex = AppConfig.AccentColor;
                    }
                    if (!string.IsNullOrWhiteSpace(hex))
                    {
                        AccentColorHelper.AccentDiag($"InitializeBackgroundImage -> {CurrentGameId} hex={hex}");
                        Color color = ColorHelper.ToColor(hex);
                        AccentColorHelper.ChangeAppAccentColor(color);
                    }
                }
                catch { }
            }
            else
            {
                BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize background image");
        }

        // 启动后触发一次全量预加载：把所有固定游戏的背景/标题层提前解码进缓存，
        // 让首次切换也能命中缓存、无"加载一下"。仅触发一次，失败不影响主流程。
        if (!_preloadTriggered)
        {
            _preloadTriggered = true;
            _ = PreloadAllGameBackgroundsAsync();
        }

    }

    private bool _preloadTriggered;


    public async Task UpdateBackgroundAsync()
    {
        CanvasDevice.GetSharedDevice().DeviceLost -= CanvasDevice_DeviceLost;
        CanvasDevice.GetSharedDevice().DeviceLost += CanvasDevice_DeviceLost;
        CancellationToken cancellationToken = RefreshCancellationToken();
        // 进入流程时锁定世代快照：缓存套用/存储只在本世代有效，快速切换时旧任务自动失效。
        int gen = Volatile.Read(ref _colorGeneration);
        GameId? owner = _colorOwnerGameId;
        try
        {
            if (CurrentGameId is null)
            {
                DisposeVideoResource();
                BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
                ThemeImageSource = null;
                return;
            }

            // 运行期缓存命中：直接套用已解码的背景/标题层与列表，跳过进度条、网络请求与大图解码。
            // 定制：自定义静态背景也走缓存（原来 !isCustomBg 把终末地这类自定义大图整类排除，
            // 每次切回都要重新下载+预热，背景慢半拍）。TryApplyBackgroundCache 内部已校验
            // 自定义路径是否变化、是否为视频背景，换图/视频仍会落回下方原流程，即时生效。
            if (TryApplyBackgroundCache(CurrentGameId, gen, owner))
            {
                // 缓存命中：底图和标题在 TryApplyBackgroundCache 内一次性设好，
                // 不再延迟叠加（延迟+世代校验会在快速切换时把标题永久留在 null、并造成黑屏）。
                IsUpdateBackgroundRunning = false;
                return;
            }

            IsUpdateBackgroundRunning = true;
            GameBackgrounds = null;
            CurrentGameBackground = null;
            ThemeImageSource = null;

            try
            {
                if (BackgroundService.TryGetCustomBgFilePath(CurrentGameId, out string? path))
                {
                    if (BackgroundService.FileIsSupportedVideo(path))
                    {
                        DisposeVideoResource();
                        StartMediaPlayer(path);
                        _lastBackgroundFile = path;
                    }
                    else
                    {
                        await SetImageBackgroundAsync(path, cancellationToken);
                    }
                    return;
                }
            }
            catch { }

            // 定制：移除官方的「1 秒快速超时 + 超时后用本地旧图顶上 + 二次完整加载」双流程。
            // 官方设计这段是为了视频背景先出静态图；但定制已把背景统一为静态图
            // （见 BackgroundService.GetGameBackgroundsAsync 内 model.Type = 0），
            // imageBeforeVideo 参数在本项目里已完全不起作用，两个分支执行路径相同。
            // 这段双流程剩下的唯一效果：大图游戏（绝区零底图 2.3MB）首次加载一旦超过 1 秒，
            // 就被超时掐断、先解码一遍旧图、再完整重来一遍，实测硬控一整秒且重复解码。
            // 改为单次完整加载即可；缓存命中路径已在上方提前 return，不受影响。
            await UpdateGameBackgroundAsync(true, cancellationToken);

        }
        catch (OperationCanceledException)
        {
            // 定制：切游戏（尤其终末地自定义大图）若在新图解码途中被取消，
            // SetImageBackgroundAsync 内的 DisposeVideoResource 已把 BackgroundImageSource 置空，
            // 若此处直接吞掉，底图会永久停在 null → 露出兜底纯色（终末地抽卡页整片土黄）。
            // 这里立即用本地缓存图把底图恢复回来，保证任何取消路径都有图垫底。
            RestoreBackgroundAfterCancel(gen, owner);
        }
        catch (COMException ex) when (ex.HResult == -2003292277)
        {
            // 0x88982F8B
            if (Path.GetExtension(_lastBackgroundUrl)?.StartsWith(".webp", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning,
                                                      Lang.AppBackground_ImageDecodingFailed,
                                                      Lang.AppBackground_PleaseInstallTheWebPImageExtension,
                                                      Lang.SettingPage_Download,
                                                      async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9pg2dk419drg")));
            }
            else
            {
                InAppToast.MainWindow?.Warning(Lang.AppBackground_ImageDecodingFailed);
            }
            _logger.LogError(ex, "Cannot decode image: '{path}'", _lastBackgroundUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update background image");
            try
            {
                if (BackgroundService.GetFallbackBackgroundImage() is string path)
                {
                    await SetImageBackgroundAsync(path, cancellationToken);
                }
                else
                {
                    BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
                }
            }
            catch (Exception)
            {
                BackgroundImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Image/UI_CutScene_1130320101A.png"));
            }
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsUpdateBackgroundRunning = false;
                // 定制：自定义静态背景也要写入缓存（原来只认版本图 CurrentGameBackground，
                // 导致终末地这类自定义大图永远进不了缓存、每次切回都重新下载+预热、背景慢半拍）。
                // 版本图要求列表与选中项就位；自定义背景无列表，只要底图就位即可。
                // StoreBackgroundCache 内部已排除视频背景与过期世代，安全。
                bool versionFlowReady = CurrentGameBackground is not null;
                bool customFlowReady = BackgroundService.TryGetCustomBgFilePath(CurrentGameId, out _);
                if (BackgroundImageSource is not null && !IsVideoPlaying && (versionFlowReady || customFlowReady))
                {
                    StoreBackgroundCache(cancellationToken, gen, owner);
                }
            }
            // 定制兜底：静态背景流程走完（含被取消）后若底图仍为空，立即恢复本地缓存图，
            // 杜绝露出 XAML 的 SidebarAcrylicBrush 纯色（终末地自定义大图切回时的整片土黄）。
            // 视频背景由播放器逐帧提供 CanvasImageSource，初始为 null 属正常，不在此列。
            if (!IsVideoPlaying && BackgroundImageSource is null)
            {
                RestoreBackgroundAfterCancel(gen, owner);
            }
        }
    }


    private async Task UpdateGameBackgroundAsync(bool imageBeforeVideo, CancellationToken cancellationToken)
    {
        (var models, var selected) = await _backgroundService.GetGameBackgroundsAsync(CurrentGameId, cancellationToken);
        GameBackgrounds = new(models);
        if (selected is not null)
        {
            if (selected.Type is 1 && selected.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO)
            {
                if (imageBeforeVideo)
                {
                    _lastBackgroundUrl = selected.GameBackground.Background.Url;
                    await SetImageBackgroundAsync(selected.GameBackground, cancellationToken);
                }
                _lastBackgroundUrl = selected.GameBackground.Video.Url;
                await SetVideoBackgroundAsync(selected.GameBackground, cancellationToken);
            }
            else
            {
                _lastBackgroundUrl = selected.GameBackground.Background.Url;
                await SetImageBackgroundAsync(selected.GameBackground, cancellationToken);
            }
        }
        else
        {
            string? fallback = BackgroundService.GetFallbackBackgroundImage();
            if (fallback is not null)
            {
                await SetImageBackgroundAsync(fallback, cancellationToken);
            }
        }
        CurrentGameBackground = selected;
        SaveGameBackgroundSetting();
    }


    private async Task SetImageBackgroundAsync(GameBackground gameBackground, CancellationToken cancellationToken = default)
    {
        CancellationToken token = cancellationToken.CanBeCanceled ? cancellationToken : RefreshCancellationToken();
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = true;
            }
            // 优化：绝区零等游戏的版本图是「底图(2.3MB) + 独立标题层」两张图，原流程串行下载
            // （先底图、取色、等解码、再下标题层），切过去要等两段网络 + 一段解码。
            // 这里让标题层下载与底图下载并行发起，等底图显示时标题层通常已就位，削减一整段网络等待。
            string? themeUrl = gameBackground.Theme?.Url;
            Task<string>? themeDownload = string.IsNullOrWhiteSpace(themeUrl)
                ? null
                : _backgroundService.GetBackgroundFileAsync(themeUrl, token);
            string file = await _backgroundService.GetBackgroundFileAsync(gameBackground.Background.Url, token);
            await SetImageBackgroundAsync(file, token);
            // 等底图 ImageEx 真正解码显示后再叠加标题层，避免"标题小图先蹦出、背景大图后到"。
            // 超时兜底：解码事件因异常未触发时也要放行，绝不让标题层永久不显示。
            await WaitForBackgroundDecodedAsync(token);
            await SetThemeImageAsync(gameBackground, token, themeDownload);
        }
        finally
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = false;
            }
        }
    }


    /// <summary>
    /// 等底图常驻层真正提交显示后再绑定标题层。超时 2.5 秒兜底（与层交换兜底一致），避免异常导致标题层永久空缺。
    /// 快速切换时新任务会取消旧令牌，旧等待立即放行，由 SetThemeImageAsync 内的世代校验拦截过期写入。
    /// </summary>
    private async Task WaitForBackgroundDecodedAsync(CancellationToken cancellationToken)
    {
        var signal = _backgroundDecodedSignal;
        if (signal is null || signal.Task.IsCompleted)
        {
            return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(2500, timeout.Token);
        await Task.WhenAny(signal.Task, delay);
        timeout.Cancel();
        _ = delay.Exception; // 观察取消产生的异常，避免 UnobservedTaskException
    }


    private async Task SetImageBackgroundAsync(string file, CancellationToken cancellationToken)
    {
        // 进入时锁定取色世代与归属游戏快照，写色前校验；旧世代/非当前游戏任务一律不写。
        int gen = Volatile.Read(ref _colorGeneration);
        GameId? owner = _colorOwnerGameId;
        if (_lastBackgroundFile == file)
        {
            // 只有该文件对应的底图确实已是当前可见层时才跳过；
            // 否则（中途被其他任务改过可见层）必须重新绑定，避免一直停在上一款游戏的背景。
            if (Uri.TryCreate(file, UriKind.Absolute, out Uri? fileUri))
            {
                string fileUriText = fileUri.ToString();
                string? visibleUri = (_visibleBgLayer?.Source as BitmapImage)?.UriSource?.ToString();
                if (string.Equals(visibleUri, fileUriText, StringComparison.OrdinalIgnoreCase)
                    && _decodedBgLayers.TryGetValue(fileUriText, out Image? shownLayer)
                    && ReferenceEquals(shownLayer, _visibleBgLayer))
                {
                    return;
                }
            }
        }
        // 根治纯色空窗（录屏证实：顶部快速切游戏时每次都先闪一段随主题色变化的纯色）：
        // 旧实现一进来就 DisposeVideoResource() 把主图 Source 清成 null，再 await 离屏预热，
        // 这段 await 期间主图空着 → 露出 XAML 底层 SidebarAcrylicBrush 纯色矩形。
        // 改为「先预热、后替换」：预热期间主图继续显示旧图；被取消时主图也仍是旧图，不空窗。
        if (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        // 显示源用本地文件 URI 的 BitmapImage —— 这是原版 InitializeBackgroundImage 一直在用、
        // 从不崩溃的方式：图片生命周期完全由 XAML 框架管理，既有缓存复用安全，也不涉及
        // 手动跨线程释放(SoftwareBitmapSource 终结器 failfast)或 SetSourceAsync 回调 failfast。
        // 之前 SetSourceAsync(流) 版在启动绑定线程上崩溃(combase 0xc000027b)，改回 URI 方式。
        // 新建底图并订阅解码完成信号：ImageOpened 在 UI 线程触发，供标题层等待，
        // 保证视觉顺序永远是"背景先、标题后叠加"，不受两图解码快慢影响。
        // 定制：先离屏解码成热图再绑定主图，消除切游戏时 0.1 秒解码空窗（串背景/闪/不及时）。
        var backgroundBitmap = await CreateWarmBitmapImageAsync(file, cancellationToken);
        // 预热可能等待锁或解码：完成后必须再验一次归属世代，
        // 否则切到别的游戏后，旧任务的底图会有一瞬间顶掉新游戏画面。
        if (!IsCurrentColorTask(owner, gen, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException();
        }
        // 预热完成后，在同一个 UI 同步块里先停旧视频、再立刻把热图设给主图。
        // DisposeVideoResource 内部虽会把 BackgroundImageSource 置 null，但紧接着同步设回热图，
        // 中间没有 await、XAML 来不及渲染那个 null 中间态，因此不会再露出兜底纯色。
        DisposeVideoResource();
        // 标题层等待「底图常驻层提交」信号（见 SwapBackgroundLayer.commit），而不是已预热图的 ImageOpened。
        _backgroundDecodedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        BackgroundImageSource = backgroundBitmap;

        // 取色单独走解码器读像素；SoftwareBitmap 是数据对象（非 XAML DependencyObject），
        // 在 UI 线程用 using 及时释放安全，不会触发跨 apartment 终结器问题。
        Color? color;
        using (var fs = File.OpenRead(file))
        {
            var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
            using var bitmap = await DecodeForAccentAsync(decoder);
            using BitmapBuffer bitmapBuffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
            using IMemoryBufferReference memoryBufferReference = bitmapBuffer.CreateReference();
            memoryBufferReference.As<AccentColorHelper.IMemoryBufferByteAccess>().GetBuffer(out nint bufferPtr, out uint capacity);
            color = AccentColorHelper.GetAccentColor(bufferPtr, capacity, bitmap.PixelWidth, bitmap.PixelHeight);
        }
        // 快速来回切换时旧任务会晚于新任务完成取色：取色是同步的、期间可能被新切换取消，
        // 写入前再校验一次令牌，避免过期颜色覆盖当前界面的强调色（侧边栏闪旧色的来源之一）。
        if (cancellationToken.IsCancellationRequested || !IsCurrentColorTask(owner, gen, cancellationToken))
        {
            AccentColorHelper.AccentDiag($"SetImageBackgroundAsync {CurrentGameId} SKIPPED(canceled/stale) file={Path.GetFileName(file)} gen={gen} owner={owner}");
            return;
        }
        AccentColorHelper.AccentDiag($"SetImageBackgroundAsync {CurrentGameId} WRITE file={Path.GetFileName(file)} color={color?.ToHex()} gen={gen}");
        AccentColorHelper.ChangeAppAccentColor(color);
        AppConfig.AccentColor = color?.ToHex();
        // 按游戏缓存，供下次切换瞬间即时染色（不等背景图解码）
        AppConfig.SetAccentColor(CurrentGameId, color?.ToHex());
        // 按游戏缓存原始亮度：缓存命中时三键黑白据此判断，不再用全局过时的 _lastLuminance。
        AppConfig.SetAccentLuminance(CurrentGameId, AccentColorHelper.GetLastLuminance());
        _lastBackgroundFile = file;
        AppConfig.SetBg(CurrentGameId, Path.GetFileName(file));

        // 模糊壁纸链路已移除：标题栏 hover 用纯色蒙版，不再生成软件位图。
        // 原实现在 async void continuation 里创建 SoftwareBitmapSource 并跨线程发送，
        // 触发 WinRT RoFailFast (combase 0xc000027b)，导致切游戏后闪退。
    }


    /// <summary>
    /// 标题层（带版本标题的叠加图）走本地缓存下载 + 解码完成后再绑定。
    /// 原逻辑直接把网络 Url 绑给 ImageEx，切到绝区零这类「底图 + 独立标题层」的版本图时
    /// 每次都要重新请求网络、经历 Loading（透明度 0）才显示，表现为"加载一下"。
    /// 这里改为和底图一致：下载到本地缓存、解码成 SoftwareBitmapSource 后直接呈现。
    /// </summary>
    private async Task SetThemeImageAsync(GameBackground gameBackground, CancellationToken cancellationToken, Task<string>? prefetchedDownload = null)
    {
        // 进入时锁定取色/界面世代快照，写标题层前校验，防止快速切换时旧标题层覆盖新界面。
        int gen = Volatile.Read(ref _colorGeneration);
        GameId? owner = _colorOwnerGameId;
        string? url = gameBackground.Theme?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            prefetchedDownload = null; // 无标题层时无需等待可能的下载任务
            if (IsCurrentColorTask(owner, gen, cancellationToken))
            {
                ThemeImageSource = null;
            }
            return;
        }
        try
        {
            // 标题层若已与底图并行下载，直接取结果，避免二次走 GetBackgroundFileAsync。
            string file = prefetchedDownload is not null
                ? await prefetchedDownload
                : await _backgroundService.GetBackgroundFileAsync(url, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (cancellationToken.IsCancellationRequested || !IsCurrentColorTask(owner, gen, cancellationToken))
            {
                return;
            }
            // 标题层同样预热解码成热图，和底图一起即时呈现，避免切游戏时标题晚蹦出。
            var themeBitmap = await CreateWarmBitmapImageAsync(file, cancellationToken);
            // 预热期间可能已经切到另一个游戏：写标题层前必须再验一次世代与归属，
            // 否则旧游戏的标题层会有一瞬间叠到新游戏背景上。
            if (cancellationToken.IsCancellationRequested || !IsCurrentColorTask(owner, gen, cancellationToken))
            {
                return;
            }
            ThemeImageSource = themeBitmap;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Set theme image: '{url}'", url);
        }
    }


    /// <summary>
    /// 解码壁纸 → 缩略 → 纯 C# 盒式模糊 → 广播。全程只用 BitmapDecoder/SoftwareBitmap（项目已大量使用，不会被 trimming 裁掉），
    /// 不依赖任何 Win2D effect / CanvasDrawingSession API。任何异常都吞掉，绝不影响背景加载。
    /// </summary>
    // 该链路已停用：标题栏 hover 用纯色蒙版（见 MainWindow.xaml 的 CaptionMinBlur），
    // BlurredWallpaper 属性无任何 XAML 绑定。原实现在 async void continuation 里创建
    // SoftwareBitmapSource 并跨线程 Send，触发 WinRT RoFailFast (combase 0xc000027b) 闪退。
    // 保留空实现仅为兼容调用点，不做任何图像/COM 操作。
    private Task TrySendBlurredWallpaperAsync(string file, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }


    /// <summary>
    /// 原地对 BGRA8 像素做可分离盒式模糊（水平 + 垂直），多次叠加逼近高斯。
    /// 纯托管实现，不依赖任何 Win2D effect 类型。
    /// </summary>
    private static void BlurBox(byte[] pixels, int width, int height, int radius, int passes)
    {
        int bpp = 4;
        var temp = new byte[pixels.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            // 水平方向滑动平均
            for (int y = 0; y < height; y++)
            {
                int row = y * width * bpp;
                int[] sum = new int[bpp];
                int count = 0;
                for (int x = -radius; x <= radius; x++)
                {
                    int sx = Math.Clamp(x, 0, width - 1);
                    int p = row + sx * bpp;
                    for (int c = 0; c < bpp; c++) sum[c] += pixels[p + c];
                    count++;
                }
                for (int x = 0; x < width; x++)
                {
                    int p = row + x * bpp;
                    for (int c = 0; c < bpp; c++) temp[p + c] = (byte)(sum[c] / count);
                    int outX = x - radius;
                    int inX = x + radius + 1;
                    int po = row + Math.Clamp(outX, 0, width - 1) * bpp;
                    int pi = row + Math.Clamp(inX, 0, width - 1) * bpp;
                    for (int c = 0; c < bpp; c++) sum[c] += pixels[pi + c] - pixels[po + c];
                }
            }
            // 垂直方向滑动平均
            for (int x = 0; x < width; x++)
            {
                int[] sum = new int[bpp];
                int count = 0;
                for (int y = -radius; y <= radius; y++)
                {
                    int sy = Math.Clamp(y, 0, height - 1);
                    int p = sy * width * bpp + x * bpp;
                    for (int c = 0; c < bpp; c++) sum[c] += temp[p + c];
                    count++;
                }
                for (int y = 0; y < height; y++)
                {
                    int p = y * width * bpp + x * bpp;
                    for (int c = 0; c < bpp; c++) pixels[p + c] = (byte)(sum[c] / count);
                    int outY = y - radius;
                    int inY = y + radius + 1;
                    int po = Math.Clamp(outY, 0, height - 1) * width * bpp + x * bpp;
                    int pi = Math.Clamp(inY, 0, height - 1) * width * bpp + x * bpp;
                    for (int c = 0; c < bpp; c++) sum[c] += temp[pi + c] - temp[po + c];
                }
            }
        }
    }


    private async Task SetVideoBackgroundAsync(GameBackground gameBackground, CancellationToken cancellationToken = default)
    {
        CancellationToken token = cancellationToken.CanBeCanceled ? cancellationToken : RefreshCancellationToken();
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = true;
            }
            string filePath = await _backgroundService.GetBackgroundFileAsync(gameBackground.Video.Url, token);
            if (_lastBackgroundFile == filePath)
            {
                return;
            }
            // 同步静态图分支的并行优化：标题层下载与底图取色并行发起，
            // 避免「下视频 → 解码取色 → 再下标题」的串行等待。
            string? themeUrl = gameBackground.Theme?.Url;
            Task<string>? themeDownload = string.IsNullOrWhiteSpace(themeUrl)
                ? null
                : _backgroundService.GetBackgroundFileAsync(themeUrl, token);
            DisposeVideoResource();
            StartMediaPlayer(filePath);
            await ChangeAccentColorToImageFileAsync(gameBackground.Background.Url, token);
            await SetThemeImageAsync(gameBackground, token, themeDownload);
            _lastBackgroundFile = filePath;
        }
        finally
        {
            if (!cancellationToken.CanBeCanceled)
            {
                IsUpdateBackgroundRunning = false;
            }
        }

    }


    private void SaveGameBackgroundSetting()
    {
        if (GameBackgrounds != null && CurrentGameBackground != null)
        {
            int index = GameBackgrounds.IndexOf(CurrentGameBackground);
            if (index >= 0)
            {
                string content = $"{index};{string.Join(';', GameBackgrounds.Select(x => $"{x.Id},{x.Type}"))}";
                AppConfig.SetGameBackground(CurrentGameId, content);
            }
        }
        else
        {
            AppConfig.SetGameBackground(CurrentGameId, null);
        }
    }


    private void CanvasDevice_DeviceLost(CanvasDevice sender, object args)
    {
        try
        {
            sender.DeviceLost -= CanvasDevice_DeviceLost;
            _logger.LogWarning("Canvas device lost ({reason})", sender.GetDeviceLostReason());
            DispatcherQueue?.TryEnqueue(() =>
            {
                _lastBackgroundUrl = null;
                _lastBackgroundFile = null;
                _ = UpdateBackgroundAsync();

            });
        }
        catch { }
    }


    #region Video


    private MediaPlayer? _mediaPlayer;

    private CanvasRenderTarget? _videoSurface;

    private CanvasImageSource? _videoImageSource;

    private SemaphoreSlim _videoSemaphore = new SemaphoreSlim(1, 1);

    public bool IsVideoPlaying { get; set => SetProperty(ref field, value); }

    public int VideoBgVolume
    {
        get; set
        {
            if (SetProperty(ref field, value))
            {
                _mediaPlayer?.Volume = Math.Clamp(value / 100.0, 0, 1);
                AppConfig.VideoBgVolume = value;
            }
        }
    } = Math.Clamp(AppConfig.VideoBgVolume, 0, 100);


    public async void PlayPauseVideo()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            if (CurrentGameBackground.GameBackground.Type is not GameBackground.BACKGROUND_TYPE_VIDEO)
            {
                return;
            }
            CurrentGameBackground.Type = CurrentGameBackground.Type is 1 ? 0 : 1;
            SaveGameBackgroundSetting();
            if (CurrentGameBackground.Type is 1)
            {
                await SetVideoBackgroundAsync(CurrentGameBackground.GameBackground);
            }
            else
            {
                await SetImageBackgroundAsync(CurrentGameBackground.GameBackground);
            }
        }
        catch { }
    }


    private void StartMediaPlayer(string file)
    {
        if (Path.GetExtension(file).Equals(".webm", StringComparison.OrdinalIgnoreCase))
        {
            bool decoderInstalled = VP9Helper.IsVP9DecoderInstalled();
            bool vp8 = VP9Helper.IsVP8VideoFile(file);
            if (vp8)
            {
                if (!decoderInstalled)
                {
                    _needToInstallVp9VideoExtension = true;
                }
            }
            else
            {
                bool highProfileOrRgb = VP9Helper.IsVP9HighProfileOrRGB(file);
                if (!decoderInstalled || highProfileOrRgb)
                {
                    VP9Helper.RegisterVP9Decoder(true);
                }
                if (!decoderInstalled && !highProfileOrRgb)
                {
                    SuggestToInstallVP9Decoder();
                }
            }
        }
        VP9Helper.RegisterVorbisDecoder();
        _mediaPlayer = new MediaPlayer
        {
            IsLoopingEnabled = true,
            Volume = VideoBgVolume / 100.0,
            IsMuted = false,
            IsVideoFrameServerEnabled = true,
            Source = MediaSource.CreateFromUri(new Uri(file)),
        };
        _mediaPlayer.CommandManager.IsEnabled = false;
        _mediaPlayer.SystemMediaTransportControls.IsEnabled = false;
        _mediaPlayer.VideoFrameAvailable += MediaPlayer_VideoFrameAvailable;
        _mediaPlayer.MediaFailed += MediaPlayer_MediaFailed;
        _mediaPlayer.Play();
        IsVideoPlaying = true;
    }


    private bool _needToInstallVp9VideoExtension;


    private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        _logger.LogError(args.ExtendedErrorCode, "Media player failed.");
        if (_needToInstallVp9VideoExtension)
        {
            InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning, null, Lang.AppBackground_VideoDecodingFailedPleaseInstallTheVP9VideoExtensions, Lang.SettingPage_Download, async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9n4d0msmp0pt")));
            _needToInstallVp9VideoExtension = false;
        }
        else
        {
            InAppToast.MainWindow?.Warning(Lang.AppBackground_VideoDecodingFailed);
        }

        DispatcherQueue?.TryEnqueue(async () =>
        {
            if (!ReferenceEquals(sender, _mediaPlayer))
            {
                return;
            }
            try
            {
                if (CurrentGameBackground is not null)
                {
                    CurrentGameBackground.Type = 0;
                    SaveGameBackgroundSetting();
                    await SetImageBackgroundAsync(CurrentGameBackground.GameBackground);
                }
                else
                {
                    DisposeVideoResource();
                }
            }
            catch { }
        });
    }


    private void MediaPlayer_VideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (!_videoSemaphore.Wait(0))
        {
            return;
        }
        bool queue = DispatcherQueue?.TryEnqueue(() =>
        {
            try
            {
                if (!ReferenceEquals(sender, _mediaPlayer))
                {
                    return;
                }
                if (_videoSurface is null || _videoImageSource is null)
                {
                    _videoSurface?.Dispose();
                    int width = (int)sender.PlaybackSession.NaturalVideoWidth;
                    int height = (int)sender.PlaybackSession.NaturalVideoHeight;
                    _videoSurface = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), width, height, 96);
                    _videoImageSource = new CanvasImageSource(CanvasDevice.GetSharedDevice(), width, height, 96);
                    BackgroundImageSource = _videoImageSource;
                }
                sender.CopyFrameToVideoSurface(_videoSurface);
                using var ds = _videoImageSource.CreateDrawingSession(Microsoft.UI.Colors.Transparent);
                ds.DrawImage(_videoSurface);
            }
            catch { }
            finally
            {
                _videoSemaphore.Release();
            }
        }) ?? false;
        if (!queue)
        {
            _videoSemaphore.Release();
        }
    }


    private async Task ChangeAccentColorToImageFileAsync(string url, CancellationToken cancellationToken = default)
    {
        int gen = Volatile.Read(ref _colorGeneration);
        GameId? owner = _colorOwnerGameId;
        try
        {
            Color? color = await Task.Run(async () =>
            {
                string filePath = await _backgroundService.GetBackgroundFileAsync(url, cancellationToken);
                using var fs = File.OpenRead(filePath);
                var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
                var pixelData = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                Color? color = AccentColorHelper.GetAccentColor(pixelData.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
                return color;
            });
            if (cancellationToken.IsCancellationRequested || !IsCurrentColorTask(owner, gen, cancellationToken))
            {
                AccentColorHelper.AccentDiag($"ChangeAccentColorToImageFileAsync {CurrentGameId} SKIPPED(canceled/stale) gen={gen} owner={owner}");
                return;
            }
            if (color is not null)
            {
                AccentColorHelper.AccentDiag($"ChangeAccentColorToImageFileAsync {CurrentGameId} WRITE color={color?.ToHex()} gen={gen}");
                AccentColorHelper.ChangeAppAccentColor(color);
                AppConfig.AccentColor = color?.ToHex();
                AppConfig.SetAccentColor(CurrentGameId, color?.ToHex());
                AppConfig.SetAccentLuminance(CurrentGameId, AccentColorHelper.GetLastLuminance());
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Prepare video overlay image");
        }
    }


    private void DisposeVideoResource()
    {
        _mediaPlayer?.MediaFailed -= MediaPlayer_MediaFailed;
        _mediaPlayer?.VideoFrameAvailable -= MediaPlayer_VideoFrameAvailable;
        _mediaPlayer?.Dispose();
        _mediaPlayer = null;
        _videoSurface?.Dispose();
        _videoSurface = null;
        _videoImageSource = null;
        VP9Helper.UnregisterVP9Decoder(true);
        VP9Helper.UnregisterVorbisDecoder();
        IsVideoPlaying = false;
        BackgroundImageSource = null;
    }


    #endregion


    public async Task ChangeCurrentBackgroundIndexAsync(int value)
    {
        try
        {
            if (GameBackgrounds is null)
            {
                return;
            }
            if (value < 0 || value >= GameBackgrounds.Count)
            {
                return;
            }
            GameBackgroundModel model = GameBackgrounds[value];
            if (CurrentGameBackground == model)
            {
                return;
            }
            if (model.Type is 1)
            {
                await SetVideoBackgroundAsync(model.GameBackground);
            }
            else
            {
                await SetImageBackgroundAsync(model.GameBackground);
            }
            CurrentGameBackground = model;
            SaveGameBackgroundSetting();
            // 同步运行期缓存：手动换圆点后切走再切回，应看到本次选择的图。
            StoreBackgroundCache(CancellationToken.None, Volatile.Read(ref _colorGeneration), _colorOwnerGameId);
        }
        catch { }
    }



    private void OnMainWindowStateChanged(object _, MainWindowStateChangedMessage message)
    {
        try
        {
            if (_mediaPlayer is not null)
            {
                var state = _mediaPlayer.PlaybackSession.PlaybackState;
                if (message.Activate && state is not MediaPlaybackState.Playing)
                {
                    _mediaPlayer.Play();
                }
                else if (message.Hide || message.SessionLock)
                {
                    _mediaPlayer.Pause();
                }
            }
        }
        catch { }
    }



    public async Task CopyCurrentBackgroundAsync()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            string path;
            if (CurrentGameBackground.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO && IsVideoPlaying)
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Video.Url);
            }
            else
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Background.Url);
            }
            var file = await StorageFile.GetFileFromPathAsync(path);
            ClipboardHelper.SetStorageItems(DataPackageOperation.Copy, file);
            InAppToast.MainWindow?.Information(Lang.Common_CopiedToClipboard);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Copy current background image {GameId}", CurrentGameId);
        }
    }



    public async Task SaveCurrentBackgroundAsync()
    {
        try
        {
            if (CurrentGameBackground is null)
            {
                return;
            }
            string path;
            if (CurrentGameBackground.GameBackground.Type is GameBackground.BACKGROUND_TYPE_VIDEO && IsVideoPlaying)
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Video.Url);
            }
            else
            {
                path = await _backgroundService.GetBackgroundFileAsync(CurrentGameBackground.GameBackground.Background.Url);
            }
            var savePath = await FileDialogHelper.OpenSaveFileDialogAsync(this.XamlRoot, Path.GetFileName(path));
            if (!string.IsNullOrWhiteSpace(savePath))
            {
                File.Copy(path, savePath, true);
                var file = await StorageFile.GetFileFromPathAsync(savePath);
                var options = new FolderLauncherOptions();
                options.ItemsToSelect.Add(file);
                await Launcher.LaunchFolderAsync(await file.GetParentAsync(), options);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Save as current background image {GameId}", CurrentGameId);
        }
    }



    private bool _vp9DecoderSuggested;


    private void SuggestToInstallVP9Decoder()
    {
        if (!_vp9DecoderSuggested)
        {
            InAppToast.MainWindow?.ShowWithButton(InfoBarSeverity.Warning, null, Lang.ItIsRecommendedToInstallTheVP9VideoExtensionsToReduceCPUUsage, Lang.SettingPage_Download, async () => await Launcher.LaunchUriAsync(new("https://apps.microsoft.com/detail/9n4d0msmp0pt")));
            _vp9DecoderSuggested = true;
        }
    }


}
