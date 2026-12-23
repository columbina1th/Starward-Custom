using Starward.Core.HoYoPlay;

namespace Starward.Features.Background;

public class GameBackgroundModel
{
    public string Id { get; set; }

    public int Type { get; set; }

    public bool Last { get; set; }

    public GameBackground GameBackground { get; set; }

    public GameBackgroundModel(GameBackground gameBackground)
    {
        GameBackground = gameBackground;
        Id = gameBackground.Id;
        // 定制：所有游戏启动界面默认使用官方下发的静态背景图（background.webp），
        // 不使用视频背景。这样切换游戏时无需下载视频 / 初始化播放器，做到即时切换；
        // 官方下发的新版本背景仍会被选为当前背景，只是以静态图形式呈现。
        Type = 0;
    }
}