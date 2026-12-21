using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Lumina.Windows;

/// <summary>
/// Start Nova Media when the user signs in using a per-user Windows Task Scheduler LogonTrigger (no admin rights,
/// no Explorer ~10s Run-key delay, Normal priority, safe on laptops/battery). Cleans up legacy HKCU\...\Run entries
/// so Nova Media never launches twice. LUMINA_REG_BRANCH moves storage to a private registry branch for tests.
/// </summary>
public static class StartWithWindows
{
    public const string ValueName = "NovaMedia";
    public const string TaskName = "NovaMedia";
    const string LegacyValueName = "Lumina";

    static string? TestBranch => Environment.GetEnvironmentVariable("LUMINA_REG_BRANCH") is { Length: > 0 } b ? b : null;

    static string RunKey => TestBranch is { } b
        ? b + @"\Run"
        : @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string CommandFor(string exePath) => $"\"{exePath}\"";

    public static bool IsOn()
    {
        if (TestBranch != null) return Stored() is { Length: > 0 };
        return TaskExists() || StoredRunValue() is { Length: > 0 };
    }

    /// <summary>The command stored (task path in production, or registry value in test branch), or null when off.</summary>
    public static string? Stored()
    {
        if (TestBranch != null) return StoredRunValue();
        return StoredTaskCommand() ?? StoredRunValue();
    }

    static string? StoredRunValue()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return (k?.GetValue(ValueName) as string) ?? (k?.GetValue(LegacyValueName) as string);
    }

    /// <summary>Builds a valid UTF-16 Task Scheduler XML definition for immediate per-user logon launch.</summary>
    public static string BuildTaskXml(string exePath, string? userId = null)
    {
        var fullExe = Path.GetFullPath(exePath);
        var workDir = Path.GetDirectoryName(fullExe) ?? "";
        var user = string.IsNullOrWhiteSpace(userId) ? CurrentUserName() : userId;
        var escExe = SecurityElement.Escape(fullExe) ?? fullExe;
        var escDir = SecurityElement.Escape(workDir) ?? workDir;
        var escUser = SecurityElement.Escape(user) ?? user;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Nova Media</Author>
                <Description>Starts Nova Media immediately when you sign in (without the Windows Run-key startup delay).</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <WorkingDirectory>{escDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    static string CurrentUserName()
    {
        try { return WindowsIdentity.GetCurrent().Name; }
        catch { return Environment.UserName; }
    }

    /// <summary>Turns autostart on or off. Turning it on again refreshes the task and removes legacy Run-key entries.</summary>
    public static void Set(bool on, string? exePath = null)
    {
        exePath ??= Environment.ProcessPath ?? throw new InvalidOperationException("The program path is unknown.");

        if (TestBranch != null)
        {
            if (on)
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                k.SetValue(ValueName, CommandFor(exePath));
                k.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            }
            else
            {
                DeleteRunValues();
            }
            return;
        }

        if (on)
        {
            if (CreateTask(exePath))
            {
                DeleteRunValues();
            }
            else
            {
                // Fallback to the Run key if Task Scheduler is blocked on this machine.
                Lumina.Diagnostics.Log.Info("Task Scheduler registration failed; falling back to HKCU Run key.");
                using var k = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                k.SetValue(ValueName, CommandFor(exePath));
                k.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            }
        }
        else
        {
            DeleteTask();
            DeleteRunValues();
        }
    }

    static void DeleteRunValues()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        k?.DeleteValue(ValueName, throwOnMissingValue: false);
        k?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
    }

    static bool CreateTask(string exePath)
    {
        var xmlPath = Path.Combine(Path.GetTempPath(), $"novamedia-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(xmlPath, BuildTaskXml(exePath), Encoding.Unicode);
            var (code, _, stderr) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (code != 0)
            {
                Lumina.Diagnostics.Log.Info($"schtasks /Create failed ({code}): {stderr.Trim()}");
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Lumina.Diagnostics.Log.Info($"Could not create startup scheduled task: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
        }
    }

    static void DeleteTask()
    {
        try { RunSchtasks($"/Delete /TN \"{TaskName}\" /F"); }
        catch { }
    }

    static bool TaskExists()
    {
        try
        {
            var (code, _, _) = RunSchtasks($"/Query /TN \"{TaskName}\"");
            return code == 0;
        }
        catch { return false; }
    }

    static string? StoredTaskCommand()
    {
        try
        {
            var (code, stdout, _) = RunSchtasks($"/Query /TN \"{TaskName}\" /XML");
            if (code != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
            const string open = "<Command>", close = "</Command>";
            int i = stdout.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            i += open.Length;
            int j = stdout.IndexOf(close, i, StringComparison.OrdinalIgnoreCase);
            if (j <= i) return null;
            var cmd = System.Net.WebUtility.HtmlDecode(stdout[i..j].Trim());
            return string.IsNullOrWhiteSpace(cmd) ? null : CommandFor(cmd);
        }
        catch { return null; }
    }

    static (int ExitCode, string StdOut, string StdErr) RunSchtasks(string arguments)
    {
        var psi = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi);
        if (proc == null) return (-1, "", "Could not start schtasks.exe");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(5000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, stdout, "schtasks timed out");
        }
        return (proc.ExitCode, stdout, stderr);
    }
}
