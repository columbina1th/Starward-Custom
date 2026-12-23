using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace Starward.Features.Gacha.Endfield;

public enum EndfieldGachaRegion
{
    China = 0,
    Bilibili = 1,
    Global = 2,
}

public sealed class EndfieldGachaAccount
{
    public string AccountKey { get; set; } = "";

    public string AccountUid { get; set; } = "";

    public EndfieldGachaRegion Region { get; set; }

    public string RoleId { get; set; } = "";

    public string RoleName { get; set; } = "";

    public string ServerId { get; set; } = "1";

    public string ServerName { get; set; } = "";

    public DateTimeOffset LastSyncTime { get; set; }

    public string DisplayName
    {
        get
        {
            string uid = string.IsNullOrWhiteSpace(RoleId) ? AccountUid : RoleId;
            return uid;
        }
    }

    public override string ToString() => DisplayName;
}


public sealed class EndfieldGachaItem
{
    public string AccountKey { get; set; } = "";

    public string RecordType { get; set; } = "";

    public string SeqId { get; set; } = "";

    public bool IsSyntheticSeqId { get; set; }

    public string ItemId { get; set; } = "";

    public string ItemName { get; set; } = "";

    public string ItemType { get; set; } = "";

    public string Icon { get; set; } = "";

    public int Rarity { get; set; }

    public bool IsNew { get; set; }

    public bool IsFree { get; set; }

    public string PoolId { get; set; } = "";

    public string PoolName { get; set; } = "";

    public string PoolType { get; set; } = "";

    public string GachaTime { get; set; } = "";

    public int Pity { get; set; }

    public bool IsPityPlaceholder { get; set; }

    public string PityText => IsFree ? "加急" : IsPityPlaceholder || Pity > 0
        ? Pity.ToString(CultureInfo.CurrentCulture)
        : "-";

    public string TimeText => FormatTimestamp(GachaTime);

    public string RarityText => $"{Rarity} 星";

    public string ExtraText => IsFree ? "加急招募" : IsNew ? "NEW" : "";

    public bool HasIcon => !string.IsNullOrWhiteSpace(Icon);

    // 保底占位行不显示左侧星级色块，和原神「已垫」行保持一致。
    public bool HasRarityBadge => !IsPityPlaceholder && !HasIcon;

    // 「抽卡记录总和」面板里同一物品重复获得的次数（原神右侧面板同款）。
    public int ItemCount { get; set; }

    // 总和面板按稀有度配色（6 金 / 5 紫 / 4 蓝），与原神面板同观感。
    // 画刷做成静态共享实例：这两个属性会被 XAML 绑定反复读取，每次 new 会产生大量
    // 一次性 SolidColorBrush。画刷按稀有度只有固定的三种，缓存后全局复用即可。
    private static readonly Brush StatsGoldBackground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 214, 163, 78));
    private static readonly Brush StatsPurpleBackground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 150, 92, 194));
    private static readonly Brush StatsBlueBackground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 94, 170, 237));

    // 次数文字按底色配高对比色（金底深褐 / 紫底白 / 蓝底深蓝），避免同色看不清。
    private static readonly Brush StatsGoldForeground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 92, 58, 12));
    private static readonly Brush StatsPurpleForeground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
    private static readonly Brush StatsBlueForeground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 52, 94));

    public Brush ItemStatsBackground => Rarity >= 6
        ? StatsGoldBackground
        : Rarity == 5 ? StatsPurpleBackground : StatsBlueBackground;

    public Brush ItemCountForeground => Rarity >= 6
        ? StatsGoldForeground
        : Rarity == 5 ? StatsPurpleForeground : StatsBlueForeground;

    private static string FormatTimestamp(string value)
    {
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long timestamp))
        {
            try
            {
                long milliseconds = value.Length <= 10 ? timestamp * 1000 : timestamp;
                return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
        return value;
    }
}


public sealed class EndfieldGachaPoolStats
{
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    public int Count { get; set; }

    public string StartTimeText { get; set; } = "";

    public string EndTimeText { get; set; } = "";

    public int Count6 { get; set; }

    public int Count5 { get; set; }

    public int Count4 { get; set; }

    public int Pity6 { get; set; }

    public int Pity5 { get; set; }

    public double Average6 { get; set; }

    public double Ratio6 => Count == 0 ? 0 : (double)Count6 / Count;

    public double Ratio5 => Count == 0 ? 0 : (double)Count5 / Count;

    public double Ratio4 => Count == 0 ? 0 : (double)Count4 / Count;

    public List<EndfieldGachaItem> List6 { get; set; } = [];

    public List<EndfieldGachaItem> List5 { get; set; } = [];
}


public sealed class EndfieldGachaGroup : ObservableObject
{
    // 卡池标识，对应隐藏卡池设置里保存的 key。
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    public List<EndfieldGachaPoolStats> Cards { get; set; } = [];

    // 每栏一张合并卡并拉伸填满，各栏即可等高。常驻栏放两张（角色/武器），按切换下标取对应卡。
    public EndfieldGachaPoolStats? PrimaryCard
    {
        get
        {
            if (Cards.Count == 0)
            {
                return null;
            }
            if (HasSwitch && Cards.Count > 1)
            {
                return Cards[Math.Clamp(_selectedSwitchIndex, 0, Cards.Count - 1)];
            }
            return Cards[0];
        }
    }

    // 常驻栏：角色与武器保底互相独立，用切换控件在同一张卡位上二选一显示。
    public bool HasSwitch { get; set; }

    public string SwitchFirstText { get; set; } = "角色";

    public string SwitchSecondText { get; set; } = "武器";

    private int _selectedSwitchIndex;
    public int SelectedSwitchIndex
    {
        get => _selectedSwitchIndex;
        set
        {
            if (SetProperty(ref _selectedSwitchIndex, value))
            {
                OnPropertyChanged(nameof(PrimaryCard));
            }
        }
    }
}


public sealed class EndfieldGachaPoolOption
{
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    public override string ToString() => Name;
}


public sealed class EndfieldGachaStats
{
    public int Total { get; set; }

    public int Count6 { get; set; }

    public int Count5 { get; set; }

    public int Count4 { get; set; }

    public string PityText { get; set; } = "-";

    public string SixRate => Total == 0 ? "0.00%" : ((double)Count6 / Total).ToString("P2", CultureInfo.CurrentCulture);

    public string RaritySummary => $"6 星 {Count6}  ·  5 星 {Count5}  ·  4 星 {Count4}";
}


internal sealed record EndfieldGachaSyncResult(EndfieldGachaAccount Account, int NewCount, int TotalCount, string[] FailedPools);
