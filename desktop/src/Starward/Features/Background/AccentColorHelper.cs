using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;
using Windows.UI;
using WinRT;

namespace Starward.Features.Background;

internal static class AccentColorHelper
{

    // 原始平均色的感知亮度（取色时一并算出）。提饱和后的强调色 V 对蓝色系偏高，
    // 不适合判断背景明暗；用感知亮度（Rec.709）判断深浅更贴近肉眼，供标题栏三键切换黑白。
    private static double _lastLuminance = -1;

    public static double GetLastLuminance() => _lastLuminance;

    // 当前生效的强调色。切走游戏启动页后按钮会退订消息，切回来时靠这里主动补染一次，
    // 补上离开期间错过的取色消息。缓存命中与重新取色两条路径都会更新它。
    private static Color? _currentAccentColor;

    public static Color? GetCurrentAccentColor() => _currentAccentColor;


    public static unsafe Color? GetAccentColor(byte[] bgra, int width, int height)
    {
        if (bgra.Length % 4 == 0)
        {
            fixed (byte* ptr = bgra)
            {
                return GetAccentColorInternal(ptr, width, height);
            }
        }
        return null;
    }




    public static unsafe Color? GetAccentColor(IBuffer buffer, int width, int height)
    {
        int length = (int)buffer.Length;
        if (length > 0 && length % 4 == 0)
        {
            if (buffer.As<IBufferByteAccess>().Buffer(out nint ptr) == 0)
            {
                return GetAccentColorInternal((void*)ptr, width, height);
            }
        }
        return null;
    }



    public static unsafe Color? GetAccentColor(nint bufferPtr, uint capacity, int width, int height)
    {
        if (capacity > 0 && capacity % 4 == 0)
        {
            return GetAccentColorInternal((void*)bufferPtr, width, height);
        }
        return null;
    }




    private static unsafe Color? GetAccentColorInternal(void* bgra, int width, int height)
    {
        try
        {
            const int step = 4;
            int startX = width / 3;
            uint* basePtr = (uint*)bgra;
            long b = 0, g = 0, r = 0, count = 0;
            for (int y = 0; y < height; y += step)
            {
                uint* p = basePtr + (long)y * width + startX;
                for (int x = startX; x < width; x += step)
                {
                    Bgra32 pixel = Unsafe.AsRef<Bgra32>(p);
                    b += pixel.B;
                    g += pixel.G;
                    r += pixel.R;
                    count++;
                    p += step;
                }
            }

            if (count == 0)
            {
                return null;
            }

            Unsafe.SkipInit(out Color color);
            color.B = (byte)(b / count);
            color.G = (byte)(g / count);
            color.R = (byte)(r / count);
            color.A = 255;

            // 记录原始平均色的感知亮度（0~255），用于判断背景深浅
            _lastLuminance = 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;

            HsvColor hsv = color.ToHsv();
            return CommunityToolkit.WinUI.Helpers.ColorHelper.FromHsv(hsv.H, 0.5, hsv.V);
        }
        catch { }
        return null;
    }




    private static Color ColorMix(Color input, Color blend, double percent)
    {
        return Color.FromArgb(255,
                              (byte)(input.R * percent + blend.R * (1 - percent)),
                              (byte)(input.G * percent + blend.G * (1 - percent)),
                              (byte)(input.B * percent + blend.B * (1 - percent)));
    }


    /// <summary>
    /// 开始游戏按钮的填充色。官方原版按钮用系统画刷 AccentFillColorDefaultBrush，
    /// 它是取色经 SystemAccentColorLight3 派生（原色 40% + 白 60%）后的亮色阶，
    /// 所以观感比原始取色浅。这里用同源 ColorMix 复刻该派生，避免直接塞原实色偏深。
    /// 取色算法本身（FromHsv(hsv.H, 0.5, hsv.V)）与官方完全一致，未改动。
    /// </summary>
    public static Color GetButtonFillColor(Color color)
    {
        return ColorMix(color, Microsoft.UI.Colors.White, 0.4);
    }



    /// <summary>
    /// 同步写顶层 Resources 与 Light/Dark 主题字典，使 ThemeResource 绑定自动刷新，
    /// 不再依赖切换 RequestedTheme 的 hack（后者在快速切换时会造成闪色/透明）。
    /// </summary>
    private static void SetAccentResource(string key, Color value)
    {
        if (Application.Current is null)
        {
            return;
        }
        var resources = Application.Current.Resources;
        resources[key] = value;
        try
        {
            var themes = resources.ThemeDictionaries;
            if (themes.TryGetValue("Light", out var lightObj) && lightObj is ResourceDictionary light)
            {
                light[key] = value;
            }
            if (themes.TryGetValue("Dark", out var darkObj) && darkObj is ResourceDictionary dark)
            {
                dark[key] = value;
            }
        }
        catch { }
    }


