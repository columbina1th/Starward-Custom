using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Starward.Features.Database;

namespace Starward.Features.Setting;

internal sealed class MobileSyncConfig
{
    public string ServerUrl { get; set; } = "";
    public string PairCode { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceToken { get; set; } = "";
    public string DatabasePath { get; set; } = @"D:\Starward\Starward个人数据\StarwardDatabase.db";
    public Dictionary<string, string> Baseline { get; set; } = new();
    public int Version { get; set; }
    public long LastSync { get; set; }
}

internal sealed class MobileSyncEngine
{
    // 同步中转地址由程序内置，用户无需填写；上线后在此写入公网地址即可，
    // 旧配置里 ServerUrl 为空时会自动套用该默认值。
    public const string DefaultServerUrl = "https://starward-sync-relay.app.workbuddy.host/?sharecode=UV57BYJVXO";

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "EndfieldGachaAuth", "PassportUserInfo", "GameRecordUser", "GameRecordRole",
        "GameAccount", "CacheEntry", "KVT", "Setting", "sqlite_sequence"
    };
    private static readonly JsonSerializerOptions JsonOpts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly MobileSyncConfig _cfg;
    private readonly string _cfgPath;

    public MobileSyncEngine(MobileSyncConfig cfg, string cfgPath) { _cfg = cfg; _cfgPath = cfgPath; }

    // 地址可能自带访问码查询参数（如 ?sharecode=...），把 API 路径插在查询串之前。
    public string ApiUrl(string path)
    {
        string s = _cfg.ServerUrl.Trim().TrimEnd('/');
        int q = s.IndexOf('?');
        return q < 0 ? s + path : s[..q].TrimEnd('/') + path + s[q..];
    }

    public void SaveConfig()
    {
        File.WriteAllText(_cfgPath, JsonSerializer.Serialize(_cfg, JsonOpts), new UTF8Encoding(false));
    }

    private static byte[] DeriveKey(string code)
    {
        byte[] salt = Encoding.UTF8.GetBytes("starward-mobile-sync-v1");
        return Rfc2898DeriveBytes.Pbkdf2(code.Trim().ToUpperInvariant(), salt, 100_000, HashAlgorithmName.SHA256, 32);
    }

