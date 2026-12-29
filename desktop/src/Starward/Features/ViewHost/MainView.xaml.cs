using Starward.Features.GameSetting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using NuGet.Versioning;
using Starward.Core;
using Starward.Core.HoYoPlay;
using Starward.Features.Gacha;
using Starward.Features.Gacha.Endfield;
using Starward.Features.GameLauncher;
using Starward.Features.GamepadControl;
using Starward.Features.GameRecord;
using Starward.Features.GameSelector;
using Starward.Features.Passport;
using Starward.Features.Screenshot;
using Starward.Features.SelfQuery;
using Starward.Features.Setting;
using Starward.Features.Update;
using Starward.GameInstall;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;


namespace Starward.Features.ViewHost;

[INotifyPropertyChanged]
public sealed partial class MainView : UserControl
{

    public static MainView Current { get; private set; }


    private readonly ILogger<MainView> _logger = AppConfig.GetLogger<MainView>();

    private readonly PassportService _passportService = AppConfig.GetService<PassportService>();

    private readonly HoYoPlayService _hoYoPlayService = AppConfig.GetService<HoYoPlayService>();


    public GameId? CurrentGameId
    {
        get; private set
        {
            if (SetProperty(ref field, value))
            {
                // 定制：切游戏时同步把新游戏推给背景层，早于页面导航；
                // 避免 x:Bind 延迟导致上一款游戏的背景/标题层一瞬间带到新界面。
                Starward.Features.Background.AppBackground.Current?.SetGameId(value);
            }
        }
    }

    public LauncherConfigModel? CurrentLauncherConfig { get; private set => SetProperty(ref field, value); }

    private GameFeatureConfig CurrentGameFeatureConfig { get; set; }



    public MainView()
    {
        Current = this;
        this.InitializeComponent();
        InitializeMainView();
    }



    private void InitializeMainView()
    {
        this.Loaded += MainView_Loaded;
        WeakReferenceMessenger.Default.Register<MainViewNavigateMessage>(this, OnMainViewNavigateMessageReceived);
        WeakReferenceMessenger.Default.Register<BH3GlobalGameServerChangedMessage>(this, OnBH3GlobalGameServerChanged);
        WeakReferenceMessenger.Default.Register<MainWindowStateChangedMessage>(this, (_, _) => _ = CheckUpdateOrShowRecentUpdateContentAsync());
        WeakReferenceMessenger.Default.Register<EnabledLauncherConfigChangedMessage>(this, OnEnabledLauncherConfigChanged);
        GameId? gameId = GameSwitcher.CurrentGameIcon?.GameId;
        if (gameId?.GameBiz == GameBiz.bh3_global)
        {
            string? id = AppConfig.LastGameIdOfBH3Global;
            if (!string.IsNullOrWhiteSpace(id))
            {
                gameId = new GameId(id, GameBiz.bh3_global);
            }
        }
        // 首次无条件推一次（含 gameId 为 null 的未选游戏场景），初始化背景层。
        Starward.Features.Background.AppBackground.Current?.SetGameId(gameId);
        CurrentGameId = gameId;
        CurrentLauncherConfig = LauncherConfigModel.FromId(GameSwitcher.CurrentGameIcon?.LauncherId);
        UpdateNavigationView();
        InitializePassportUser();
        if (CurrentGameId is null)
        {
            ShowLauncherConfigView();
        }
    }




