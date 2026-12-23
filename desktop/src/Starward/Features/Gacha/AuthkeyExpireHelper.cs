using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Starward.Features.Gacha;

/// <summary>
/// 定制：解析抽卡链接 authkey 的剩余有效期。
/// 链接本身不携带可读的到期时刻：URL 里的 timestamp 不是 authkey 的有效期起点，
/// authkey 为服务端加密串，官方接口也不返回到期时间。因此以链接入库时间为起点 + 24 小时估算，
/// 并用服务端真实请求结果校准：报 Authkey Timeout 立即标过期；
/// 若估算已过期但实际仍可用，则把该链接入库时间持久化更新为当前时间，避免重启后倒计时回跳。
/// 只有链接内容真正变化、或从游戏内重新读取到链接时才会刷新入库时间，
/// 单纯点「更新记录」沿用旧链接不会重置未过期的倒计时。
/// </summary>
public static class AuthkeyExpireHelper
{
    private const double ValidHours = 24;

    private static readonly HashSet<string> _expired = new();

    public static void MarkExpired(string biz)
    {
        lock (_expired) { _expired.Add(biz); }
    }

    public static void Clear(string biz)
    {
        lock (_expired) { _expired.Remove(biz); }
    }

    /// <summary>从抽卡链接中解析签发时间戳（Unix 秒），仅作兜底。</summary>
    public static long? GetTimestamp(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }
        try
        {
            var match = Regex.Match(url, @"[?&]timestamp=(\d+)");
            if (match.Success && long.TryParse(match.Groups[1].Value, out long ts) && ts > 0)
            {
                return ts;
            }
        }
        catch { }
        return null;
    }

    /// <summary>估算是否已被判定过期（用于决定是否把确认有效的时间持久化）。</summary>
    public static bool IsEstimatedExpired(DateTime? updateTime, long? fallbackTimestamp = null)
    {
        DateTime? start = updateTime;
        if (start is null && fallbackTimestamp is > 0)
        {
            try { start = DateTimeOffset.FromUnixTimeSeconds(fallbackTimestamp.Value).LocalDateTime; }
            catch { }
        }
        return start is null || start.Value.AddHours(ValidHours) <= DateTime.Now;
    }

    /// <summary>按入库时间格式化剩余时间文本；没有入库时间时再用 URL 时间戳兜底。</summary>
    public static string FormatRemainText(DateTime? updateTime, long? fallbackTimestamp = null, string? biz = null)
    {
        if (biz is not null)
        {
            lock (_expired)
            {
                if (_expired.Contains(biz)) return "链接已过期";
            }
        }
        DateTime? start = updateTime;
        if (start is null && fallbackTimestamp is > 0)
        {
            try
            {
                start = DateTimeOffset.FromUnixTimeSeconds(fallbackTimestamp.Value).LocalDateTime;
            }
            catch { }
        }
        if (start is null)
        {
            return "有效期未知";
        }
        try
        {
            var expire = start.Value.AddHours(ValidHours);
            var remain = expire - DateTime.Now;
            if (remain.TotalSeconds <= 0)
            {
                return "链接已过期";
            }
            int days = (int)remain.TotalDays;
            int hours = remain.Hours;
            int minutes = remain.Minutes;
            if (days > 0)
            {
                return $"还剩 {days} 天 {hours} 小时";
            }
            if (hours > 0)
            {
                return $"还剩 {hours} 小时 {minutes} 分";
            }
            return $"还剩 {minutes} 分";
        }
        catch { }
        return "有效期未知";
    }
}
