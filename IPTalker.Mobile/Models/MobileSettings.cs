namespace IPTalker.Mobile.Models;

public sealed class MobileSettings
{
    private const string KeyDeviceId = "ipt_device_id";
    private const string KeyDisplayName = "ipt_display_name";
    private const string KeyHubIp = "ipt_hub_ip";
    private const string KeyRoomSecret = "ipt_room_secret";
    private const string KeyDnd = "ipt_dnd";

    public Guid DeviceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string HubIpAddress { get; set; } = string.Empty;
    public string RoomSecret { get; set; } = string.Empty;
    public bool DoNotDisturb { get; set; }

    public static MobileSettings Load()
    {
        var rawId = Preferences.Default.Get(KeyDeviceId, string.Empty);
        if (!Guid.TryParse(rawId, out var deviceId) || deviceId == Guid.Empty)
        {
            deviceId = Guid.NewGuid();
            Preferences.Default.Set(KeyDeviceId, deviceId.ToString());
        }

        var defaultName = string.IsNullOrWhiteSpace(DeviceInfo.Current.Name)
            ? DeviceInfo.Current.Model
            : DeviceInfo.Current.Name;

        return new MobileSettings
        {
            DeviceId = deviceId,
            DisplayName = Preferences.Default.Get(KeyDisplayName, defaultName),
            HubIpAddress = Preferences.Default.Get(KeyHubIp, string.Empty),
            RoomSecret = Preferences.Default.Get(KeyRoomSecret, string.Empty),
            DoNotDisturb = Preferences.Default.Get(KeyDnd, false)
        };
    }

    public void Save()
    {
        Preferences.Default.Set(KeyDeviceId, DeviceId.ToString());
        Preferences.Default.Set(KeyDisplayName, DisplayName);
        Preferences.Default.Set(KeyHubIp, HubIpAddress);
        Preferences.Default.Set(KeyRoomSecret, RoomSecret);
        Preferences.Default.Set(KeyDnd, DoNotDisturb);
    }
}
