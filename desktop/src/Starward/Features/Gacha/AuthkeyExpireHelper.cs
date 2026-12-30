using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Starward.Features.Gacha;

/// <summary>
/// 定制：解析抽卡链接 authkey 的剩余有效期。
/// 链接本身不携带可读的到期时刻：URL 里的 timestamp 不是 authkey 的有效期起点，
/// authkey 为服务端加密串，官方接口也不返回到期时间。因此以链接入库时间为起点 + 24 小时估算，
/// 服务端报 Authkey Timeout 立即标过期。
/// 每个 UID 的链接独立计时、独立标记过期；单纯点「更新记录」沿用旧链接不会重置倒计时。
/// </summary>
public static class AuthkeyExpireHelper
{
    private const double ValidHours = 24;

    private static readonly HashSet<string> _expired = new();

    private static string Key(string? biz, long? uid) => $"{biz ?? ""}:{uid ?? 0}";

    public static void MarkExpired(string biz, long? uid)
    {
        lock (_expired) { _expired.Add(Key(biz, uid)); }
    }

    public static void Clear(string biz, long? uid)
    {
        lock (_expired) { _expired.Remove(Key(biz, uid)); }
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

    /// <summary>提取决定抽卡链接身份的 authkey 稳定前缀。游戏 WebCache 里同一链接会重复存多份，
    /// 各份记录的中后段可能被缓存块改写、尾部截断长度也不固定，只有开头一段稳定；
    /// 真正换新链接时 authkey 开头必然改变，因此只比对前 96 个字符。</summary>
    public static string? GetLinkIdentity(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }
        try
        {
            var match = Regex.Match(url, @"[?&]authkey=([^&\s""\0]+)");
            if (match.Success)
            {
                var authkey = match.Groups[1].Value;
                if (authkey.Length >= 32)
                {
                    return authkey[..Math.Min(96, authkey.Length)];
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>按入库时间格式化剩余时间文本；没有入库时间时再用 URL 时间戳兜底。</summary>
    public static string FormatRemainText(DateTime? updateTime, long? fallbackTimestamp = null, string? biz = null, long? uid = null)
    {
        if (biz is not null)
        {
            lock (_expired)
            {
                if (_expired.Contains(Key(biz, uid))) return "链接已过期";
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