    /// <summary>
    /// 直接给共享画刷实例写 TintColor，让侧边栏立即换色。
    /// ThemeResource 绑定只在“主题切换”时重新求值，不会响应运行时对主题字典的修改，
    /// 所以只写 SystemAccentColor 资源不足以让画刷更新（表现为快速切换时颜色跟不上、
    /// 甚至一直停在 XAML 写死的 #CBAD8E）。SidebarAcrylicBrush 等是 Application.Resources
    /// 里的 StaticResource 共享实例，这里改一次，所有引用它的控件立即生效，无需切主题。
    /// </summary>
    private static void SetBrushTint(string key, Color value)
    {
        // AcrylicBrush 是 WinRT DependencyObject，只能在创建它的 UI 线程访问。
        // 取色/写色链路大量跑在后台线程（Task.Run 解码 + async continuation），
        // 跨线程写 TintColor 会触发 combase.dll 的 RoFailFast (0x80000013 / 0xc000027b)，
        // 且异常延迟到之后任意 WinRT 调用点才炸（栈顶随机、签名固定）。
        // 强制封送回 UI 线程：已在 UI 线程则同步执行（保持切换即时染色），否则异步投递。
        RunOnUiThread(() =>
        {
            try
            {
                AccentDiag($"{key} <- #{value.R:X2}{value.G:X2}{value.B:X2} threadUI");
                if (Application.Current?.Resources is ResourceDictionary resources
                    && resources.TryGetValue(key, out var obj)
                    && obj is Microsoft.UI.Xaml.Media.AcrylicBrush brush)
                {
                    brush.TintColor = value;
                }
            }
            catch { }
        });
    }


    /// <summary>
    /// 侧栏专用：用纯色画刷即时染色，不走亚克力采样。
    /// 原先的 SidebarAcrylicBrush 是 TintOpacity=0.4 的真亚克力，60% 颜色来自实时采样背后
    /// 的壁纸；切游戏时壁纸新旧图交替，采样值平滑过渡，侧栏会闪出紫/粉色中间色。
    /// 画刷本身改为 SolidColorBrush，写入即时生效、无过渡；颜色用取色与深灰按 75:25 混合，
    /// 保持原来亚克力采样后的暗色调观感（实测终末地/崩铁均接近稳定态颜色）。
    /// SolidColorBrush 是 DependencyObject，必须在 UI 线程写，复用 RunOnUiThread 封送。
    /// </summary>
    private static void SetSidebarColor(Color value)
    {
        Color solid = ColorMix(value, Color.FromArgb(255, 64, 64, 64), 0.75);
        RunOnUiThread(() =>
        {
            try
            {
                AccentDiag($"SidebarSolid <- #{solid.R:X2}{solid.G:X2}{solid.B:X2} (tint #{value.R:X2}{value.G:X2}{value.B:X2}) threadUI");
                if (Application.Current?.Resources is ResourceDictionary resources
                    && resources.TryGetValue("SidebarAcrylicBrush", out var obj)
                    && obj is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
                {
                    brush.Color = solid;
                }
            }
            catch { }
        });
    }


    /// <summary>
    /// 直接给「开始游戏」按钮的共享画刷实例写 Color，让按钮底色立即跟随游戏取色。
    /// 系统画刷 AccentFillColorDefaultBrush 绑定 SystemAccentColor，而 ThemeResource
    /// 不会响应运行时对主题字典的修改（写字典无效，按钮色卡在初值），
    /// 所以改用 App.xaml 里的 StartGameAccentBrush 共享实例，直接写 Color 即时生效。
    /// SolidColorBrush 是 DependencyObject，同样必须封送回 UI 线程写。
    /// </summary>
    private static void SetSolidBrushColor(string key, Color value)
    {
        RunOnUiThread(() =>
        {
            try
            {
                if (Application.Current?.Resources is ResourceDictionary resources
                    && resources.TryGetValue(key, out var obj)
                    && obj is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
                {
                    brush.Color = value;
                }
            }
            catch { }
        });
    }


    /// <summary>
    /// 封送操作到 AppBackground 所在的 UI 线程。取色 finishes 于 Task.Run 后台线程，
    /// 直接改 DependencyObject（AcrylicBrush/TintColor）或发消息让 MainWindow 改 UI，
    /// 都会跨 apartment 触发 WinRT failfast。已在 UI 线程时同步执行以保持即时性。
    /// </summary>
    private static void RunOnUiThread(Action action)
    {
        DispatcherQueue? dispatcher = AppBackground.Current?.DispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            dispatcher.TryEnqueue(() =>
            {
                try { action(); } catch { }
            });
        }
    }

    // 染色诊断：把每次写色追加到独立日志，用于定位快速切换时的闪色来源。
    // 闪色问题已修复，平时不需要；用 Conditional 让默认构建连调用和字符串拼接一起
    // 编译掉（零开销、不写磁盘）。需要复查时在项目符号里定义 ENABLE_ACCENT_DIAG 即可。
    private static int _diagSeq;
    [System.Diagnostics.Conditional("ENABLE_ACCENT_DIAG")]
    public static void AccentDiag(string msg)
    {
        try
        {
            string dir = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Starward");
            string path = System.IO.Path.Combine(dir, "accent_diag.log");
            string line = $"{DateTime.Now:HH:mm:ss.fff} #{System.Threading.Interlocked.Increment(ref _diagSeq):D4} {msg}\r\n";
            System.IO.File.AppendAllText(path, line);
        }
        catch { }
    }


    /// <summary>
    /// 异步投递带颜色的强调色消息：从缓存取色路径调用，此时处在 x:Bind 绑定变更链中，
    /// 同步 Send 会让订阅方操作 UI 元素触发 COM 重入崩溃。TryEnqueue 排到队列末尾，
    /// 等绑定链结束后再执行。颜色一并带上，供开始游戏按钮自行染色。
    /// </summary>
    private static void PostAccentColorMessage(Color color, double luminance)
    {
        DispatcherQueue? dispatcher = AppBackground.Current?.DispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }
        // 用该游戏自己的原始亮度判断深浅，而不是全局 _lastLuminance（缓存命中时它是
        // 上一次真正取色游戏的过时值，会让三键颜色不随当前背景变化）。
        bool dark = luminance >= 0
            ? luminance < 128
            : Math.Max(Math.Max(color.R, color.G), color.B) < 128;
        dispatcher.TryEnqueue(() =>
        {
            try
            {
                WeakReferenceMessenger.Default.Send(new AccentColorChangedMessage
                {
                    IsDarkBackground = dark,
                    AccentColor = color,
                });
            }
            catch { }
        });
    }


