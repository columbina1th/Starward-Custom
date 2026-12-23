using Windows.UI;

namespace Starward.Features.Background;

internal class AccentColorChangedMessage
{

    /// <summary>
    /// 当前背景是否为深色。标题栏三键符号与 hover 亚克力底据此自动切换黑白，保证任何背景下都清晰可见。
    /// </summary>
    public bool IsDarkBackground { get; init; }

    /// <summary>
    /// 当前强调色。开始游戏按钮等需要随游戏取色的控件订阅本消息后自行染色，
    /// 不依赖共享画刷实例（SolidColorBrush 运行时写 Color 在 WinUI 中不一定生效）。
    /// </summary>
    public Color? AccentColor { get; init; }

}
