using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Starward.Core.HoYoPlay;
using Starward.Core.Hypergryph;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Storage;

namespace Starward.Features.Background;

public class BackgroundService
{

    private readonly ILogger<BackgroundService> _logger;

    private readonly HoYoPlayService _hoYoPlayService;

    private readonly HttpClient _httpClient;



    public BackgroundService(ILogger<BackgroundService> logger, HoYoPlayService hoYoPlayService, HttpClient httpClient)
    {
        _logger = logger;
        _hoYoPlayService = hoYoPlayService;
        _httpClient = httpClient;
    }



    /// <summary>
    /// 获取自定义背景图文件路径
    /// </summary>
    /// <param name="gameId"></param>
    /// <param name="path"></param>
    /// <returns></returns>
    public static bool TryGetCustomBgFilePath(GameId gameId, [NotNullWhen(true)] out string? path)
    {
        path = null;
        if (gameId is null)
        {
            return false;
        }
        path = Path.Join(AppConfig.UserDataFolder, "bg", AppConfig.GetCustomBg(gameId));
        return File.Exists(path);
    }


    /// <summary>
    /// 文件是否是支持的视频格式，支持 mp4、mkv、flv、webm
    /// </summary>
    /// <param name="name"></param>
    /// <returns></returns>
    public static bool FileIsSupportedVideo(string? name)
    {
        return Path.GetExtension(name) switch
        {
            ".mp4" or ".mkv" or ".webm" => true,
            _ => false,
        };
    }


    /// <summary>
    /// 获取已缓存的背景图文件路径
    /// </summary>
    /// <param name="gameId"></param>
    /// <returns></returns>
    public static string? GetLastAppBackgroundFile(GameId gameId)
    {
        string? name = AppConfig.GetBg(gameId);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        string? path = Path.Join(AppConfig.CacheFolder, "bg", name);
        if (File.Exists(path))
        {
            return path;
        }
        path = Path.Join(AppConfig.UserDataFolder, "bg", name);
        if (File.Exists(path))
        {
            return path;
        }
        return null;
    }