    /// <summary>
    /// 仅把缓存色刷到侧边栏画刷，不发消息、不动标题栏符号。
    /// 供切换游戏的 setter 同步调用：setter 处在 x:Bind 绑定变更链中，若此时发
    /// AccentColorChangedMessage 让 MainWindow 操作 UI 元素，会触发 COM 重入崩溃。
    /// 只写画刷 TintColor 不涉及绑定重入，可安全同步执行，实现切换瞬间即时染色。
    /// </summary>
    public static void ApplyCachedAccentBrush(string? hex, double luminance = -1)
    {
        AccentDiag($"ApplyCachedAccentBrush enter hex={hex} lum={luminance:0}");
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }
        try
        {
            Color color = CommunityToolkit.WinUI.Helpers.ColorHelper.ToColor(hex);
            _currentAccentColor = color;
            SetSidebarColor(color);
            SetBrushTint("CaptionButtonAcrylicBrush", color);
            SetBrushTint("CaptionButtonAcrylicBrushDark", color);
            // 缓存命中也要刷新系统强调色资源：设置页链接文字、游戏记录分数等绑定
            // AccentTextFillColor*/AccentFillColorDefaultBrush 的 UI 依赖这组资源取色。
            RunOnUiThread(() => WriteSystemAccentColorResources(color));
            // 缓存命中（切回已加载过的游戏）不会走后台取色，按钮底色和标题栏三键都得在这里更新。
            // 改成发消息让按钮自己染：共享 SolidColorBrush 实例写入在 WinUI 里不生效（卡在初值）。
            // 本方法在 x:Bind 绑定变更链里同步调用，直接 Send 会让订阅方操作 UI 触发 COM 重入，
            // 因此强制异步投递到 UI 队列，等绑定链结束后再染色。
            // 深浅用该游戏存档的原始亮度，保证三键黑白随每个游戏的背景正确切换。
            PostAccentColorMessage(color, luminance);
        }
        catch { }
    }


    /// <summary>
    /// 点击切游戏时，在新页面导航前同步把该游戏缓存色刷到侧边栏/标题栏画刷。
    /// x:Bind 把 MainView.CurrentGameId 传给 AppBackground 的更新会晚于页面导航，
    /// 旧色会残留一瞬（表现为侧边栏闪粉色/上一款游戏的颜色）。这里不碰绑定链，
    /// 只直接写共享画刷实例，立即生效；完整取色与消息仍由后续 setter 走原流程。
    /// </summary>
    public static void ApplyCachedChromeBrushes(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }
        try
        {
            Color color = CommunityToolkit.WinUI.Helpers.ColorHelper.ToColor(hex);
            AccentDiag($"ApplyCachedChromeBrushes enter hex={hex}");
            SetSidebarColor(color);
            SetBrushTint("CaptionButtonAcrylicBrush", color);
            SetBrushTint("CaptionButtonAcrylicBrushDark", color);
        }
        catch { }
    }


    public static void ChangeAppAccentColor(Color? color)
    {
        if (color is null)
        {
            return;
        }

        AccentDiag("ChangeAppAccentColor <- 直接写画刷 + 系统强调色");
        _currentAccentColor = color.Value;
        SetSidebarColor(color.Value);
        SetBrushTint("CaptionButtonAcrylicBrush", color.Value);
        SetBrushTint("CaptionButtonAcrylicBrushDark", color.Value);
        // 真正把系统强调色写进 Light/Dark 资源字典——此前 WriteSystemAccentColorResources
        // 定义了却从未调用，导致设置页链接文字、游戏记录分数等一堆绑定系统强调色的 UI
        // 一直卡在 XAML 写死的 #CBAD8E。写资源字典必须在 UI 线程，封送后执行。
        RunOnUiThread(() => WriteSystemAccentColorResources(color.Value));

        // 用取色时记录的原始平均色感知亮度判断背景深浅（比强调色 V 更贴近肉眼，尤其蓝色系）。
        // -1 表示没经过图片取色（如启动时读配置），此时退回用强调色 V 粗略判断。
        double lum = _lastLuminance;
        bool isDarkBackground = lum >= 0
            ? lum < 128
            : Math.Max(Math.Max(color.Value.R, color.Value.G), color.Value.B) < 128;

        // 按钮底色：发消息让按钮控件自己设置 Fill。共享 SolidColorBrush 实例写入在 WinUI 中
        // 不生效（按钮一直卡在初值 #CBAD8E），改用订阅消息、控件内部 new SolidColorBrush 染色。
        // 消息统一在 UI 线程投递：本方法常从 Task.Run 取色 continuation 调用，跨线程 Send 会 failfast。
        RunOnUiThread(() =>
            WeakReferenceMessenger.Default.Send(new AccentColorChangedMessage
            {
                IsDarkBackground = isDarkBackground,
                AccentColor = color.Value,
            }));
    }


    /// <summary>
    /// 把取色结果写进 Light/Dark 主题字典的 SystemAccentColor 系列，让派生自它的
    /// AccentFillColorDefaultBrush（开始游戏按钮底色）等系统画刷随游戏取色更新。
    /// 侧边栏/标题栏画刷不绑定这些资源，故不会触发它们的闪色。
    /// </summary>
    private static void WriteSystemAccentColorResources(Color color)
    {
        Color light1 = ColorMix(color, Microsoft.UI.Colors.White, 0.8);
        Color light2 = ColorMix(color, Microsoft.UI.Colors.White, 0.6);
        Color light3 = ColorMix(color, Microsoft.UI.Colors.White, 0.4);
        Color dark1 = ColorMix(color, Microsoft.UI.Colors.Black, 0.8);
        Color dark2 = ColorMix(color, Microsoft.UI.Colors.Black, 0.6);
        Color dark3 = ColorMix(color, Microsoft.UI.Colors.Black, 0.4);
        SetAccentResource("SystemAccentColor", color);
        SetAccentResource("SystemAccentColorLight1", light1);
        SetAccentResource("SystemAccentColorLight2", light2);
        SetAccentResource("SystemAccentColorLight3", light3);
        SetAccentResource("SystemAccentColorDark1", dark1);
        SetAccentResource("SystemAccentColorDark2", dark2);
        SetAccentResource("SystemAccentColorDark3", dark3);
        // 只写 Color 资源不够：AccentTextFillColor* 画刷用 {ThemeResource} 绑定上面这些 Color，
        // ThemeResource 在运行时不总是重新求值。再直接写主题字典里三个画刷实例的 Color，
        // 保证设置页链接文字、游戏记录分数等立即跟随（与 SidebarAcrylicBrush 同款做法）。
        SetAccentTextBrushInstances(light2, light3, dark1, dark2, dark3);
        // 按钮填充画刷（AccentButtonStyle 用）。这类系统画刷的 Color 在首次求值时被缓存，
        // 写主题字典不会让它们重新求值——表现就是按钮平时不跟随取色、只有 hover 切到
        // 另一个画刷时才变色，且仍是上一次求值缓存的旧色（如切到原神后 hover 还是崩铁色）。
        // 这里直接写画刷实例的 Color 覆盖缓存，所有 AccentButtonStyle 按钮立即更新。
        ApplyAccentButtonBrushes(color);
    }


    private static void ApplyAccentButtonBrushes(Color color)
    {
        Color fill = GetButtonFillColor(color);
        ApplySystemBrush("AccentFillColorDefaultBrush", fill);
        ApplySystemBrush("AccentFillColorSecondaryBrush", ColorMix(fill, Microsoft.UI.Colors.White, 0.85));
        ApplySystemBrush("AccentFillColorTertiaryBrush", ColorMix(fill, Microsoft.UI.Colors.Black, 0.9));
    }


    private static void ApplySystemBrush(string key, Color value)
    {
        try
        {
            if (Application.Current?.Resources is not ResourceDictionary res)
            {
                return;
            }
            if (res.TryGetValue(key, out var obj) && obj is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
            {
                brush.Color = value;
                AccentDiag($"ApplySystemBrush {key} <- #{value.R:X2}{value.G:X2}{value.B:X2}");
            }
            else
            {
                AccentDiag($"ApplySystemBrush {key} not found in Application.Resources");
            }
        }
        catch (Exception ex)
        {
            AccentDiag($"ApplySystemBrush {key} FAIL {ex.GetType().Name}");
        }
    }


    private static void SetAccentTextBrushInstances(Color light2, Color light3, Color dark1, Color dark2, Color dark3)
    {
        if (Application.Current?.Resources is not ResourceDictionary resources)
        {
            return;
        }
        var themes = resources.ThemeDictionaries;
        // 与 App.xaml 的主题定义保持一致：浅色主题用深色阶（dark2/3/1），深色主题用浅色阶（light3/2）。
        if (themes.TryGetValue("Light", out var lightObj) && lightObj is ResourceDictionary light)
        {
            SetBrushColorInDict(light, "AccentTextFillColorPrimaryBrush", dark2);
            SetBrushColorInDict(light, "AccentTextFillColorSecondaryBrush", dark3);
            SetBrushColorInDict(light, "AccentTextFillColorTertiaryBrush", dark1);
        }
        if (themes.TryGetValue("Dark", out var darkObj) && darkObj is ResourceDictionary dark)
        {
            SetBrushColorInDict(dark, "AccentTextFillColorPrimaryBrush", light3);
            SetBrushColorInDict(dark, "AccentTextFillColorSecondaryBrush", light3);
            SetBrushColorInDict(dark, "AccentTextFillColorTertiaryBrush", light2);
        }
    }


    private static void SetBrushColorInDict(ResourceDictionary dict, string key, Color value)
    {
        if (dict.TryGetValue(key, out var obj) && obj is Microsoft.UI.Xaml.Media.SolidColorBrush brush)
        {
            brush.Color = value;
        }
    }




    [ComImport]
    [Guid("905a0fef-bc53-11df-8c49-001e4fc686da")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBufferByteAccess
    {
        int Buffer([Out] out nint value);
    }



    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer([Out] out nint buffer, [Out] out uint capacity);
    }



    [StructLayout(LayoutKind.Explicit, Size = 4)]
    private readonly struct Bgra32
    {
        [FieldOffset(0)] public readonly byte B;
        [FieldOffset(1)] public readonly byte G;
        [FieldOffset(2)] public readonly byte R;
        [FieldOffset(3)] public readonly byte A;
    }



    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Bgra32ToHue(in Bgra32 bgra)
    {
        byte max = Math.Max(Math.Max(bgra.R, bgra.G), bgra.B);
        byte min = Math.Min(Math.Min(bgra.R, bgra.G), bgra.B);
        float chroma = max - min;
        float h;

        if (chroma <= 8)
        {
            // ignore white black gray
            h = -1;
        }
        else if (max == bgra.R)
        {
            h = (((bgra.G - bgra.B) / chroma) + 6) % 6;
        }
        else if (max == bgra.G)
        {
            h = 2 + ((bgra.B - bgra.R) / chroma);
        }
        else
        {
            h = 4 + ((bgra.R - bgra.G) / chroma);
        }
        return (int)(h * 60);
    }


}
