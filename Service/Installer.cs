using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;
using SFW.Services;

namespace SFW.Service;

internal static class Installer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const string LocalDumpsKey = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\SFW.exe";

    internal static void Install(string[] startup)
    {
        RegisterCrashDumps();
        var oldImage = WindowsService.RegisteredImagePath;
        var wasRunning = oldImage != null && Stop();
        try
        {
            Configure(oldImage == null, WindowsService.ImagePath);
            RunSc("failure", WindowsService.Name, "reset=", "86400", "actions=", "restart/5000/restart/5000/restart/5000");
            RunSc("description", WindowsService.Name, "Privileged service for sing-box");
            Start(startup);
        }
        catch
        {
            if (WindowsService.RegisteredImagePath != null)
            {
                Stop();
                if (oldImage == null) RunSc("delete", WindowsService.Name);
                else Configure(false, oldImage);
            }
            if (wasRunning) Start([]);
            throw;
        }
        var legacyDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SFW.Service");
        var legacyImage = $"\"{Path.Combine(legacyDirectory, WindowsService.Executable)}\" run";
        if (string.Equals(oldImage, legacyImage, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(WindowsService.ImagePath, legacyImage, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(legacyDirectory, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(error.Message);
            }
        }
    }

    internal static void Uninstall()
    {
        if (WindowsService.RegisteredImagePath != null)
        {
            Stop();
            RunSc("delete", WindowsService.Name);
        }
        Registry.LocalMachine.DeleteSubKeyTree(LocalDumpsKey, throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree(CrashReport.LocalDumpsKey, throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{WindowsService.Name}", throwOnMissingSubKey: false);
    }

    private static void RegisterCrashDumps()
    {
        using var key = Registry.LocalMachine.CreateSubKey(LocalDumpsKey);
        key.SetValue("DumpFolder", WindowsService.CrashDumpFolder, RegistryValueKind.ExpandString);
        key.SetValue("DumpType", 1, RegistryValueKind.DWord);
        key.SetValue("DumpCount", 10, RegistryValueKind.DWord);
    }

    private static void Configure(bool create, string imagePath)
    {
        RunSc(create ? "create" : "config", WindowsService.Name, "binPath=", imagePath,
            "displayname=", "sing-box for Windows", "start=", "auto", "depend=", "Tcpip", "obj=", "LocalSystem");
    }

    private static void RunSc(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new Win32Exception(process.ExitCode);
        }
    }

    internal static void Start(string[] startup)
    {
        using var service = new ServiceController(WindowsService.Name);
        if (service.Status == ServiceControllerStatus.Running) return;
        if (service.Status != ServiceControllerStatus.StartPending) service.Start(startup);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            service.Refresh();
            switch (service.Status)
            {
                case ServiceControllerStatus.Running:
                    return;
                case ServiceControllerStatus.Stopped:
                    QueryServiceStatus(service.ServiceHandle, out var status);
                    throw new Win32Exception(status.Win32ExitCode != 0 ? status.Win32ExitCode : 1064);
            }
            if (elapsed.Elapsed > Timeout) throw new System.ServiceProcess.TimeoutException();
            Thread.Sleep(200);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int QueryServiceStatus(SafeHandle service, out ServiceStatus status);

    internal static bool Stop()
    {
        using var service = new ServiceController(WindowsService.Name);
        if (service.Status == ServiceControllerStatus.Stopped)
        {
            return false;
        }
        if (service.Status != ServiceControllerStatus.StopPending)
        {
            service.Stop(false);
        }
        service.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        return true;
    }
}
