namespace IPTalker.Models;

/// <summary>
/// Persisted application settings for IPTalker.
/// </summary>
public sealed class AppSettings
{
    public Guid DeviceId { get; set; } = Guid.NewGuid();
    public string DisplayName { get; set; } = Environment.MachineName;

    public Keys HotkeyKey { get; set; } = Keys.F9;
    public Keys HotkeyModifiers { get; set; } = Keys.None;

    public int InputDeviceIndex { get; set; } = 0;
    public int OutputDeviceIndex { get; set; } = 0;
    public float OutputVolume { get; set; } = 1.0f;

    public bool RogerBeepEnabled { get; set; } = true;
    public bool DoNotDisturb { get; set; } = false;
    public bool ShowOverlayHud { get; set; } = true;
    public bool AutoPopupOnIncoming { get; set; } = true;
    public bool NoiseGateEnabled { get; set; } = false;
    public float NoiseGateThreshold { get; set; } = 0.015f;

    public string RoomSecret { get; set; } = string.Empty;

    public bool IsHubEnabled { get; set; } = false;
    public string HubIpAddress { get; set; } = string.Empty;

    public bool SttEnabled { get; set; } = false;
    public string SttModelPreset { get; set; } = "Base";
    public string SttCustomModelPath { get; set; } = string.Empty;
    public string SttLanguage { get; set; } = "tr";
    public bool SttDictationOnlyInMessagesTab { get; set; } = true;

    public bool FirewallPrompted { get; set; } = false;
}