    /// <summary>
    /// 游戏背景图
    /// </summary>
    /// <param name="gameId"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task<(List<GameBackgroundModel> List, GameBackgroundModel? Selected)> GetGameBackgroundsAsync(GameId gameId, CancellationToken cancellationToken = default)
    {
        GameBackgroundInfo? backgroundInfo = await _hoYoPlayService.GetGameBackgroundInfoAsync(gameId, cancellationToken);
        List<GameBackground> backgrounds = backgroundInfo?.Backgrounds?.ToList() ?? [];
        // 定制：记下 getGames 追加的“无标题”背景 ID，它不是版本图。
        string? noTitleBackgroundId = null;
        if (await _hoYoPlayService.GetGameInfoAsync(gameId, cancellationToken) is GameInfo gameInfo
            && gameInfo.Display.Background?.Url is string defaultUrl && !string.IsNullOrWhiteSpace(defaultUrl)
            && (!HypergryphGameConstants.IsHypergryphGame(gameId.GameBiz)
                || !backgrounds.Any(x => string.Equals(x.Background?.Url, defaultUrl, StringComparison.Ordinal))))
        {
            noTitleBackgroundId = gameInfo.Id;
            backgrounds.Add(new GameBackground
            {
                Id = gameInfo.Id,
                Background = new GameImage { Url = defaultUrl },
                Icon = new(),
                Video = new(),
                Theme = new(),
                Type = GameBackground.BACKGROUND_TYPE_UNSPECIFIED,
            });
        }
        List<GameBackgroundModel> models = backgrounds.Select(x => new GameBackgroundModel(x)).ToList();
        if (models.Count is 0)
        {
            return (models, null);
        }

        // 定制：按“带标题的版本图优先”排序，让切换器第一位和默认图都是版本图。
        // 版本图在不同游戏里媒体类型不同，不能统一按 Type 判定：
        //   - 原神：版本图是静态图（UNSPECIFIED，标题烧录在图内，如“她所眷爱的世界”），VIDEO 是当期角色图；
        //   - 崩铁：版本图是 VIDEO + theme 标题层（如“此刻将群星付之一笑”），静态 UNSPECIFIED 反而是角色图（如“愚戏众星”）；
        //   - 绝区零：版本图也是 VIDEO + theme（上下半卡池两张，第一张为当期主版本图）。
        // 因此按游戏分组决定哪种类型算版本图，优先排在前面；无标题 display 背景永远排最后。
        // 同级内保持官方下发顺序，版本更新后新下发的版本图会按此规则排到前面被自动选中。
        // 用字符串分组判定，避免 GameBiz 结构体在 switch case 中的常量限制。
        string gameGroup = gameId.GameBiz.ToGame();
        string versionPosterType = string.Equals(gameGroup, Starward.Core.GameBiz.hk4e, StringComparison.Ordinal)
            ? GameBackground.BACKGROUND_TYPE_UNSPECIFIED   // 原神：静态即版本图
            : GameBackground.BACKGROUND_TYPE_VIDEO;         // 崩铁/绝区零等：VIDEO+theme 是版本图
        int Priority(GameBackgroundModel m) =>
            m.Id == noTitleBackgroundId ? 2 :
            m.GameBackground.Type == versionPosterType ? 0 : 1;
        // “带标题图”= 非无标题 display 背景（版本图与视频背景都算）。
        bool IsVersionPoster(GameBackgroundModel m) => m.Id != noTitleBackgroundId;
        models = models.OrderBy(Priority).ToList();

        // 这个设置的格式为：$"{index};{id1},{type1};{id2},{type2}"
        string? last = AppConfig.GetGameBackground(gameId);
        if (string.IsNullOrWhiteSpace(last))
        {
            return (models, models?.FirstOrDefault());
        }

        int index = 0;
        int i = last.IndexOf(';');
        if (i >= 0)
        {
            _ = int.TryParse(last.AsSpan().Slice(0, i), out index);
        }

        List<(string Id, int Type)> lastIds = new();
        foreach (Match match in Regex.Matches(last, @"([0-9A-Za-z]+),(\d)"))
        {
            string id = match.Groups[1].Value;
            int.TryParse(match.Groups[2].Value, out int type);
            lastIds.Add((id, type));
        }

        foreach (var model in models)
        {
            if (lastIds.FirstOrDefault(x => x.Id == model.Id) is (string id, int type))
            {
                model.Last = true;
                // 定制：忽略历史保存的视频偏好（type=1），一律按静态背景显示。
                // Last 标记保持原样，官方下发新版本背景时仍会被识别并自动切换。
                model.Type = 0;
            }
        }

        // 定制：默认选中版本图。
        // 1) 版本更新时新下发的版本图（不在历史记录里）优先 —— 跟随官方版本更新自动切换；
        // 2) 否则取第一张版本图（列表已按版本图优先排序，上下半卡池时第一张为当期主图）；
        // 3) 都没有版本图时退回原逻辑。
        if (models.FirstOrDefault(x => !x.Last && IsVersionPoster(x)) is GameBackgroundModel newPoster)
        {
            return (models, newPoster);
        }
        else if (models.FirstOrDefault(IsVersionPoster) is GameBackgroundModel firstPoster)
        {
            return (models, firstPoster);
        }
        else if (models.FirstOrDefault(x => !x.Last) is GameBackgroundModel model1)
        {
            return (models, model1);
        }
        else if (models.Count > index)
        {
            return (models, models[index]);
        }
        else
        {
            return (models, models.FirstOrDefault());
        }
    }




