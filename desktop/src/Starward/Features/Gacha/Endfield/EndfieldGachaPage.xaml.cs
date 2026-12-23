using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Starward.Core;
using Starward.Features;
using Starward.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Starward.Features.Gacha.Endfield;

public sealed partial class EndfieldGachaPage : PageBase
{
    private static IReadOnlyDictionary<string, string> CharacterPoolNames => EndfieldGachaService.CharacterPoolNames;

    private readonly ILogger<EndfieldGachaPage> _logger = AppConfig.GetLogger<EndfieldGachaPage>();
    private readonly EndfieldGachaService _service = AppConfig.GetService<EndfieldGachaService>();
    private List<EndfieldGachaItem> _allItems = [];
    // 常驻栏切换：0=角色（基础寻访），1=武器（常驻武器申领）。
    private int _standardSwitchIndex;
    private List<EndfieldAccountRecordItem> _allAccountRecords = [];
    private string _accountRecordsAccountKey = "";
    private CancellationTokenSource? _syncCancellationTokenSource;
    private CancellationTokenSource? _gachaInfoCancellationTokenSource;
    // 同步进度用浮动 Toast（与原神祈愿记录一致），progress 只更新同一条的 Message，避免堆叠。
    private InfoBar? _syncToast;
    private Button? _syncCancelButton;

    public EndfieldGachaPage()
    {
        InitializeComponent();
        InitializeGachaBanners();
        InitializeAccountRecordFilters();
    }

    // 隐藏卡池：五类卡池全部列出，按配置决定哪些显示（默认全显示）。
    private void InitializeGachaBanners()
    {
        GachaBanners.Clear();
        // 定制：武器池第一位、角色池第二位
        GachaBanners.Add(new EndfieldGachaPoolOption { Key = "limited_weapon", Name = "限定武器" });
        GachaBanners.Add(new EndfieldGachaPoolOption { Key = "limited_char", Name = "限定角色" });
        GachaBanners.Add(new EndfieldGachaPoolOption { Key = "rerun", Name = "重构角色" });
        GachaBanners.Add(new EndfieldGachaPoolOption { Key = "standard", Name = "常驻" });
        GachaBanners.Add(new EndfieldGachaPoolOption { Key = "beginner", Name = "启程（新手池）" });
    }

