using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;

namespace SFW.Services;

internal static partial class WindowsService
{
    internal static bool IsRunning
    {
        get
        {
            if (!IsInstalled)
            {
                return false;
            }
            using var controller = new ServiceController(Name);
            try { return controller.Status == ServiceControllerStatus.Running; }
            catch (InvalidOperationException error) when (error.InnerException is Win32Exception { NativeErrorCode: 1060 })
            {
                return false;
            }
        }
    }

    internal static Task<bool> InstallAsync() => RunElevatedAsync("install");

    internal static Task<bool> StartAsync() => RunElevatedAsync("start");

    internal static Task<bool> UninstallAsync() => RunElevatedAsync("uninstall");

    internal static Task<bool> EnableInsecureModeAsync() => RunElevatedAsync("enable-insecure-mode");

    private static async Task<bool> RunElevatedAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(BundledExecutable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException(L.Get("LaunchServiceInstallerFailed"));
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return false;
        }
        using (process)
        {
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode);
        }
        return true;
    }
}