    private static string Encrypt(byte[] key, string plain)
    {
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] pt = Encoding.UTF8.GetBytes(plain);
        byte[] ct = new byte[pt.Length];
        byte[] tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(iv, pt, ct, tag);
        // 布局与 Android AES/GCM/NoPadding 一致：iv(12) + ciphertext + tag(16)
        byte[] blob = new byte[iv.Length + ct.Length + tag.Length];
        Buffer.BlockCopy(iv, 0, blob, 0, iv.Length);
        Buffer.BlockCopy(ct, 0, blob, iv.Length, ct.Length);
        Buffer.BlockCopy(tag, 0, blob, iv.Length + ct.Length, tag.Length);
        return Convert.ToBase64String(blob);
    }

    private static string Decrypt(byte[] key, string blob)
    {
        byte[] data = Convert.FromBase64String(blob);
        byte[] iv = data[..12];
        byte[] ct = data[12..^16];
        byte[] tag = data[^16..];
        byte[] pt = new byte[ct.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(iv, ct, tag, pt);
        return Encoding.UTF8.GetString(pt);
    }

    // 服务端重启或设备令牌失效时，用本地保存的配对码静默重新登记设备（保留同步基线）
    private async Task<bool> RePairDeviceAsync()
    {
        if (string.IsNullOrWhiteSpace(_cfg.PairCode)) return false;
        try
        {
            var body = JsonSerializer.Serialize(new { code = _cfg.PairCode, deviceName = Environment.MachineName });
            using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrl("/api/pair"));
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            _cfg.DeviceId = doc.RootElement.GetProperty("deviceId").GetString() ?? "";
            _cfg.DeviceToken = doc.RootElement.GetProperty("deviceToken").GetString() ?? "";
            _cfg.Version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetInt32() : 0;
            SaveConfig();
            return !string.IsNullOrEmpty(_cfg.DeviceId);
        }
        catch { return false; }
    }

    public async Task<bool> PairAsync()
    {
        var body = JsonSerializer.Serialize(new { code = _cfg.PairCode, deviceName = Environment.MachineName });
        using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrl("/api/pair"));
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        string text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new Exception("配对失败：" + text);
        using var doc = JsonDocument.Parse(text);
        _cfg.DeviceId = doc.RootElement.GetProperty("deviceId").GetString() ?? "";
        _cfg.DeviceToken = doc.RootElement.GetProperty("deviceToken").GetString() ?? "";
        _cfg.Baseline = new Dictionary<string, string>();
        SaveConfig();
        return true;
    }

    internal async Task<(int status, JsonDocument doc)> ApiAsync(string method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), ApiUrl(path));
        req.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        if (!string.IsNullOrEmpty(_cfg.DeviceId))
        {
            req.Headers.TryAddWithoutValidation("X-Device-Id", _cfg.DeviceId);
            req.Headers.TryAddWithoutValidation("X-Device-Token", _cfg.DeviceToken);
        }
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        string text = await res.Content.ReadAsStringAsync();
        return ((int)res.StatusCode, JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text));
    }

    private SqliteConnection OpenDb(bool readOnly)
    {
        var con = DatabaseService.CreateConnection();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 8000;";
        cmd.ExecuteNonQuery();
        return con;
    }

    private static string HashJson(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();

    private static string SerializeRows(List<Dictionary<string, object?>> rows)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            foreach (var row in rows)
            {
                w.WriteStartObject();
                foreach (var kv in row)
                {
                    w.WritePropertyName(kv.Key);
                    if (kv.Value is null or DBNull) w.WriteNullValue();
                    else w.WriteStringValue(Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private (string json, Dictionary<string, string> ddl, Dictionary<string, string> hashes, Dictionary<string, List<Dictionary<string, object?>>> tables) BuildPayload()
    {
        var ddl = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.OrdinalIgnoreCase);
        var pkMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using var con = OpenDb(true);
        var master = new List<(string name, string sql)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type='table';";
            using var r = cmd.ExecuteReader();
            while (r.Read()) master.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));
        }
        foreach (var (name, sql) in master)
        {
            if (Excluded.Contains(name) || string.IsNullOrWhiteSpace(sql) || !sql.TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)) continue;
            var cols = new List<string>();
            var pk = new List<(string name, int order)>();
            using (var cmd = con.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA table_info(\"{name.Replace("\"", "\"\"")}\");";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    cols.Add(r.GetString(1));
                    int p = r.GetInt32(5);
                    if (p > 0) pk.Add((r.GetString(1), p));
                }
            }
            pkMap[name] = pk.OrderByDescending(x => x.order).Select(x => x.name).ToList();
            var rows = new List<Dictionary<string, object?>>();
            using (var cmd = con.CreateCommand())
            {
                cmd.CommandText = $"SELECT * FROM \"{name.Replace("\"", "\"\"")}\";";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                    for (int i = 0; i < cols.Count; i++)
                    {
                        row[cols[i]] = r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                    }
                    rows.Add(row);
                }
            }
            string json = SerializeRows(rows);
            ddl[name] = sql;
            tables[name] = rows;
            hashes[name] = HashJson(json);
        }
        var payload = new Dictionary<string, object?>
        {
            ["schema"] = 2,
            ["device"] = Environment.MachineName,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["ddl"] = ddl,
            ["pk"] = pkMap,
            ["hashes"] = hashes,
            ["tables"] = tables
        };
        return (JsonSerializer.Serialize(payload, JsonOpts), ddl, hashes, tables);
    }

    private void ApplyRemote(JsonElement remote, Dictionary<string, string> baseline)
    {
        using var con = OpenDb(false);
        using var tx = con.BeginTransaction();
        try
        {
            if (remote.TryGetProperty("ddl", out var ddlEl))
            {
                foreach (var prop in ddlEl.EnumerateObject())
                {
                    if (Excluded.Contains(prop.Name) || prop.Name.Equals("GachaLogUrl", StringComparison.OrdinalIgnoreCase)) continue;
                    string sql = prop.Value.GetString() ?? "";
                    if (!sql.TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)) continue;
                    using var cmd = con.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "CREATE TABLE IF NOT EXISTS " + sql.TrimStart()[12..].TrimStart();
                    cmd.ExecuteNonQuery();
                }
            }
            if (remote.TryGetProperty("tables", out var tablesEl))
            {
                foreach (var prop in tablesEl.EnumerateObject())
                {
                    string name = prop.Name;
                    // 抽卡链接以电脑端为准，避免手机端回传旧链接覆盖刚更新的 URL
                    if (Excluded.Contains(name) || name.Equals("GachaLogUrl", StringComparison.OrdinalIgnoreCase)) continue;
                    var (cols, pk) = GetColsAndPk(con, tx, name);
                    if (cols.Count == 0 || (cols.Count == 1 && cols[0] == "_dummy")) continue;
                    var localRows = ReadRows(con, tx, name, cols);
                    var remoteRows = ParseRows(prop.Value);
                    string lh = HashJson(SerializeRows(localRows));
                    string rh = remote.TryGetProperty("hashes", out var hEl) && hEl.TryGetProperty(name, out var hv)
                        ? (hv.GetString() ?? HashJson(SerializeRows(remoteRows)))
                        : HashJson(SerializeRows(remoteRows));
                    string? baseHash = baseline.TryGetValue(name, out var b) ? b : null;
                    if (lh == rh) continue;
                    if (lh == baseHash) { ReplaceRows(con, tx, name, cols, remoteRows); continue; }
                    if (rh == baseHash) continue;
                    var seen = new HashSet<string>(localRows.Select(r => RowKey(r, pk)));
                    var extra = remoteRows.Where(r => !seen.Contains(RowKey(r, pk))).ToList();
                    UpsertRows(con, tx, name, cols, extra);
                }
            }
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }
    }

    private static (List<string> cols, List<string> pk) GetColsAndPk(SqliteConnection con, SqliteTransaction tx, string name)
    {
        var cols = new List<string>();
        var pk = new List<(string name, int order)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"PRAGMA table_info(\"{name.Replace("\"", "\"\"")}\");";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                cols.Add(r.GetString(1));
                int p = r.GetInt32(5);
                if (p > 0) pk.Add((r.GetString(1), p));
            }
        }
        return (cols, pk.OrderByDescending(x => x.order).Select(x => x.name).ToList());
    }

    private static List<Dictionary<string, object?>> ReadRows(SqliteConnection con, SqliteTransaction tx, string name, List<string> cols)
    {
        var rows = new List<Dictionary<string, object?>>();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT * FROM \"{name.Replace("\"", "\"\"")}\";";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int i = 0; i < cols.Count; i++) row[cols[i]] = r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
            rows.Add(row);
        }
        return rows;
    }

    private static List<Dictionary<string, object?>> ParseRows(JsonElement arr)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (arr.ValueKind != JsonValueKind.Array) return rows;
        foreach (var el in arr.EnumerateArray())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var p in el.EnumerateObject())
            {
                row[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetRawText(),
                    JsonValueKind.True => "1",
                    JsonValueKind.False => "0",
                    _ => p.Value.GetRawText()
                };
            }
            rows.Add(row);
        }
        return rows;
    }

    private static string RowKey(Dictionary<string, object?> row, List<string> pk)
        => pk.Count > 0 ? string.Join("\u0001", pk.Select(c => Convert.ToString(row.TryGetValue(c, out var v) ? v : "") ?? "")) : JsonSerializer.Serialize(row);

    private static void ReplaceRows(SqliteConnection con, SqliteTransaction tx, string name, List<string> cols, List<Dictionary<string, object?>> rows)
    {
        using (var cmd = con.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = $"DELETE FROM \"{name.Replace("\"", "\"\"")}\";"; cmd.ExecuteNonQuery(); }
        UpsertRows(con, tx, name, cols, rows);
    }

    private static void UpsertRows(SqliteConnection con, SqliteTransaction tx, string name, List<string> cols, List<Dictionary<string, object?>> rows)
    {
        if (rows.Count == 0) return;
        var use = cols.Where(c => rows[0].ContainsKey(c)).ToList();
        string sql = $"INSERT OR REPLACE INTO \"{name.Replace("\"", "\"\"")}\" ({string.Join(",", use.Select(c => "\"" + c.Replace("\"", "\"\"") + "\""))}) VALUES ({string.Join(",", use.Select((_, i) => "@p" + i))});";
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var c in use) cmd.Parameters.Add(new SqliteParameter("@p" + use.IndexOf(c), DBNull.Value));
        foreach (var row in rows)
        {
            for (int i = 0; i < use.Count; i++) cmd.Parameters[i].Value = row.TryGetValue(use[i], out var v) && v != null ? v : DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    public async Task<bool> SyncOnceAsync()
    {
        if (string.IsNullOrWhiteSpace(_cfg.PairCode) || !File.Exists(_cfg.DatabasePath)) return false;
        if (string.IsNullOrWhiteSpace(_cfg.DeviceId) && !await RePairDeviceAsync()) return false;
        byte[] key = DeriveKey(_cfg.PairCode);
        bool repaired = false;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var (status, doc) = await ApiAsync("GET", "/api/state");
            if (status == 401)
            {
                if (repaired || !await RePairDeviceAsync()) return false;
                repaired = true;
                continue;
            }
            if (status != 200) return false;
            int version = doc.RootElement.GetProperty("version").GetInt32();
            string remoteBlob = doc.RootElement.GetProperty("blob").GetString() ?? "";
            var (payloadJson, _, hashes, _) = BuildPayload();
            // 数据库使用 WAL 模式，主库文件修改时间不可靠；直接用表哈希判断是否发生变化
            bool localUnchanged = hashes.Count > 0 && hashes.All(kv => _cfg.Baseline.TryGetValue(kv.Key, out var b) && b == kv.Value);
            if (localUnchanged && version == _cfg.Version && !string.IsNullOrEmpty(remoteBlob)) return true;
            if (!string.IsNullOrEmpty(remoteBlob))
            {
                string plain = Decrypt(key, remoteBlob);
                using var remote = JsonDocument.Parse(plain);
                ApplyRemote(remote.RootElement, _cfg.Baseline);
                (payloadJson, _, hashes, _) = BuildPayload();
            }
            bool same = !string.IsNullOrEmpty(remoteBlob) && hashes.All(kv => _cfg.Baseline.TryGetValue(kv.Key, out var b) && b == kv.Value);
            if (!same)
            {
                string enc = Encrypt(key, payloadJson);
                var (putStatus, putDoc) = await ApiAsync("PUT", "/api/state", new { baseVersion = version, blob = enc });
                if (putStatus == 409) { await Task.Delay(150); continue; }
                if (putStatus != 200) return false;
                _cfg.Version = putDoc.RootElement.GetProperty("version").GetInt32();
            }
            else _cfg.Version = version;
            _cfg.Baseline = hashes;
            _cfg.LastSync = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SaveConfig();
            return true;
        }
        return false;
    }

    public static string GeneratePairCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        char[] chars = new char[10];
        byte[] buf = RandomNumberGenerator.GetBytes(chars.Length);
        for (int i = 0; i < chars.Length; i++) chars[i] = alphabet[buf[i] % alphabet.Length];
        return new string(chars);
    }

    public void ResetPair(string newCode)
    {
        _cfg.PairCode = newCode.Trim().ToUpperInvariant();
        _cfg.DeviceId = "";
        _cfg.DeviceToken = "";
        _cfg.Baseline = new Dictionary<string, string>();
        _cfg.Version = 0;
        SaveConfig();
    }

    public string QrPayload()
    {
        return "starward-sync://pair?server=" + Uri.EscapeDataString(_cfg.ServerUrl.TrimEnd('/'))
             + "&code=" + Uri.EscapeDataString(_cfg.PairCode);
    }

    private static bool _qrEmbeddedLoaded;

    private static void EnsureQrCoderLoaded()
    {
        if (_qrEmbeddedLoaded) return;
        _qrEmbeddedLoaded = true;
        if (AssemblyLoadContext.Default.Assemblies.Any(a => a.GetName().Name == "QRCoder")) return;
        using var stream = typeof(MobileSyncEngine).Assembly.GetManifestResourceStream("Starward.Resources.QRCoder.dll");
        if (stream is null) throw new InvalidOperationException("内嵌二维码库资源缺失。");
        AssemblyLoadContext.Default.LoadFromStream(stream);
    }

    public static WriteableBitmap CreateQrBitmap(string payload, int scale = 7)
    {
        EnsureQrCoderLoaded();
        return CreateQrBitmapCore(payload, scale);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WriteableBitmap CreateQrBitmapCore(string payload, int scale)
    {
        using var gen = new QRCodeGenerator();
        using var qrData = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var modules = qrData.ModuleMatrix;
        int n = modules.Count;
        int quiet = 4;
        int px = (n + quiet * 2) * scale;
        var wb = new WriteableBitmap(px, px);
        using var stream = wb.PixelBuffer.AsStream();
        byte[] row = new byte[px * 4];
        for (int y = 0; y < px; y++)
        {
            int my = y / scale - quiet;
            for (int x = 0; x < px; x++)
            {
                int mx = x / scale - quiet;
                bool dark = my >= 0 && my < n && mx >= 0 && mx < n && modules[my][mx];
                int o = x * 4;
                row[o] = dark ? (byte)0x48 : (byte)0xFF;
                row[o + 1] = dark ? (byte)0x30 : (byte)0xFF;
                row[o + 2] = dark ? (byte)0x20 : (byte)0xFF;
                row[o + 3] = 0xFF;
            }
            stream.Write(row, 0, row.Length);
        }
        stream.Flush();
        return wb;
    }
}


