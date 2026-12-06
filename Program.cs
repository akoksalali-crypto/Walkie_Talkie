using IPTalker.Services;
using IPTalker.UI;

namespace IPTalker;

internal static class Program
{
    private const string MutexName = @"Local\IPTalker_SingleInstance_Mutex";
    private const string ShowEventName = @"Local\IPTalker_ShowPopup_Event";

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isNewInstance);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        if (!isNewInstance)
        {
            showSignal.Set();
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogFatalError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                LogFatalError(ex);
        };

        try
        {
            using var context = new TrayApplicationContext(showSignal);
            Application.Run(context);
        }
        catch (Exception ex)
        {
            LogFatalError(ex);
            MessageBox.Show(
                $"IPTalker beklenmeyen bir hata nedeniyle durdu:\n{ex.Message}",
                "IPTalker Hatası",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static void LogFatalError(Exception ex)
    {
        try
        {
            var store = new SettingsStore();
            var logPath = Path.Combine(store.DataDirectory, "error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
