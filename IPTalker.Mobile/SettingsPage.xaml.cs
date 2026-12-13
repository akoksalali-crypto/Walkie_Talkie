using System.Net;
using IPTalker.Mobile.Models;

namespace IPTalker.Mobile;

public partial class SettingsPage : ContentPage
{
    private readonly MobileSettings _settings;
    private readonly Action _onSaved;

    public SettingsPage(MobileSettings settings, Action onSaved)
    {
        InitializeComponent();
        _settings = settings;
        _onSaved = onSaved;

        TxtDisplayName.Text = _settings.DisplayName;
        TxtRoomSecret.Text = _settings.RoomSecret;
        TxtHubIp.Text = _settings.HubIpAddress;
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var hubIp = TxtHubIp.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(hubIp) && !IPAddress.TryParse(hubIp, out _))
        {
            await DisplayAlert("Geçersiz IP", "Lütfen geçerli bir Köprü IP adresi girin (örn. 192.168.1.10) veya boş bırakın.", "Tamam");
            return;
        }

        _settings.DisplayName = string.IsNullOrWhiteSpace(TxtDisplayName.Text)
            ? DeviceInfo.Current.Name
            : TxtDisplayName.Text.Replace('|', ' ').Trim();
        _settings.RoomSecret = TxtRoomSecret.Text ?? string.Empty;
        _settings.HubIpAddress = hubIp;
        _settings.Save();

        _onSaved();
        await Navigation.PopAsync();
    }
}