// 应用级常驻自动同步，不依赖「手机同步」设置页是否打开；
// 电脑在抽卡记录页更新 URL 或同步新记录后，几秒内就会自动推送到手机。
internal sealed class MobileSyncBackground
{

    public static readonly string ConfigDir = @"D:\Starward\同步助手";
    public static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    private static readonly Lazy<MobileSyncBackground> LazyInstance = new(() => new MobileSyncBackground());
    public static MobileSyncBackground Instance => LazyInstance.Value;

    public MobileSyncConfig Config { get; }
    public MobileSyncEngine Engine { get; }
    public bool AutoSync { get; set; } = true;

    private readonly Timer _timer;
    private int _busy;

    private MobileSyncBackground()
    {
        Directory.CreateDirectory(ConfigDir);
        var cfg = new MobileSyncConfig();
        try
        {
            if (File.Exists(ConfigPath))
            {
                cfg = JsonSerializer.Deserialize<MobileSyncConfig>(File.ReadAllText(ConfigPath)) ?? cfg;
            }
        }
        catch { }
        if (string.IsNullOrWhiteSpace(cfg.ServerUrl)) cfg.ServerUrl = MobileSyncEngine.DefaultServerUrl;
        if (string.IsNullOrWhiteSpace(cfg.PairCode)) cfg.PairCode = MobileSyncEngine.GeneratePairCode();
        Config = cfg;
        Engine = new MobileSyncEngine(cfg, ConfigPath);
        Engine.SaveConfig();
        _timer = new Timer(async _ => await TickAsync(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));
    }


    public static void Start() => _ = Instance;


    public async Task<bool> SyncAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return false;
        try { return await Engine.SyncOnceAsync(); }
        catch { return false; }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }


    private async Task TickAsync()
    {
        if (!AutoSync) return;
        if (string.IsNullOrWhiteSpace(Config.ServerUrl) || string.IsNullOrWhiteSpace(Config.DeviceId)) return;
        await SyncAsync();
    }

}

