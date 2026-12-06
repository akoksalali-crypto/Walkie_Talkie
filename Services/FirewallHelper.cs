using System.ComponentModel;
using System.Diagnostics;

namespace IPTalker.Services;

/// <summary>
/// Checks and configures Windows Defender Firewall rules for UDP 5000/5001 and TCP 5002
/// using a single elevated netsh batch invocation.
/// </summary>
public static class FirewallHelper
{
    private static readonly (string Name, string Dir, string Protocol, int Port)[] Rules =
    {
        ("IPTalker Discovery In (UDP 5000)", "in", "UDP", 5000),
        ("IPTalker Discovery Out (UDP 5000)", "out", "UDP", 5000),
        ("IPTalker Audio In (UDP 5001)", "in", "UDP", 5001),
        ("IPTalker Audio Out (UDP 5001)", "out", "UDP", 5001),
        ("IPTalker File In (TCP 5002)", "in", "TCP", 5002),
        ("IPTalker File Out (TCP 5002)", "out", "TCP", 5002)
    };

    public static bool AreRulesPresent()
    {
        try
        {
            foreach (var rule in Rules)
            {
                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "netsh",
                        Arguments = $"advfirewall firewall show rule name=\"{rule.Name}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };
                proc.Start();
                proc.WaitForExit(3000);
                if (proc.ExitCode != 0)
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) AddFirewallRules()
    {
        try
        {
            var commands = new List<string>();
            foreach (var rule in Rules)
            {
                // Delete existing rule with same name first to avoid duplicates, then add cleanly
                commands.Add($"netsh advfirewall firewall delete rule name=\"{rule.Name}\" >nul 2>&1");
                commands.Add($"netsh advfirewall firewall add rule name=\"{rule.Name}\" dir={rule.Dir} action=allow protocol={rule.Protocol} localport={rule.Port}");
            }

            var joined = string.Join(" & ", commands);
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {joined}",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (proc is null)
                return (false, "Güvenlik duvarı işlemi başlatılamadı.");

            proc.WaitForExit(15000);
            return proc.ExitCode == 0
                ? (true, "UDP 5000/5001 ve TCP 5002 güvenlik duvarı kuralları eklendi.")
                : (false, "Güvenlik duvarı kuralları eklenemedi (çıkış kodu: " + proc.ExitCode + ").");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: user clicked No on UAC prompt
            return (false, "Yönetici izni kullanıcı tarafından iptal edildi.");
        }
        catch (Exception ex)
        {
            return (false, $"Güvenlik duvarı kuralı eklenirken hata oluştu: {ex.Message}");
        }
    }
}