    private HashSet<string> GetVisibleBannerKeys()
    {
        string? saved = AppConfig.GetValue<string>(default, BannersSettingKey, Region.ToString());
        if (string.IsNullOrWhiteSpace(saved))
        {
            return GachaBanners.Select(x => x.Key).ToHashSet();
        }
        return saved.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    public ObservableCollection<EndfieldGachaAccount> Accounts { get; } = [];

    private EndfieldGachaGroup _limitedCharGroup = new();
    public EndfieldGachaGroup LimitedCharGroup
    {
        get => _limitedCharGroup;
        set => SetProperty(ref _limitedCharGroup, value);
    }

    private EndfieldGachaGroup _limitedWeaponGroup = new();
    public EndfieldGachaGroup LimitedWeaponGroup
    {
        get => _limitedWeaponGroup;
        set => SetProperty(ref _limitedWeaponGroup, value);
    }

    private EndfieldGachaGroup _rerunGroup = new();
    public EndfieldGachaGroup RerunGroup
    {
        get => _rerunGroup;
        set => SetProperty(ref _rerunGroup, value);
    }

    private EndfieldGachaGroup _standardGroup = new();
    public EndfieldGachaGroup StandardGroup
    {
        get => _standardGroup;
        set => SetProperty(ref _standardGroup, value);
    }

    private EndfieldGachaGroup _beginnerGroup = new();
    public EndfieldGachaGroup BeginnerGroup
    {
        get => _beginnerGroup;
        set => SetProperty(ref _beginnerGroup, value);
    }

    // 当前实际显示的卡池栏（受隐藏卡池设置控制），XAML 用它动态排列并均分宽度。
    public ObservableCollection<EndfieldGachaGroup> DisplayGroups { get; } = [];

    // 当前可见栏数：在 RebuildDisplayGroups 里一次性算好。
    // 卡片宽度统一用这个值，避免容器逐个 Loaded 时读到不完整的 DisplayGroups.Count 导致宽度不一致。
    private int _visibleGroupCount;

    // 隐藏卡池设置里的全部卡池项（多选，选中=显示）。
    public ObservableCollection<EndfieldGachaPoolOption> GachaBanners { get; } = [];

    // 常驻栏在隐藏卡池后可能不在第一位，切换时用 key 定位而不是写死字段。
    private const string BannersSettingKey = "DisplayEndfieldBanners";

    public string? GachaLanguage
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                AppConfig.GachaLanguage = value;
            }
        }
    } = AppConfig.GachaLanguage;

    public ObservableCollection<EndfieldAccountRecordItem> AccountRecords { get; } = [];

    public ObservableCollection<EndfieldAccountRecordSummary> AccountRecordSummaries { get; } = [];

    public ObservableCollection<EndfieldAccountRecordFilterOption> AccountRecordFilters { get; } = [];

    // 与原神祈愿记录右上角按钮打开的「抽卡记录总和」一致：按物品汇总所有已获得角色/武器及次数。
    private List<EndfieldGachaItem> _gachaItemStats = [];
    public List<EndfieldGachaItem> GachaItemStats
    {
        get => _gachaItemStats;
        set => SetProperty(ref _gachaItemStats, value);
    }

    public EndfieldGachaAccount? SelectedAccount
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                LoadSelectedAccount();
                if (value is not null)
                {
                    LoadLocalAccountRecords(value);
                }
            }
        }
    }

    public int SelectedViewIndex
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(IsGachaView));
                OnPropertyChanged(nameof(IsAccountRecordView));
                OnPropertyChanged(nameof(PageTitle));
                if (IsAccountRecordView && SelectedAccount is not null)
                {
                    if (SelectedAccount.AccountKey != _accountRecordsAccountKey)
                    {
                        LoadLocalAccountRecords(SelectedAccount);
                    }
                }
            }
        }
    }

    public int SelectedAccountRecordCategoryIndex
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                AccountRecordListTitle = value >= 0 && value < AccountRecordFilters.Count
                    ? AccountRecordFilters[value].Name
                    : "账号记录";
                FilterAccountRecords();
            }
        }
    }

    public bool IsSyncing { get; set => SetProperty(ref field, value); }

    public bool IsEmpty { get; set => SetProperty(ref field, value); } = true;

    public bool IsAccountRecordEmpty { get; set => SetProperty(ref field, value); } = true;

    // 保留给旧的 x:Bind 生成中间文件引用（同步提示已改走浮动 Toast，不再使用）。
    public bool IsStatusOpen { get; set => SetProperty(ref field, value); }

    public string StatusText { get; set => SetProperty(ref field, value); } = "";

    public InfoBarSeverity StatusSeverity { get; set => SetProperty(ref field, value); } = InfoBarSeverity.Informational;

    public string AccountRecordUpdatedText { get; set => SetProperty(ref field, value); } = "尚未同步";

    public string AccountRecordListTitle { get; set => SetProperty(ref field, value); } = "理智";

    public bool IsGachaView => SelectedViewIndex == 0;

    public bool IsAccountRecordView => SelectedViewIndex == 1;

    // 页头标题与原神「祈愿记录」一致，按当前视图切换文案。
    public string PageTitle => IsAccountRecordView ? "账号记录" : "寻访记录";

    private EndfieldGachaRegion Region => CurrentGameBiz.Value switch
    {
        GameBiz.endfield_bilibili => EndfieldGachaRegion.Bilibili,
        GameBiz.endfield_global => EndfieldGachaRegion.Global,
        _ => EndfieldGachaRegion.China,
    };

    public bool SupportsAccountRecords => Region == EndfieldGachaRegion.China;

    public bool IsBilibiliRegion => Region == EndfieldGachaRegion.Bilibili;

    public string LoginAccountText => Region == EndfieldGachaRegion.Global ? "登录 GRYPHLINE 账号" : "登录鹰角账号";

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        // 侧边栏拆分：从「账号记录」栏进入时直接显示账号记录视图，否则显示寻访记录。
        if (e.Parameter is string s && s == "AccountRecord" && SupportsAccountRecords)
        {
            SelectedViewIndex = 1;
        }
        else
        {
            SelectedViewIndex = 0;
        }
        OnPropertyChanged(nameof(SupportsAccountRecords));
        OnPropertyChanged(nameof(IsBilibiliRegion));
        OnPropertyChanged(nameof(LoginAccountText));
    }

    protected override void OnLoaded()
    {
        LoadAccounts();
        _gachaInfoCancellationTokenSource?.Cancel();
        _gachaInfoCancellationTokenSource?.Dispose();
        _gachaInfoCancellationTokenSource = new CancellationTokenSource();
        if (Accounts.Count > 0)
        {
            _ = UpdateGachaInfoAsync(_gachaInfoCancellationTokenSource.Token);
        }
    }

    protected override void OnUnloaded()
    {
        _syncCancellationTokenSource?.Cancel();
        _syncCancellationTokenSource?.Dispose();
        _syncCancellationTokenSource = null;
        _gachaInfoCancellationTokenSource?.Cancel();
        _gachaInfoCancellationTokenSource?.Dispose();
        _gachaInfoCancellationTokenSource = null;
    }

    private async Task UpdateGachaInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            bool updated = await _service.UpdateGachaInfoAsync(cancellationToken);
            if (updated && !cancellationToken.IsCancellationRequested)
            {
                LoadSelectedAccount();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to update Endfield gacha icons: {ErrorType}", ex.GetType().Name);
        }
    }

    private void LoadAccounts(string? selectedAccountKey = null)
    {
        selectedAccountKey ??= SelectedAccount?.AccountKey;
        List<EndfieldGachaAccount> accounts = _service.GetAccounts(Region);
        Accounts.Clear();
        foreach (EndfieldGachaAccount account in accounts)
        {
            Accounts.Add(account);
        }
        SelectedAccount = Accounts.FirstOrDefault(x => x.AccountKey == selectedAccountKey) ?? Accounts.FirstOrDefault();
        if (SelectedAccount is null)
        {
            _allItems.Clear();
            GachaItemStats = [];
            LimitedCharGroup = new();
            LimitedWeaponGroup = new();
            RerunGroup = new();
            StandardGroup = new();
            IsEmpty = true;
            ClearAccountRecords();
        }
    }

    private void LoadSelectedAccount()
    {
        if (SelectedAccount is null)
        {
            GachaItemStats = [];
            return;
        }
        _allItems = _service.GetItems(SelectedAccount.AccountKey);
        BuildGachaStats();
        BuildItemStats();
    }

    // 汇总所有寻访到的角色/武器，按稀有度、次数、最近获得时间排序；跳过保底占位行。
    private void BuildItemStats()
    {
        GachaItemStats = _allItems
            .Where(x => !x.IsPityPlaceholder && !string.IsNullOrWhiteSpace(x.ItemId))
            .GroupBy(x => x.ItemId)
            .Select(g =>
            {
                var item = g.First();
                item.ItemCount = g.Count();
                return item;
            })
            .OrderByDescending(x => x.Rarity)
            .ThenByDescending(x => x.ItemCount)
            .ThenByDescending(x => x.GachaTime, StringComparer.Ordinal)
            .ToList();
    }

    [RelayCommand]
    private void OpenItemStatsPane()
    {
        if (SplitView_ItemStats is not null)
        {
            SplitView_ItemStats.IsPaneOpen = true;
        }
    }

    private void ClearAccountRecords()
    {
        _allAccountRecords.Clear();
        _accountRecordsAccountKey = "";
        AccountRecords.Clear();
        AccountRecordSummaries.Clear();
        AccountRecordUpdatedText = "尚未同步";
        IsAccountRecordEmpty = true;
        UpdateAccountRecordFilterCounts();
    }

    private void InitializeAccountRecordFilters()
    {
        AddFilter("stamina", "理智", "\uE946");
        AddFilter("currency:1", "源石", "\uE8C7");
        AddFilter("currency:2", "嵌晶玉", "\uE8C7");
        AddFilter("currency:3", "武库配额", "\uE8C7");
        AddFilter("battle_pass", "协议通行证", "\uE8D7");
        AddFilter("monthly_card", "月卡", "\uE8C7");
        AddFilter("mail", "邮件", "\uE715");
        AddFilter("login", "登录", "\uE77B");
        SelectedAccountRecordCategoryIndex = -1;
        SelectedAccountRecordCategoryIndex = 0;

        void AddFilter(string key, string name, string glyph)
        {
            AccountRecordFilters.Add(new EndfieldAccountRecordFilterOption
            {
                Key = key,
                Name = name,
                Glyph = glyph,
                Icon = EndfieldGachaService.GetAccountRecordIcon(key),
            });
        }
    }

    private void LoadLocalAccountRecords(EndfieldGachaAccount account)
    {
        try
        {
            ApplyAccountRecords(account, _service.GetAccountRecords(account.AccountKey));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to load local Endfield account records: {ErrorType}", ex.GetType().Name);
            ClearAccountRecords();
        }
    }

    private void ApplyAccountRecords(EndfieldGachaAccount account, EndfieldAccountRecordSyncResult result)
    {
        _allAccountRecords = result.Items.ToList();
        _accountRecordsAccountKey = account.AccountKey;
        AccountRecordSummaries.Clear();
        foreach (EndfieldAccountRecordSummary summary in result.Summaries)
        {
            AccountRecordSummaries.Add(summary);
        }
        AccountRecordUpdatedText = result.SyncTime == DateTimeOffset.MinValue
            ? "尚未同步"
            : $"更新于 {result.SyncTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
        UpdateAccountRecordFilterCounts();
        FilterAccountRecords();
    }

    private void UpdateAccountRecordFilterCounts()
    {
        foreach (EndfieldAccountRecordFilterOption option in AccountRecordFilters)
        {
            option.Count = _allAccountRecords.Count(x => x.RecordType == option.Key);
        }
    }

    private void FilterAccountRecords()
    {
        string recordType = SelectedAccountRecordCategoryIndex >= 0 &&
            SelectedAccountRecordCategoryIndex < AccountRecordFilters.Count
            ? AccountRecordFilters[SelectedAccountRecordCategoryIndex].Key
            : "stamina";
        AccountRecords.Clear();
        foreach (EndfieldAccountRecordItem item in _allAccountRecords.Where(x => x.RecordType == recordType))
        {
            AccountRecords.Add(item);
        }
        IsAccountRecordEmpty = AccountRecords.Count == 0;
    }

    private void BuildGachaStats()
    {
        // 从左到右五栏，各自一张合并卡（同类所有期合并，保底同类内连续），卡名沿用池子原本的名字。
        // 每栏带一个 key，由隐藏卡池设置决定是否显示；XAML 用 ItemsControl 动态排列并均分宽度。
        // ① 限定角色：特许寻访 + 辉光庆典，加急/免费抽不计入保底。
        LimitedCharGroup = BuildMergedGroup(CharacterPoolNames["E_CharacterGachaPoolType_Special"],
            _allItems.Where(x => x.RecordType == "char"
                && x.PoolType is "E_CharacterGachaPoolType_Special" or "E_CharacterGachaPoolType_Joint"), true);
        LimitedCharGroup.Key = "limited_char";
        // ② 限定武器：版本限定武器申领。
        LimitedWeaponGroup = BuildMergedGroup("限定武器申领", _allItems.Where(x => x.RecordType == "weapon"
            && GetWeaponPoolCategory(x) == "limited"), false);
        LimitedWeaponGroup.Key = "limited_weapon";
        // ③ 重构角色：角色重构寻访。
        RerunGroup = BuildMergedGroup(CharacterPoolNames["E_CharacterGachaPoolType_Rerun"],
            _allItems.Where(x => x.RecordType == "char"
                && x.PoolType == "E_CharacterGachaPoolType_Rerun"), false);
        RerunGroup.Key = "rerun";
        // ④ 常驻：角色（基础寻访）与武器（常驻申领）保底互相独立，同一张卡位上用切换二选一显示。
        StandardGroup = BuildSwitchGroup();
        StandardGroup.Key = "standard";
        // ⑤ 启程（新手池）：角色启程寻访，独立一栏，可在隐藏卡池里自行隐藏。
        BeginnerGroup = BuildMergedGroup(CharacterPoolNames["E_CharacterGachaPoolType_Beginner"],
            _allItems.Where(x => x.RecordType == "char"
                && x.PoolType == "E_CharacterGachaPoolType_Beginner"), false);
        BeginnerGroup.Key = "beginner";

        RebuildDisplayGroups();
        IsEmpty = DisplayGroups.Count == 0;
    }

    // 按隐藏卡池设置重建当前显示的栏，并重置宽度让 ItemsControl 重新均分。
    private void RebuildDisplayGroups()
    {
        HashSet<string> visible = GetVisibleBannerKeys();
        List<EndfieldGachaGroup> all = [LimitedCharGroup, LimitedWeaponGroup, RerunGroup, StandardGroup, BeginnerGroup];
        // 先算出最终可见栏数并固定下来，卡片宽度统一用这个值。
        _visibleGroupCount = all.Count(g => visible.Contains(g.Key));
        DisplayGroups.Clear();
        foreach (EndfieldGachaGroup group in all)
        {
            if (visible.Contains(group.Key))
            {
                DisplayGroups.Add(group);
            }
        }
        // Clear/Add 后容器是异步生成的：连排多帧，直到所有容器就绪并设好统一宽度（成功即停）。
        RetryCardLayout(0);
    }

    private void RetryCardLayout(int attempt)
    {
        if (UpdateGachaStatsCardLayout() || attempt >= 8)
        {
            return;
        }
        DispatcherQueue?.TryEnqueue(() => RetryCardLayout(attempt + 1));
    }

    private static EndfieldGachaGroup BuildMergedGroup(string name,
        IEnumerable<EndfieldGachaItem> source, bool excludeFree)
    {
        List<EndfieldGachaItem> items = SortAscending(source);
        if (items.Count == 0)
        {
            return new EndfieldGachaGroup { Name = name, Cards = [] };
        }
        int pity6 = 0;
        int pity5 = 0;
        EndfieldGachaPoolStats card = CreatePoolStats(name, name, items, ref pity6, ref pity5, excludeFree);
        return new EndfieldGachaGroup { Name = name, Cards = [card] };
    }

    private EndfieldGachaGroup BuildSwitchGroup()
    {
        string roleName = CharacterPoolNames["E_CharacterGachaPoolType_Standard"];
        string weaponName = "常驻武器申领";

        int r6 = 0, r5 = 0;
        List<EndfieldGachaItem> roleItems = SortAscending(_allItems.Where(x => x.RecordType == "char"
            && x.PoolType == "E_CharacterGachaPoolType_Standard"));
        EndfieldGachaPoolStats roleCard = roleItems.Count > 0
            ? CreatePoolStats("standard-char", roleName, roleItems, ref r6, ref r5, false)
            : new EndfieldGachaPoolStats { Key = "standard-char", Name = roleName };

        int w6 = 0, w5 = 0;
        List<EndfieldGachaItem> weaponItems = SortAscending(_allItems.Where(x => x.RecordType == "weapon"
            && GetWeaponPoolCategory(x) == "constant"));
        EndfieldGachaPoolStats weaponCard = weaponItems.Count > 0
            ? CreatePoolStats("standard-weapon", weaponName, weaponItems, ref w6, ref w5, false)
            : new EndfieldGachaPoolStats { Key = "standard-weapon", Name = weaponName };

        int selected = _standardSwitchIndex;
        return new EndfieldGachaGroup
        {
            Name = "常驻",
            HasSwitch = true,
            SwitchFirstText = "角色",
            SwitchSecondText = "武器",
            SelectedSwitchIndex = selected,
            Cards = [roleCard, weaponCard],
        };
    }

    private static string GetWeaponPoolCategory(EndfieldGachaItem item)
    {
        string id = item.PoolId ?? "";
        string name = item.PoolName ?? "";
        // 重构池在同步时被合并，池名写死为「重构申领」，PoolId 含 rerun。
        if (id.Contains("rerun", StringComparison.OrdinalIgnoreCase) || name.Contains("重构"))
        {
            return "rerun";
        }
        // 常驻武器池（如星声申领）PoolId 含 constant。
        if (id.Contains("constant", StringComparison.OrdinalIgnoreCase))
        {
            return "constant";
        }
        // 其余版本限定池统一归为「限定申领」。
        return "limited";
    }

    private static EndfieldGachaPoolStats CreatePoolStats(string key, string name,
        IEnumerable<EndfieldGachaItem> source, ref int pity6, ref int pity5, bool excludeFreePulls)
    {
        List<EndfieldGachaItem> items = SortAscending(source);
        foreach (EndfieldGachaItem item in items)
        {
            bool countsForPity = !excludeFreePulls || !item.IsFree;
            if (countsForPity)
            {
                pity6++;
                pity5++;
            }
            if (item.Rarity == 6)
            {
                item.Pity = countsForPity ? pity6 : 0;
                if (countsForPity)
                {
                    pity6 = 0;
                }
            }
            else if (item.Rarity == 5)
            {
                item.Pity = countsForPity ? pity5 : 0;
                if (countsForPity)
                {
                    pity5 = 0;
                }
            }
        }

        List<EndfieldGachaItem> list6 = items.Where(x => x.Rarity == 6).Reverse().ToList();
        List<EndfieldGachaItem> list5 = items.Where(x => x.Rarity == 5).Reverse().ToList();
        var stats = new EndfieldGachaPoolStats
        {
            Key = key,
            Name = name,
            Count = items.Count,
            StartTimeText = items[0].TimeText,
            EndTimeText = items[^1].TimeText,
            Count6 = list6.Count,
            Count5 = list5.Count,
            Count4 = items.Count(x => x.Rarity == 4),
            Pity6 = pity6,
            Pity5 = pity5,
            Average6 = list6.Where(x => !x.IsFree).Select(x => x.Pity).DefaultIfEmpty().Average(),
            List6 = list6,
            List5 = list5,
        };
        stats.List6.Insert(0, CreatePityItem(6, pity6, items[^1]));
        stats.List5.Insert(0, CreatePityItem(5, pity5, items[^1]));
        return stats;
    }

    private static EndfieldGachaItem CreatePityItem(int rarity, int pity, EndfieldGachaItem latest)
    {
        return new EndfieldGachaItem
        {
            ItemName = "已垫",
            Rarity = rarity,
            Pity = pity,
            GachaTime = latest.GachaTime,
            RecordType = latest.RecordType,
            PoolType = latest.PoolType,
            IsPityPlaceholder = true,
        };
    }

    private static List<EndfieldGachaItem> SortAscending(IEnumerable<EndfieldGachaItem> items)
    {
        return items.OrderBy(x => ParseTimestamp(x.GachaTime))
            .ThenBy(x => x.SeqId.Length)
            .ThenBy(x => x.SeqId, StringComparer.Ordinal)
            .ToList();
    }

    private static long ParseTimestamp(string value)
    {
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result) ? result : 0;
    }

    // 卡片区至少铺满可视高度，底部保留与绝区零调频记录相同的窗口间距；内容超出时仍由 ScrollViewer 往下滚动。
    private void ScrollViewer_GachaStats_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Grid_GachaStats.MinHeight = e.NewSize.Height;
        UpdateGachaStatsCardLayout();
    }

    // 卡片统一宽度：可用宽度按可见栏数均分。_visibleGroupCount 在重建时一次算好。
    private double GachaCardWidth
    {
        get
        {
            int count = _visibleGroupCount > 0 ? _visibleGroupCount : DisplayGroups.Count;
            if (count <= 0 || ScrollViewer_GachaStats is null)
            {
                return 200;
            }
            double available = ScrollViewer_GachaStats.ActualWidth - 40 - (count - 1) * 12;
            return Math.Max(200, available / count);
        }
    }

    // 每张卡 Loaded 时设成统一宽度；所有卡用同一个值，横向总宽正好铺满一行。
    private void GachaCard_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ItemsControl_GachaStats is null)
            {
                return;
            }
            double width = GachaCardWidth;
            // 从模板根 Grid 向上找最近的 ContentPresenter（ItemsControl 容器），设统一宽度。
            DependencyObject? node = sender as DependencyObject;
            while (node is not null)
            {
                if (node is ContentPresenter presenter)
                {
                    presenter.Width = width;
                    break;
                }
                node = VisualTreeHelper.GetParent(node);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GachaCard_Loaded");
        }
    }

    // 把所有已生成容器统一设为同一宽度；全部设置成功返回 true，容器未就绪返回 false。
    private bool UpdateGachaStatsCardLayout()
    {
        try
        {
            if (ItemsControl_GachaStats is null)
            {
                return false;
            }
            int count = _visibleGroupCount > 0 ? _visibleGroupCount : DisplayGroups.Count;
            if (count <= 0)
            {
                return false;
            }
            double width = GachaCardWidth;
            int setCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (ItemsControl_GachaStats.ContainerFromIndex(i) is FrameworkElement fe)
                {
                    fe.Width = width;
                    setCount++;
                }
            }
            return setCount == count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update gacha stats card layout");
            return false;
        }
    }

    [RelayCommand]
    private async Task SyncGachaAsync()
    {
        if (IsSyncing)
        {
            return;
        }
        if (SelectedAccount is not null && _service.HasSavedLoginToken(SelectedAccount.AccountKey))
        {
            EndfieldGachaAccount account = SelectedAccount;
            await ExecuteSyncAsync((progress, token) => _service.SyncAccountAsync(account, progress, token));
            return;
        }
        if (Region != EndfieldGachaRegion.China && SelectedAccount is { } logAccount)
        {
            await ExecuteSyncAsync((progress, token) =>
                _service.SyncFromGameLogAsync(Region, progress, token, logAccount.AccountKey));
            return;
        }
        await LoginAccountInternalAsync();
    }

    [RelayCommand]
    private async Task LoginAccountAsync()
    {
        if (!IsSyncing)
        {
            await LoginAccountInternalAsync(syncAccountRecords: IsAccountRecordView);
        }
    }

    private async Task LoginAccountInternalAsync(bool syncAccountRecords = false)
    {
        try
        {
            var dialog = new EndfieldLoginDialog(Region) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            if (!string.IsNullOrWhiteSpace(dialog.LoginToken))
            {
                await AddAccountAndSyncAsync(dialog.LoginToken, syncAccountRecords);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to login Hypergryph account: {ErrorType}", ex.GetType().Name);
            SetSyncResult(InfoBarSeverity.Error, ex.Message);
        }
    }

    [RelayCommand]
    private async Task InputLoginTokenAsync()
    {
        if (IsSyncing)
        {
            return;
        }
        var passwordBox = new PasswordBox
        {
            MinWidth = 360,
            PlaceholderText = "登录 Token",
            PasswordRevealMode = PasswordRevealMode.Peek,
        };
        var dialog = new ContentDialog
        {
            Title = Region == EndfieldGachaRegion.Global ? "输入 GRYPHLINE 登录 Token" : "输入鹰角账号登录 Token",
            Content = passwordBox,
            PrimaryButtonText = "确定",
            SecondaryButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(passwordBox.Password))
        {
            await AddAccountAndSyncAsync(passwordBox.Password);
        }
    }

    private async Task AddAccountAndSyncAsync(string loginToken, bool syncAccountRecords = false)
    {
        PrepareSync();
        try
        {
            var progress = new Progress<string>(text => SetSyncProgress(text));
            List<EndfieldGachaAccount> accounts = await _service.AddAccountsFromLoginTokenAsync(
                Region, loginToken, progress, _syncCancellationTokenSource!.Token);
            // 服务端可能返回空列表（Token 无效、账号下无角色等），直接取 [0] 会抛
            // ArgumentOutOfRangeException 并只显示一句系统错误，这里给出明确提示后正常收尾。
            if (accounts.Count == 0)
            {
                SetSyncResult(InfoBarSeverity.Warning, "登录成功，但没有找到可用的账号或角色，请确认 Token 对应的账号信息。");
                return;
            }
            EndfieldGachaAccount account = accounts[0];
            LoadAccounts(account.AccountKey);
            EndfieldAccountRecordSyncResult? accountRecordResult = null;
            string? accountRecordError = null;
            if (syncAccountRecords)
            {
                try
                {
                    accountRecordResult = await _service.SyncAccountRecordsAsync(
                        account, progress, _syncCancellationTokenSource.Token);
                    ApplyAccountRecords(account, accountRecordResult);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    accountRecordError = ex.Message;
                    _logger.LogWarning("Failed to sync Endfield account records after login: {ErrorType}",
                        ex.GetType().Name);
                }
            }
            EndfieldGachaSyncResult result = await _service.SyncAccountAsync(
                account, progress, _syncCancellationTokenSource.Token);
            LoadAccounts(result.Account.AccountKey);
            if (!syncAccountRecords)
            {
                ShowSyncResult(result);
            }
            else if (accountRecordResult is not null)
            {
                ShowSyncResult(result, accountRecordResult);
            }
            else
            {
                SetSyncResult(InfoBarSeverity.Warning, $"寻访记录已同步，账号记录读取失败：{accountRecordError}");
            }
        }
        catch (OperationCanceledException)
        {
            SetSyncResult(InfoBarSeverity.Informational, "同步已取消。");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to add Endfield account: {ErrorType}", ex.GetType().Name);
            SetSyncResult(InfoBarSeverity.Error, ex.Message);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [RelayCommand]
    private async Task SyncAccountRecordsAsync()
    {
        if (IsSyncing)
        {
            return;
        }
        if (SelectedAccount is null || !_service.HasSavedLoginToken(SelectedAccount.AccountKey))
        {
            await LoginAccountInternalAsync(syncAccountRecords: true);
            return;
        }
        await ExecuteAccountRecordSyncAsync(SelectedAccount);
    }

    private async Task ExecuteAccountRecordSyncAsync(EndfieldGachaAccount account)
    {
        PrepareSync();
        try
        {
            var progress = new Progress<string>(text => SetSyncProgress(text));
            EndfieldAccountRecordSyncResult result = await _service.SyncAccountRecordsAsync(
                account, progress, _syncCancellationTokenSource!.Token);
            if (SelectedAccount?.AccountKey == account.AccountKey)
            {
                ApplyAccountRecords(account, result);
            }
            SetSyncResult(
                result.FailedCategories.Length == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                result.FailedCategories.Length == 0
                    ? $"账号记录同步完成，共读取 {result.Items.Count} 条。"
                    : $"账号记录已部分更新，以下分类读取失败：{string.Join("、", result.FailedCategories)}。");
        }
        catch (OperationCanceledException)
        {
            SetSyncResult(InfoBarSeverity.Informational, "同步已取消。");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to sync Endfield account records: {ErrorType}", ex.GetType().Name);
            SetSyncResult(InfoBarSeverity.Error, ex.Message);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    [RelayCommand]
    private async Task SyncFromGameLogAsync()
    {
        if (!IsSyncing)
        {
            await ExecuteSyncAsync((progress, token) => _service.SyncFromGameLogAsync(Region, progress, token));
        }
    }

    [RelayCommand]
    private static async Task OpenBilibiliBindingAsync()
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri("https://user.hypergryph.com/bindCharacters?game=endfield"));
    }

    private async Task ExecuteSyncAsync(
        Func<IProgress<string>, CancellationToken, Task<EndfieldGachaSyncResult>> syncOperation)
    {
        PrepareSync();
        try
        {
            var progress = new Progress<string>(text => SetSyncProgress(text));
            EndfieldGachaSyncResult result = await syncOperation(progress, _syncCancellationTokenSource!.Token);
            LoadAccounts(result.Account.AccountKey);
            ShowSyncResult(result);
        }
        catch (OperationCanceledException)
        {
            SetSyncResult(InfoBarSeverity.Informational, "同步已取消。");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to sync Endfield gacha records: {ErrorType}", ex.GetType().Name);
            SetSyncResult(InfoBarSeverity.Error, ex.Message);
        }
        finally
        {
            IsSyncing = false;
        }
    }

    // 与原神祈愿记录一致：同步状态用浮动 Toast，页面顶部不再内嵌 InfoBar。
    private void PrepareSync()
    {
        // 换新 CTS 前先取消旧的：与 OnUnloaded 的处理保持一致，
        // 避免旧同步任务拿着已释放的 token 继续跑而抛 ObjectDisposedException。
        _syncCancellationTokenSource?.Cancel();
        _syncCancellationTokenSource?.Dispose();
        _syncCancellationTokenSource = new CancellationTokenSource();
        IsSyncing = true;

        var cancelButton = new Button
        {
            Content = "取消",
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        cancelButton.Click += (_, _) =>
        {
            _syncCancellationTokenSource?.Cancel();
            SetSyncResult(InfoBarSeverity.Informational, "同步已取消。");
        };
        _syncCancelButton = cancelButton;
        _syncToast = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            Background = Application.Current.Resources["CustomAcrylicBrush"] as Brush,
            Message = "正在准备同步",
            ActionButton = cancelButton,
        };
        InAppToast.MainWindow?.Show(_syncToast);
    }

    private void SetSyncProgress(string text)
    {
        if (_syncToast is { } toast)
        {
            toast.Message = text;
        }
    }

    private void SetSyncResult(InfoBarSeverity severity, string message, string? title = null)
    {
        if (_syncToast is { } toast)
        {
            toast.Severity = severity;
            toast.Message = message;
            if (title is not null)
            {
                toast.Title = title;
            }
            toast.ActionButton = null;
        }
        _syncCancelButton = null;
    }

    private void ShowSyncResult(EndfieldGachaSyncResult result)
    {
        if (result.FailedPools.Length == 0)
        {
            SetSyncResult(InfoBarSeverity.Success,
                $"共获取到 {result.TotalCount} 条记录，其中新增 {result.NewCount} 条。",
                $"Uid {result.Account.AccountKey}");
        }
        else
        {
            SetSyncResult(InfoBarSeverity.Warning,
                $"同步完成，但以下卡池获取失败：{string.Join("、", result.FailedPools)}。请稍后重试。");
        }
    }

    private void ShowSyncResult(EndfieldGachaSyncResult result, EndfieldAccountRecordSyncResult accountRecordResult)
    {
        if (result.FailedPools.Length == 0 && accountRecordResult.FailedCategories.Length == 0)
        {
            SetSyncResult(InfoBarSeverity.Success,
                $"共获取到 {result.TotalCount} 条记录，其中新增 {result.NewCount} 条；账号记录 {accountRecordResult.Items.Count} 条。",
                $"Uid {result.Account.AccountKey}");
            return;
        }

        var failures = new List<string>();
        failures.AddRange(result.FailedPools);
        failures.AddRange(accountRecordResult.FailedCategories);
        SetSyncResult(InfoBarSeverity.Warning,
            $"同步已部分完成，以下内容读取失败：{string.Join("、", failures.Distinct())}。");
    }

    [RelayCommand]
    private void CancelSync()
    {
        _syncCancellationTokenSource?.Cancel();
    }

    // 隐藏卡池：ListView 首次加载时按配置回填选中项（默认全选）。
    private void ListView_GachaBanners_Loaded(object sender, RoutedEventArgs e)
    {
        if (ListView_GachaBanners is null)
        {
            return;
        }
        HashSet<string> visible = GetVisibleBannerKeys();
        ListView_GachaBanners.SelectionChanged -= ListView_GachaBanners_SelectionChanged;
        ListView_GachaBanners.SelectedItems.Clear();
        foreach (EndfieldGachaPoolOption option in GachaBanners)
        {
            if (visible.Contains(option.Key))
            {
                ListView_GachaBanners.SelectedItems.Add(option);
            }
        }
        ListView_GachaBanners.SelectionChanged += ListView_GachaBanners_SelectionChanged;
    }

    // 隐藏卡池：ListView 多选，选中的就是要显示的卡池，保存配置后重建可见栏。
    private void ListView_GachaBanners_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListView_GachaBanners is null)
        {
            return;
        }
        string value = string.Join(',', ListView_GachaBanners.SelectedItems.Cast<EndfieldGachaPoolOption>().Select(x => x.Key));
        AppConfig.SetValue(value, BannersSettingKey, Region.ToString());
        RebuildDisplayGroups();
    }

    // 设置菜单「语言」应用：把抽到的角色和武器名字换成指定语言显示。
    [RelayCommand]
    private async Task ChangeGachaItemNameAsync()
    {
        try
        {
            string lang = string.IsNullOrWhiteSpace(GachaLanguage)
                ? System.Globalization.CultureInfo.CurrentUICulture.Name
                : GachaLanguage;
            (string resolvedLang, int count) = await _service.ChangeGachaItemNameAsync(Region, lang);
            InAppToast.MainWindow?.Success($"已把 {count} 个角色和武器名字换成 {resolvedLang}");
            LoadSelectedAccount();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change Endfield gacha item name");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    // 设置菜单「复制 URL」：复制 SDK 日志里的寻访链接。
    // 整段都是同步操作（读文件 + 写剪贴板 + 提示），不需要 async；
    // 命令名仍是 CopyGachaUrlCommand，与 XAML 绑定一致。
    [RelayCommand]
    private void CopyGachaUrl()
    {
        try
        {
            string? url = EndfieldGachaService.GetGachaUrlFromLog(Region);
            if (string.IsNullOrWhiteSpace(url))
            {
                InAppToast.MainWindow?.Warning("未找到寻访记录链接，请先在游戏里打开一次寻访记录。");
                return;
            }
            ClipboardHelper.SetText(url);
            InAppToast.MainWindow?.Success("已复制寻访记录链接");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Copy Endfield gacha url");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    // 设置菜单「删除缓存文件夹」：打开 SDK 日志目录。
    [RelayCommand]
    private async Task OpenCacheFolderAsync()
    {
        try
        {
            string folder = EndfieldGachaService.GetCacheFolder(Region);
            if (Directory.Exists(folder))
            {
                await Windows.System.Launcher.LaunchFolderAsync(
                    await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder));
            }
            else
            {
                InAppToast.MainWindow?.Warning("缓存文件夹不存在，请先启动一次游戏。");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Open Endfield cache folder");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    // 设置菜单「删除记录」：删除当前账号或全部账号的寻访记录。
    [RelayCommand]
    private async Task DeleteGachaRecordsAsync(string scope)
    {
        try
        {
            bool all = scope == "all";
            string accountKey = SelectedAccount?.AccountKey ?? "";
            string content = all
                ? "即将删除所有账号的寻访记录，此操作不可恢复。"
                : $"即将删除账号「{SelectedAccount?.RoleName}」的寻访记录，此操作不可恢复。";
            var dialog = new ContentDialog
            {
                Title = "警告",
                Content = content,
                PrimaryButtonText = "删除",
                SecondaryButtonText = "取消",
                DefaultButton = ContentDialogButton.Secondary,
                XamlRoot = this.XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return;
            }
            int count = all ? _service.DeleteGachaItems() : _service.DeleteGachaItems(accountKey);
            InAppToast.MainWindow?.Success($"已删除 {count} 条寻访记录");
            LoadAccounts(SelectedAccount?.AccountKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete Endfield gacha records");
            InAppToast.MainWindow?.Error(ex);
        }
    }
}
