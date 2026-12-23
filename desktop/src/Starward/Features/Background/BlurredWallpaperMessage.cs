using Microsoft.UI.Xaml.Media;

namespace Starward.Features.Background;

/// <summary>
/// 壁纸高斯模糊后的位图，供标题栏按钮 hover 时露出真实模糊纹理（Win10 上 AcrylicBrush 会降级为纯色，故改用像素级模糊）。
/// </summary>
internal class BlurredWallpaperMessage
{
    /// <summary>
    /// 递增序号。切换界面时会连续生成多张模糊图，异步完成顺序可能与发起顺序不同；
    /// 接收方只接受序号不小于已收最大值的那张，避免旧界面的模糊图后到覆盖新界面。
    /// </summary>
    public int Sequence { get; init; }

    public ImageSource? ImageSource { get; init; }

    /// <summary>
    /// 缓存最新一张模糊图消息（含序号），解决启动早期（MainWindow 尚未注册监听）消息丢失的问题。
    /// MainWindow 构造完成后主动拉取一次。
    /// </summary>
    public static BlurredWallpaperMessage? LatestMessage { get; set; }

    private static int _sequence;

    /// <summary>发起一次模糊图生成时取号，保证序号对应发起（界面切换）顺序而非完成顺序。</summary>
    public static int NextSequence() => System.Threading.Interlocked.Increment(ref _sequence);
}
