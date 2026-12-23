using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Starward.Features.Setting;

public sealed partial class MobileSyncSetting : PageBase
{

    private readonly ILogger<MobileSyncSetting> _logger = AppConfig.GetLogger<MobileSyncSetting>();
    // 与应用级后台同步共用同一份配置和引擎，避免两套基线互相覆盖
    private readonly MobileSyncBackground _bg = MobileSyncBackground.Instance;
    private DispatcherTimer? _qrTimer;


    public MobileSyncSetting()
    {
        this.InitializeComponent();
        TextBox_Server.Text = _bg.Config.ServerUrl;
        UpdateStatus();
        Switch_Auto.IsOn = _bg.AutoSync;

        Loaded += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_bg.Config.ServerUrl) && !string.IsNullOrWhiteSpace(_bg.Config.DeviceId))
            {
                await SyncAsync(true);
            }
        };
    }


    private void UpdateStatus()
    {
        var cfg = _bg.Config;
        if (string.IsNullOrWhiteSpace(cfg.ServerUrl))
        {
            TextBlock_Status.Text = "请填写同步服务地址";
        }
        else if (string.IsNullOrWhiteSpace(cfg.DeviceId))
        {
            TextBlock_Status.Text = "未配对，点「显示配对二维码」";
        }
        else if (cfg.LastSync > 0)
        {
            TextBlock_Status.Text = "已同步 " + DateTimeOffset.FromUnixTimeMilliseconds(cfg.LastSync).ToLocalTime().ToString("HH:mm:ss");
        }
        else
        {
            TextBlock_Status.Text = "已配对，等待同步";
        }
        TextBlock_Code.Text = "配对码：" + cfg.PairCode;
    }


    private async Task SyncAsync(bool silent)
    {
        if (string.IsNullOrWhiteSpace(_bg.Config.ServerUrl) || string.IsNullOrWhiteSpace(_bg.Config.DeviceId)) return;
        try
        {
            bool ok = await _bg.SyncAsync();
            if (ok)
            {
                _bg.Config.LastSync = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _bg.Engine.SaveConfig();
                UpdateStatus();
                if (!silent) await ShowTipAsync("同步完成");
            }
            else if (!silent)
            {
                await ShowTipAsync("同步失败，请检查服务地址和配对码");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Mobile sync.");
            if (!silent) await ShowTipAsync("同步失败：" + ex.Message);
        }
    }


    private async Task ShowTipAsync(string text)
    {
        var dialog = new ContentDialog
        {
            Title = "手机同步",
            Content = text,
            CloseButtonText = "知道了",
            XamlRoot = this.XamlRoot
        };
        try { await dialog.ShowAsync(); } catch { }
    }


    private bool EnsureServerUrl()
    {
        string s = _bg.Config.ServerUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(s) || s.Contains("127.0.0.1") || s.Contains("localhost"))
        {
            _ = ShowTipAsync("请先在上方填写同步服务地址");
            return false;
        }
        return true;
    }


    private async Task ShowQrAsync()
    {
        if (!EnsureServerUrl()) return;
        try
        {
            if (string.IsNullOrWhiteSpace(_bg.Config.DeviceId))
            {
                await _bg.Engine.PairAsync();
            }
            Image_Qr.Source = MobileSyncEngine.CreateQrBitmap(_bg.Engine.QrPayload());
            Image_Qr.Visibility = Visibility.Visible;
            TextBlock_QrHint.Visibility = Visibility.Visible;
            TextBlock_QrHint.Text = "用手机 Starward 伴侣 APP 扫码配对；扫码成功后可关闭此图。";
            UpdateStatus();
            _qrTimer?.Stop();
            _qrTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _qrTimer.Tick += async (_, _) =>
            {
                try
                {
                    var (status, doc) = await _bg.Engine.ApiAsync("GET", "/api/peers");
                    if (status == 200 && doc.RootElement.TryGetProperty("peers", out var p) && p.GetInt32() >= 2)
                    {
                        TextBlock_QrHint.Text = "手机已连接，正在自动同步 ✓";
                        _qrTimer?.Stop();
                    }
                }
                catch { }
            };
            _qrTimer.Start();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Show mobile sync QR.");
            await ShowTipAsync("连接同步服务失败：" + ex.Message);
        }
    }


    private void TextBox_Server_TextChanged(object sender, TextChangedEventArgs e)
    {
        _bg.Config.ServerUrl = TextBox_Server.Text.Trim().TrimEnd('/');
        _bg.Engine.SaveConfig();
        UpdateStatus();
    }


    private void Switch_Auto_Toggled(object sender, RoutedEventArgs e)
    {
        _bg.AutoSync = Switch_Auto.IsOn;
    }


    private async void Button_ShowQr_Click(object sender, RoutedEventArgs e) => await ShowQrAsync();


    private async void Button_Sync_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureServerUrl()) return;
        await SyncAsync(false);
    }


    private async void Button_NewCode_Click(object sender, RoutedEventArgs e)
    {
        _bg.Engine.ResetPair(MobileSyncEngine.GeneratePairCode());
        Image_Qr.Visibility = Visibility.Collapsed;
        TextBlock_QrHint.Visibility = Visibility.Collapsed;
        _qrTimer?.Stop();
        UpdateStatus();
        await ShowQrAsync();
    }


    protected override void OnUnloaded()
    {
        _qrTimer?.Stop();
    }

}
