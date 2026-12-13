using IPTalker.Mobile.Models;
using IPTalker.Mobile.Services;
using IPTalker.Services;
using Microsoft.Extensions.Logging;

namespace IPTalker.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(_ => { });

#if DEBUG
        builder.Logging.AddDebug();
#endif

        var settings = MobileSettings.Load();
        var dataDir = FileSystem.AppDataDirectory;
        var downloadDir = Path.Combine(dataDir, "Downloads");

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(_ => new AudioCrypto(settings.RoomSecret));
        builder.Services.AddSingleton<NetworkDiscoveryService>();
        builder.Services.AddSingleton<UdpAudioTransport>();
        builder.Services.AddSingleton<IPacketTransport>(sp => sp.GetRequiredService<UdpAudioTransport>());
        builder.Services.AddSingleton(sp => new ChatService(
            dataDir,
            sp.GetRequiredService<IPacketTransport>(),
            sp.GetRequiredService<NetworkDiscoveryService>()));
        builder.Services.AddSingleton(sp => new FileTransferService(
            sp.GetRequiredService<AudioCrypto>(),
            sp.GetRequiredService<IPacketTransport>(),
            sp.GetRequiredService<NetworkDiscoveryService>(),
            sp.GetRequiredService<ChatService>(),
            downloadDir));

#if IOS
        builder.Services.AddSingleton<IMobileAudioEngine, Platforms.iOS.IosAudioEngine>();
#elif ANDROID
        builder.Services.AddSingleton<IMobileAudioEngine, Platforms.Android.AndroidAudioEngine>();
#endif

        builder.Services.AddSingleton<MainPage>();
        builder.Services.AddTransient<SettingsPage>();

        return builder.Build();
    }
}
