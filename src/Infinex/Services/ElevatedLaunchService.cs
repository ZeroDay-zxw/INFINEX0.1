using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;

namespace Infinex.Services;

/// <summary>
/// Manages elevated (maximum admin privilege) silent launch via Windows Task Scheduler
/// so users can launch INFINEX or auto-start at logon with zero UAC prompt.
/// </summary>
public static class ElevatedLaunchService
{
    public const string TaskName = "INFINEX_SilentAdmin";

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSilentTaskRegistered()
    {
        var (exitCode, _) = RunSchtasks($"/Query /TN \"{TaskName}\"");
        return exitCode == 0;
    }

    public static bool IsAutoStartEnabled()
    {
        var (exitCode, output) = RunSchtasks($"/Query /TN \"{TaskName}\" /XML");
        return exitCode == 0 && output.Contains("<LogonTrigger", StringComparison.OrdinalIgnoreCase);
    }

    public static (bool Success, string Message) InstallSilentTask(bool enableAutoStart, bool createDesktopShortcut)
    {
        if (!IsRunningAsAdministrator())
            return (false, "当前未以管理员权限运行，无法注册免 UAC 任务。");

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "无法定位当前程序路径。");

        var workingDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        var escapedExe = SecurityElement.Escape(exePath);
        var escapedDir = SecurityElement.Escape(workingDir);
        var userId = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);

        var triggersXml = enableAutoStart
            ? $@"  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{userId}</UserId>
    </LogonTrigger>
  </Triggers>"
            : "  <Triggers />";

        var taskXml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>INFINEX Hardware Monitor - Silent Administrator Launch</Description>
  </RegistrationInfo>
{triggersXml}
  <Principals>
    <Principal id=""Author"">
      <UserId>{userId}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{escapedExe}</Command>
      <WorkingDirectory>{escapedDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";

        var xmlPath = Path.Combine(Path.GetTempPath(), "infinex_task.xml");
        try
        {
            File.WriteAllText(xmlPath, taskXml, System.Text.Encoding.Unicode);
            var (exitCode, output) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (exitCode != 0)
                return (false, $"注册任务失败: {output.Trim()}");

            if (createDesktopShortcut)
            {
                CreateSilentDesktopShortcut(exePath);
            }

            return (true, createDesktopShortcut
                ? "已配置免 UAC 管理员启动，并在桌面创建了「INFINEX (免UAC)」快捷方式。"
                : "已更新免 UAC 管理员启动配置。");
        }
        catch (Exception ex)
        {
            return (false, $"配置失败: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
        }
    }

    public static (bool Success, string Message) RemoveSilentTask()
    {
        var (exitCode, output) = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        return exitCode == 0
            ? (true, "已移除免 UAC 任务与开机自启。")
            : (false, $"移除失败: {output.Trim()}");
    }

    private static void CreateSilentDesktopShortcut(string exePath)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var shortcutPath = Path.Combine(desktop, "INFINEX (免UAC).lnk");

        // Use WScript.Shell COM via PowerShell to create a clean hidden-window shortcut to schtasks /run
        var escapedLnk = shortcutPath.Replace("'", "''");
        var escapedExe = exePath.Replace("'", "''");
        var script = $@"
$ws = New-Object -ComObject WScript.Shell
$s = $ws.CreateShortcut('{escapedLnk}')
$s.TargetPath = 'C:\Windows\System32\schtasks.exe'
$s.Arguments = '/run /tn ""{TaskName}""'
$s.WindowStyle = 7
$s.IconLocation = '{escapedExe},0'
$s.Description = 'INFINEX Hardware Monitor (Silent Admin)'
$s.Save()";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        proc?.WaitForExit(5000);
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (-1, "无法启动 schtasks.exe");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