    public async Task<string> GetBackgroundFileAsync(string url, CancellationToken cancellationToken = default)
    {
        if (url.StartsWith("ms-appx:///", StringComparison.OrdinalIgnoreCase))
        {
            string relativePath = url["ms-appx:///".Length..].Replace('/', Path.DirectorySeparatorChar);
            string localPath = Path.Combine(AppContext.BaseDirectory, relativePath);
            if (!File.Exists(localPath))
            {
                throw new FileNotFoundException("Built-in background file not found.", localPath);
            }
            return localPath;
        }
        string file = Path.Combine(AppConfig.CacheFolder, "bg", Path.GetFileName(url));
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.Combine(AppConfig.CacheFolder, "bg"));
            string tmp = file + ".tmp";
            using var fs = File.Open(tmp, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(fs.Length, null);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            fs.Position = response.Content.Headers.ContentRange?.From ?? 0;
            using var hs = await response.Content.ReadAsStreamAsync(cancellationToken);
            await hs.CopyToAsync(fs, cancellationToken);
            fs.Dispose();
            File.Move(tmp, file, true);
        }
        return file;
    }




    /// <summary>
    /// 获取默认的背景图文件路径
    /// </summary>
    /// <returns></returns>
    public static string? GetFallbackBackgroundImage()
    {
        string baseFolder = AppContext.BaseDirectory;
        string path = Path.Combine(baseFolder, @"Assets\Image\UI_CutScene_1130320101A.png");
        return File.Exists(path) ? path : null;
    }



    #region Pick Custom Background


    /// <summary>
    /// 更改自定义背景图文件，保存在 UserData\bg，返回文件名
    /// </summary>
    /// <param name="xamlRoot"></param>
    /// <returns></returns>
    public async Task<string?> ChangeCustomBackgroundFileAsync(XamlRoot xamlRoot)
    {
        string? file = await PickBackgroundFileAsync(xamlRoot);
        if (file is null)
        {
            return null;
        }
        await CheckBackgroundFileAvailableAsync(file);
        string bg = Path.Join(AppConfig.UserDataFolder, "bg");
        Directory.CreateDirectory(bg);
        string name = Path.GetFileName(file);
        string path = Path.Combine(bg, name);
        if (path != file)
        {
            File.Copy(file, path, true);
        }
        return name;
    }



    /// <summary>
    /// 更改自定义背景图文件，保存在 UserData\bg，返回文件名
    /// </summary>
    /// <param name="file"></param>
    /// <returns></returns>
    public static async Task<string?> ChangeCustomBackgroundFileAsync(StorageFile file)
    {
        string bg = Path.Join(AppConfig.UserDataFolder, "bg");
        if (Path.GetDirectoryName(file.Path) != bg)
        {
            if (FileIsSupportedVideo(file.Name))
            {
                using var source = MediaSource.CreateFromStorageFile(file);
                await source.OpenAsync();
            }
            else
            {
                using var fs = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(fs);
            }
            {
                Directory.CreateDirectory(bg);
                string path = Path.Combine(bg, file.Name);
                using var dest = File.OpenWrite(path);
                using var stream = await file.OpenReadAsync();
                await stream.AsStream().CopyToAsync(dest);
            }
        }
        return file.Name;
    }


    /// <summary>
    /// 选择背景图文件
    /// </summary>
    /// <param name="xamlRoot"></param>
    /// <returns></returns>
    private async Task<string?> PickBackgroundFileAsync(XamlRoot xamlRoot)
    {
        var filter = new (string, string)[]
            {
                ("Image", ".bmp"),
                ("Image", ".jpg"),
                ("Image", ".png"),
                ("Image", ".webp"),
                ("Image", ".avif"),
                ("Image", ".jxl"),
                ("Video", ".mp4"),
                ("Video", ".mkv"),
                ("Video", ".webm"),
            };
        return await FileDialogHelper.PickSingleFileAsync(xamlRoot, filter);
    }



    /// <summary>
    /// 检查背景图文件是否可用
    /// </summary>
    /// <param name="file"></param>
    /// <returns></returns>
    private static async Task CheckBackgroundFileAvailableAsync(string file)
    {
        if (FileIsSupportedVideo(file))
        {
            // 0xC00D36C4
            using var source = MediaSource.CreateFromUri(new Uri(file));
            await source.OpenAsync();
        }
        else
        {
            // 0x88982F8B
            using var fs = File.OpenRead(file);
            var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
        }
    }


    #endregion


}