    private async void MainView_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        CheckSystemProxy();
        HotkeyManager.InitializeHotkey(this.XamlRoot.GetWindowHandle());
        _ = CheckUpdateOrShowRecentUpdateContentAsync();
        LogUploadService.Start();
        if (AppConfig.EnableGamepadController)
        {
            await Task.Delay(1000);
            var queue = Content.DispatcherQueue;
            _ = Task.Run(() => GamepadController.Initialize(queue));
        }
    }


    private async void CheckSystemProxy()
    {
        try
        {
            await Task.Delay(1500);
            Uri? proxy = HttpClient.DefaultProxy.GetProxy(new Uri("https://starward.scighost.com"));
            if (proxy is not null)
            {
                InAppToast.MainWindow?.Information(Lang.MainView_CheckSystemProxy_SystemProxyIsEnabled, proxy.ToString(), 5000);
            }
        }
        catch { }
    }


    private void GameSwitcher_CurrentGameChanged(object? sender, PinnedGameIcon icon)
    {
        GameId gameId = icon.GameId;
        if (icon.GameId.GameBiz == GameBiz.bh3_global)
        {
            string? id = AppConfig.LastGameIdOfBH3Global;
            if (!string.IsNullOrWhiteSpace(id))
            {
                gameId = new GameId(id, GameBiz.bh3_global);
            }
        }
        // 先把侧边栏染成新游戏的缓存色，再让页面导航发生，避免新页面已显示、侧边栏还残留旧色一瞬。
        Starward.Features.Background.AccentColorHelper.ApplyCachedChromeBrushes(AppConfig.GetAccentColor(gameId));
        CurrentGameId = gameId;
        var newConfig = LauncherConfigModel.FromId(icon.LauncherId);
        if (CurrentLauncherConfig != newConfig)
        {
            CurrentLauncherConfig = newConfig;
            InitializePassportUser();
        }
        UpdateNavigationView();
        HideLauncherConfigView();
        UpdateDragableArea();
    }


    private void OnBH3GlobalGameServerChanged(object _, BH3GlobalGameServerChangedMessage message)
    {
        if (CurrentGameId?.GameBiz == GameBiz.bh3_global && CurrentGameId.Id != message.GameId)
        {
            CurrentGameId = new(message.GameId, GameBiz.bh3_global);
            NavigateTo(typeof(GameLauncherPage), CurrentGameId, new SuppressNavigationTransitionInfo());
        }
    }



    #region UI


    [RelayCommand]
    private void ShowLauncherConfigView()
    {
        LauncherConfigView.Visibility = Visibility.Visible;
        LauncherConfigView.Opacity = 1;
        LauncherConfigView.IsHitTestVisible = true;
        LauncherConfigView.ShowGameInfosIfNoGames();
    }



    private void HideLauncherConfigView()
    {
        LauncherConfigView.GoBack();
        LauncherConfigView.GoBack();
    }


    /// <summary>
    /// 更新窗口拖拽区域
    /// </summary>
    private void GameSwitcher_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDragableArea();
    }



    private void UpdateDragableArea()
    {
        try
        {
            double x = GameSwitcher.ActualWidth + 62;
            this.XamlRoot.SetWindowDragRectangles([new Rect(x, 0, 10000, 48)]);
        }
        catch { }
    }


    #endregion



    #region Navigation





    private void UpdateNavigationView()
    {
        CurrentGameFeatureConfig = GameFeatureConfig.FromGameId(CurrentGameId);

        // 【根因修复】切游戏会折叠部分菜单项（终末地独有的账号记录栏等）。
        // 若当前选中项恰好是被折叠的项，WinUI NavigationView 在 LeftCompact 下会残留
        // 选中态/布局，把第一项（启动器）下方多算约 24px，表现为网格按钮与启动器之间空一块，
        // 且只在从终末地切回那一次出现、再切一次才消失。
        // 因此先判断：选中项若即将被折叠或已经悬空，先把选中态清掉，再改显隐，最后重建选中态。
        try
        {
            if (MainView_NavigationView.SelectedItem is NavigationViewItem selected &&
                (selected == NavigationViewItem_EndfieldAccountRecord ||
                 selected == NavigationViewItem_SelfQuery ||
                 selected == NavigationViewItem_GenshinBeyondGacha ||
                 selected == NavigationViewItem_HoyolabToolbox ||
                 selected.Visibility != Visibility.Visible))
            {
                MainView_NavigationView.SelectedItem = null;
            }
        }
        catch { }

        NavigationViewItem_Launcher.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GameLauncherPage)).ToVisibility();
        var gameSettingVisibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GameSettingPage)).ToVisibility();
        Button_GameSetting.Visibility = gameSettingVisibility;
        // 外层 Border 一起收起，避免按钮隐藏时仍占 48px 把头像顶离齿轮。
        Border_GameSetting.Visibility = gameSettingVisibility;
        NavigationViewItem_Screenshot.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(ScreenshotPage)).ToVisibility();
        NavigationViewItem_GachaLog.Visibility = (CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GachaLogPage)) ||
                                                   CurrentGameFeatureConfig.SupportedPages.Contains(nameof(EndfieldGachaPage))).ToVisibility();
        NavigationViewItem_HoyolabToolbox.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GameRecordPage)).ToVisibility();
        // 工具箱已改名为账号记录，原 SelfQuery 账号记录栏收起，避免侧边栏出现两个同名栏。
        NavigationViewItem_SelfQuery.Visibility = Visibility.Collapsed;
        // 终末地账号记录独立栏：仅国服终末地显示（与 EndfieldGachaPage 的 SupportsAccountRecords 一致）。
        NavigationViewItem_EndfieldAccountRecord.Visibility =
            (CurrentGameId?.GameBiz.Game == GameBiz.endfield && CurrentGameId?.GameBiz.IsChinaServer() == true).ToVisibility();
        NavigationViewItem_GenshinBeyondGacha.Visibility = CurrentGameFeatureConfig.SupportedPages.Contains(nameof(GenshinBeyondGachaPage)).ToVisibility();

        // 让菜单项集合与显隐一致：把应隐藏的项真正从 MenuItems 移除、应显示的项按原顺序插回。
        SyncMenuItems();

        string gachalogText = CurrentGameId?.GameBiz.Game switch
        {
            GameBiz.hk4e => Lang.GachaLogService_WishRecords,
            GameBiz.hkrpg => Lang.GachaLogService_WarpRecords,
            GameBiz.nap => Lang.GachaLogService_SignalSearchRecords,
            GameBiz.endfield => "寻访记录",
            _ => "",
        };
        TextBlock_GachaLog.Text = gachalogText;
        ToolTipService.SetToolTip(NavigationViewItem_GachaLog, gachalogText);

        if (CurrentGameId is null)
        {
            NavigateTo(typeof(BlankPage));
        }
        else if (MainView_Frame.SourcePageType?.Name is not nameof(SettingPage))
        {
            // 切游戏时按"功能"重新导航，而不是沿用旧的页面类：
            // 米哈游系的抽卡/账号记录是 GachaLogPage / GameRecordPage，终末地则是 EndfieldGachaPage。
            // 若直接沿用旧类，切到终末地时旧类不在支持列表里会被回退到主界面。
            NavigateToPreservingFeature();
        }
    }


    /// <summary>
    /// 切游戏时保留当前所在的功能页（抽卡记录 / 账号记录 / 截图等），
    /// 把当前页面按功能映射到目标游戏对应的页面类。
    /// 尤其处理米哈游系与终末地之间抽卡记录、账号记录的页面类差异，避免误回退到主界面。
    /// </summary>
    private void NavigateToPreservingFeature()
    {
        try
        {
            Type? source = MainView_Frame.SourcePageType;
            if (source is null)
            {
                NavigateTo(typeof(GameLauncherPage));
                return;
            }

            // 当前页面是否在"账号记录"视图（终末地把抽卡与账号合并在同一页，靠参数区分）。
            bool accountRecordView = MainView_Frame.Content is EndfieldGachaPage { IsAccountRecordView: true };
            bool isEndfield = CurrentGameId?.GameBiz.Game == GameBiz.endfield;

            // 抽卡记录 / 寻访记录
            if (source == typeof(GachaLogPage) || source == typeof(EndfieldGachaPage))
            {
                if (accountRecordView)
                {
                    // 账号记录视图：终末地用 EndfieldGachaPage+参数，其他游戏用 GameRecordPage
                    NavigateTo(isEndfield
                        ? typeof(EndfieldGachaPage)
                        : typeof(GameRecordPage),
                        isEndfield ? "AccountRecord" : null);
                }
                else
                {
                    // 抽卡/寻访记录视图：终末地用 EndfieldGachaPage，其他游戏用 GachaLogPage
                    NavigateTo(isEndfield ? typeof(EndfieldGachaPage) : typeof(GachaLogPage));
                }
                return;
            }

            // 账号记录页（米哈游系独立页）
            if (source == typeof(GameRecordPage) || source == typeof(SelfQueryPage))
            {
                NavigateTo(isEndfield ? typeof(EndfieldGachaPage) : typeof(GameRecordPage),
                    isEndfield ? "AccountRecord" : null);
                return;
            }

            // 其余页面（截图、千星奇域等）沿用原类，交由 NavigateTo 按支持列表处理。
            NavigateTo(source);
        }
        catch
        {
            NavigateTo(typeof(GameLauncherPage));
        }
    }


    /// <summary>
    /// 让 MenuItems 集合与当前显隐状态一致。WinUI 的 NavigationView 在 LeftCompact 下
    /// 仅切换 Visibility 时，items presenter 会残留上一次的布局缓存，从终末地切回时
    /// 表现为顶部空白；把隐藏项从集合中真正移除、显示项按原顺序插回，可强制其重建。
    /// </summary>
    private void SyncMenuItems()
    {
        try
        {
            // XAML 中的真实显示顺序
            NavigationViewItem[] ordered =
            [
                NavigationViewItem_Launcher,
                NavigationViewItem_Screenshot,
                NavigationViewItem_GachaLog,
                NavigationViewItem_HoyolabToolbox,
                NavigationViewItem_EndfieldAccountRecord,
                NavigationViewItem_SelfQuery,
                NavigationViewItem_GenshinBeyondGacha,
            ];

            var menu = MainView_NavigationView.MenuItems;
            // 先移除所有不该显示的项
            foreach (var item in ordered)
            {
                if (item.Visibility != Visibility.Visible && menu.Contains(item))
                {
                    menu.Remove(item);
                }
            }
            // 再按原顺序补齐应显示但缺失的项
            for (int i = 0; i < ordered.Length; i++)
            {
                var item = ordered[i];
                if (item.Visibility == Visibility.Visible && !menu.Contains(item))
                {
                    // 找到它前面最近的、当前已在集合中的项，插在其后
                    int insertAt = menu.Count;
                    for (int j = i - 1; j >= 0; j--)
                    {
                        int idx = menu.IndexOf(ordered[j]);
                        if (idx >= 0)
                        {
                            insertAt = idx + 1;
                            break;
                        }
                    }
                    menu.Insert(Math.Min(insertAt, menu.Count), item);
                }
            }
        }
        catch { }
    }


    /// <summary>
    /// 菜单项显隐变化后（如从终末地切回其他游戏）彻底重建 NavigationView 的选中态与布局。
    /// 单纯 InvalidateMeasure 不足以清掉 LeftCompact 下多算出来的一次性顶部空白；
    /// 必须把 SelectedItem 置空再设回，强制 NavigationView 重建选中指示器与项布局，
    /// 并在多帧里重复，确保落在 Visibility 变化和 Navigate 全部完成之后。
    /// </summary>
    private async Task RefreshNavigationLayoutAsync()
    {
        try
        {
            // 等菜单项 Visibility 变化与 Frame.Navigate 的初始布局全部落地
            await Task.Delay(80);
            for (int i = 0; i < 3; i++)
            {
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        // 记住刷新前的选中项（仅当它当前可见），刷新后原样恢复，
                        // 保证停在任意页面（含设置页）时选中态都不被错误改变。
                        NavigationViewItem? prev = MainView_NavigationView.SelectedItem as NavigationViewItem;
                        if (prev is not null && prev.Visibility != Visibility.Visible)
                        {
                            prev = null;
                        }

                        // 置空再设回，强制重建选中态（关键：清掉折叠项残留的选中指示）
                        MainView_NavigationView.SelectedItem = null;
                        MainView_NavigationView.InvalidateMeasure();
                        MainView_NavigationView.InvalidateArrange();
                        MainView_NavigationView.UpdateLayout();

                        // 有可见的原选中项就恢复它；否则回落到可见的启动器
                        NavigationViewItem? target = prev;
                        if (target is null && NavigationViewItem_Launcher.Visibility == Visibility.Visible)
                        {
                            target = NavigationViewItem_Launcher;
                        }
                        if (target is not null)
                        {
                            MainView_NavigationView.SelectedItem = target;
                        }
                        MainView_NavigationView.UpdateLayout();
                    }
                    catch { }
                });
                await Task.Delay(60);
            }
        }
        catch { }
    }


    private bool _adjustingTopGap;

    /// <summary>
    /// 在布局阶段同步修正 NavigationView 在 LeftCompact 下、菜单项数量变化后
    /// （典型：从终末地切回原神/崩铁/绝区零）把顶部礼物盒与第一菜单项之间间距
    /// 从正常约 46px 撑大到约 70px 的问题。
    /// 与旧的异步补偿不同：这里在 LayoutUpdated（布局完成、绘制之前）里测量并修正，
    /// 屏幕不会渲染出那个被撑大的中间态，因此不会抽搐。
    /// 收敛策略：以不受该 bug 影响的"相邻菜单项间距"为标尺，量出礼物盒到第一项
    /// 相对标尺多出/少了多少，就在当前按钮下边距基础上反向增减同样的像素。
    /// 该策略双向幂等：有空档就压缩、挤在一起就还原，一两次布局内即收敛，不振荡。
    /// 改的是按钮下边距（布局占位），不平移渲染、不裁切图标。
    /// </summary>
    private void MainView_NavigationView_LayoutUpdated(object? sender, object? e)
    {
        if (_adjustingTopGap)
        {
            return;
        }
        try
        {
            if (Button_AppIcon is null || MainView_NavigationView is null)
            {
                return;
            }
            var nav = MainView_NavigationView;

            // 找前两个可见菜单项：第一个用于测间距，第二个用于取"正常间距"标尺。
            var visibleItems = nav.MenuItems
                .OfType<NavigationViewItem>()
                .Where(x => x.Visibility == Visibility.Visible)
                .Take(2)
                .ToArray();
            if (visibleItems.Length < 2)
            {
                return;
            }
            var first = visibleItems[0];
            var second = visibleItems[1];

            // 中心点都换算到 NavigationView 同一坐标系。
            var iconT = Button_AppIcon.TransformToVisual(nav);
            var firstT = first.TransformToVisual(nav);
            var secondT = second.TransformToVisual(nav);
            double iconCy = iconT.TransformPoint(new Point(0, Button_AppIcon.ActualHeight / 2)).Y;
            double firstCy = firstT.TransformPoint(new Point(0, first.ActualHeight / 2)).Y;
            double secondCy = secondT.TransformPoint(new Point(0, second.ActualHeight / 2)).Y;

            double gapIconToFirst = firstCy - iconCy;   // 正常约 46，bug 时约 70
            double normalPitch = secondCy - firstCy;    // 相邻菜单项间距，恒约 44，不受 bug 影响
            if (normalPitch <= 0 || normalPitch > 200 || gapIconToFirst <= 0 || gapIconToFirst > 300)
            {
                return;
            }

            // 正常态下"礼物盒→第一项"比"相邻菜单项"略大一点（按钮与项高度差），容差 2px。
            double delta = gapIconToFirst - (normalPitch + 2);
            if (Math.Abs(delta) <= 3)
            {
                return;
            }

            // 在当前按钮下边距基础上反向增减 delta；上限保护避免极端值。
            double bottom = Button_AppIcon.Margin.Bottom - delta;
            bottom = Math.Max(-60, Math.Min(40, bottom));
            if (Math.Abs(bottom - Button_AppIcon.Margin.Bottom) < 0.5)
            {
                return;
            }

            _adjustingTopGap = true;
            Button_AppIcon.Margin = new Thickness(8, 6, 8, bottom);
            _adjustingTopGap = false;
        }
        catch
        {
            _adjustingTopGap = false;
        }
    }


    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        try
        {
            if (args.InvokedItemContainer?.IsSelected ?? false)
            {
                return;
            }
            if (args.IsSettingsInvoked)
            {
                NavigateTo(typeof(SettingPage));
            }
            else
            {
                if (args.InvokedItemContainer is NavigationViewItem item)
                {
                    if (item.Tag as string == "EndfieldAccountRecordPage")
                    {
                        NavigateTo(typeof(EndfieldGachaPage), "AccountRecord");
                        return;
                    }
                    var type = item.Tag switch
                    {
                        nameof(GameLauncherPage) => typeof(GameLauncherPage),
                        nameof(GameSettingPage) => typeof(GameSettingPage),
                        nameof(ScreenshotPage) => typeof(ScreenshotPage),
                        nameof(GachaLogPage) => CurrentGameId?.GameBiz.Game == GameBiz.endfield
                            ? typeof(EndfieldGachaPage)
                            : typeof(GachaLogPage),
                        nameof(GameRecordPage) => typeof(GameRecordPage),
                        nameof(SelfQueryPage) => typeof(SelfQueryPage),
                        nameof(GenshinBeyondGachaPage) => typeof(GenshinBeyondGachaPage),
                        _ => null,
                    };
                    NavigateTo(type);
                }
            }
        }
        catch { }
    }



    private void Button_GameSetting_Click(object sender, RoutedEventArgs e)
    {
        NavigateTo(typeof(GameSettingPage));
    }


    private void NavigateTo(Type? page, object? param = null, NavigationTransitionInfo? infoOverride = null)
    {
        page ??= typeof(GameLauncherPage);
        // 未选中游戏时的空白页要保留：BlankPage 不在任何游戏的支持列表里，
        // 若不加这个保护，会被下面的回退逻辑换成启动器主页。以前这里是个空 if 分支，
        // 语义全靠 else 的先后顺序隐藏着，容易被误删，故改写成显式条件。
        bool keepBlankPage = page.Name is nameof(BlankPage) && CurrentGameId is null;
        if (!keepBlankPage
            && page.Name is not nameof(SettingPage)
            && !CurrentGameFeatureConfig.SupportedPages.Contains(page.Name))
        {
            page = typeof(GameLauncherPage);
        }
        if (page.Name is nameof(GameLauncherPage))
        {
            MainView_NavigationView.SelectedItem = NavigationViewItem_Launcher;
        }
        MainView_Frame.Navigate(page, param ?? CurrentGameId, infoOverride);
        bool hasDarkMask = page.Name is not (nameof(BlankPage) or nameof(GameLauncherPage));
        Border_OverlayMask.Opacity = hasDarkMask ? 1 : 0;
        // 标题栏符号按实时背景判断：内页盖了深色遮罩要用白符号，主界面才按壁纸明暗。
        // MainWindow 可能尚未构造（启动早期），此时它会在构造时按当前状态主动应用一次。
        MainWindow.Current?.SetCaptionDarkMask(hasDarkMask);
    }



    private void OnMainViewNavigateMessageReceived(object _, MainViewNavigateMessage message)
    {
        if (message.GameId is not null)
        {
            CurrentGameId = message.GameId;
            UpdateNavigationView();
            var launcher = _hoYoPlayService.GetLauncherConfig(message.GameId);
            if (launcher is not null)
            {
                var newConfig = LauncherConfigModel.FromId(launcher.Id);
                if (CurrentLauncherConfig != newConfig)
                {
                    CurrentLauncherConfig = newConfig;
                    InitializePassportUser();
                }
            }
            else
            {
                CurrentLauncherConfig = null;
            }
        }
        NavigateTo(message.Page, message.GameId);
        HideLauncherConfigView();
    }



    private async void OnEnabledLauncherConfigChanged(object _, EnabledLauncherConfigChangedMessage message)
    {
        await Task.Delay(300);
        CurrentGameId = GameSwitcher.CurrentGameIcon?.GameId;
        if (GameSwitcher.CurrentGameIcon is not null)
        {
            var newConfig = LauncherConfigModel.FromId(GameSwitcher.CurrentGameIcon.LauncherId);
            if (CurrentLauncherConfig != newConfig)
            {
                CurrentLauncherConfig = newConfig;
                InitializePassportUser();
            }
        }
        else
        {
            CurrentLauncherConfig = null;
        }
        UpdateNavigationView();
    }




    #endregion



    #region Update


    private DateTimeOffset _lastCheckUpdateTime;

    private DateTimeOffset _lastShowUpdateTime;

    private SemaphoreSlim _updateLock = new(1, 1);


    private async Task CheckUpdateOrShowRecentUpdateContentAsync()
    {
#if DEBUG || DONOT_CHECK_UPDATE
        return;
#endif
#pragma warning disable CS0162 // 检测到无法访问的代码
        if (!await _updateLock.WaitAsync(0))
        {
            return;
        }
        await Task.Delay(1000);
#pragma warning restore CS0162 // 检测到无法访问的代码
        try
        {
            if (_lastCheckUpdateTime == default && NuGetVersion.TryParse(AppConfig.AppVersion, out var appVersion))
            {
                _ = NuGetVersion.TryParse(AppConfig.LastAppVersion, out var lastVersion);
                if (appVersion != lastVersion)
                {
                    if (AppConfig.ShowUpdateContentAfterUpdateRestart)
                    {
                        new UpdateWindow().Activate();
                    }
                    else
                    {
                        AppConfig.LastAppVersion = AppConfig.AppVersion;
                    }
                    _lastCheckUpdateTime = DateTimeOffset.Now - TimeSpan.FromMinutes(55);
                    return;
                }
            }
            DateTimeOffset now = DateTimeOffset.Now;
            if (now - _lastCheckUpdateTime > TimeSpan.FromHours(1))
            {
                var release = await AppConfig.GetService<UpdateService>().CheckUpdateAsync(false);
                _lastCheckUpdateTime = now;
                if (release != null && now - _lastShowUpdateTime > TimeSpan.FromHours(6) && now.Date != _lastShowUpdateTime.Date)
                {
                    new UpdateWindow { NewVersion = release }.Activate();
                    _lastShowUpdateTime = now;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Check update");
        }
        finally
        {
            _updateLock.Release();
        }
    }


    #endregion



    #region Passport


    [ObservableProperty]
    public partial PassportUserInfoModel? CurrentPassportUser { get; set; }

    public ObservableCollection<PassportUserInfoModel>? PassportUsers { get; set => SetProperty(ref field, value); }

    public bool AuthLoginGameByPassportAccount
    {
        get; set
        {
            if (SetProperty(ref field, value))
            {
                AppConfig.AuthLoginGameByPassportAccount = value;
            }
        }
    } = AppConfig.AuthLoginGameByPassportAccount;


    private void InitializePassportUser()
    {
        try
        {
            CurrentPassportUser = null;
            PassportUsers = null;
            UpdateHypFlyoutLayout();
            if (CurrentLauncherConfig?.CanLogin ?? false)
            {
                PassportUsers = new(PassportService.GetPassportUserInfos(CurrentLauncherConfig.Region));
                if (PassportUsers.Count > 0)
                {
                    CurrentPassportUser = PassportUsers.FirstOrDefault(x => x.Aid == AppConfig.GetLastPassportUserAid(CurrentLauncherConfig.Region));
                    CurrentPassportUser ??= PassportUsers.FirstOrDefault();
                    UpdateHypFlyoutLayout();
                    _ = VerifyPassportSessionAsync(PassportUsers);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Initialize passport user");
        }
    }


    private async Task VerifyPassportSessionAsync(IEnumerable<PassportUserInfoModel> list)
    {
        try
        {
            await Task.WhenAll(list.Select(x => _passportService.VerifySessionAsync(x)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Verfiy passport session");
        }
    }


    partial void OnCurrentPassportUserChanged(PassportUserInfoModel? value)
    {
        _hoYoPlayService.PassportUserInfo = value;
        if (value is not null)
        {
            AppConfig.SetLastPassportUserAid(value.Region, value.Aid);
        }
    }


    [RelayCommand]
    public async Task<PassportUserInfoModel?> HypLoginAsync()
    {
        try
        {
            if (CurrentLauncherConfig?.CanLogin ?? false)
            {
                var model = await new HypLoginWindow
                {
                    ParentWindowHandle = MainWindow.Current.WindowHandle,
                    ServerRegion = CurrentLauncherConfig.Region
                }.LoginAsync();
                if (model is not null)
                {
                    PassportUsers ??= new();
                    if (PassportUsers.FirstOrDefault(x => x.Aid == model.Aid) is PassportUserInfoModel oldModel)
                    {
                        int index = PassportUsers.IndexOf(oldModel);
                        PassportUsers.Remove(oldModel);
                        PassportUsers.Insert(index, model);
                    }
                    else
                    {
                        PassportUsers.Add(model);
                    }
                    CurrentPassportUser = model;
                    UpdateHypFlyoutLayout();
                    PassportService.SavePassportUserInfo(model);
                    MainWindow.Current.Show();
                    await AppConfig.GetService<GameRecordRoleService>().UpdateGameRolesByPassportAsync(model);
                    return model;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp login");
            InAppToast.MainWindow?.Error(ex, Lang.MainView_LoginFailed);
        }
        return null;
    }


    private void Button_HypLogout_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { DataContext: PassportUserInfoModel model })
            {
                PassportService.DeletePassportUserInfo(model);
                _ = _passportService.LogoutAsync(model);
                if (AppConfig.GetLastPassportUserAid(model.Region) == model.Aid)
                {
                    AppConfig.SetLastPassportUserAid(model.Region, 0);
                }
                if (CurrentPassportUser == model)
                {
                    PassportUsers?.Remove(model);
                    CurrentPassportUser = PassportUsers?.FirstOrDefault();
                }
                else
                {
                    PassportUsers?.Remove(model);
                }
                UpdateHypFlyoutLayout();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp logout");
        }
    }


    [RelayCommand]
    private void HypLogout()
    {
        try
        {
            var model = CurrentPassportUser;
            if (model is null)
            {
                return;
            }
            PassportService.DeletePassportUserInfo(model);
            _ = _passportService.LogoutAsync(model);
            if (AppConfig.GetLastPassportUserAid(model.Region) == model.Aid)
            {
                AppConfig.SetLastPassportUserAid(model.Region, 0);
            }
            PassportUsers?.Remove(model);
            CurrentPassportUser = PassportUsers?.FirstOrDefault();
            UpdateHypFlyoutLayout();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Hyp logout");
        }
    }


    private void UpdateHypFlyoutLayout()
    {
        if (PassportUsers?.Count > 1)
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = 200;
            ListView_HypAccunt.Visibility = Visibility.Visible;
            Button_HypLogout.Visibility = Visibility.Collapsed;
        }
        else if (PassportUsers?.Count > 0)
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = double.PositiveInfinity;
            ListView_HypAccunt.Visibility = Visibility.Collapsed;
            Button_HypLogout.Visibility = Visibility.Visible;
        }
        else
        {
            ColumnDefinition_HypLoginColumn0.MaxWidth = double.PositiveInfinity;
            ListView_HypAccunt.Visibility = Visibility.Collapsed;
            Button_HypLogout.Visibility = Visibility.Collapsed;
        }
    }


    #endregion


}



file static class BoolToVisibilityExtension
{

    public static Visibility ToVisibility(this bool value)
    {
        return value ? Visibility.Visible : Visibility.Collapsed;
    }

}
