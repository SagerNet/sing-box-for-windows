using System.ComponentModel;
using System.ServiceProcess;
using SagerNet;
using SFW.Services;

namespace SFW.Service;

internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["service", .. var command]) args = command;
            switch (args)
            {
                case ["run"]:
                case ["run", "-D" or "--working-directory", _] when Environment.UserInteractive:
                    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                    {
                        if (e.ExceptionObject is Exception error) CrashReport.Record(error);
                    };
                    using (var service = new BoxService())
                    {
                        if (Environment.UserInteractive) service.RunConsole(args.Length == 3 ? [args[2]] : []);
                        else ServiceBase.Run(service);
                    }
                    break;
                case ["install", .. var startup]:
                    if (startup is ["-D" or "--working-directory", var root])
                    {
                        var directory = Path.GetFullPath(root);
                        Installer.Install([directory]);
                        ServiceData.InstalledRoot = directory;
                    }
                    else
                    {
                        if (startup is not ([] or [_] or [_, "--migrate", _])) return 87;
                        Installer.Install(startup);
                    }
                    break;
                case ["start"]:
                    Installer.Start([]);
                    break;
                case ["stop"]:
                    if (WindowsService.RegisteredImagePath != null) Installer.Stop();
                    break;
                case ["status"]:
                    if (WindowsService.RegisteredImagePath == null)
                    {
                        Console.WriteLine("not installed");
                        return 3;
                    }
                    using (var controller = new ServiceController(WindowsService.Name))
                    {
                        var running = controller.Status == ServiceControllerStatus.Running;
                        Console.WriteLine(running ? "running" : "stopped");
                        return running ? 0 : 2;
                    }
                case ["uninstall"]:
                    Installer.Uninstall();
                    break;
                case ["enable-insecure-mode"]:
                    ServiceData.SetInsecureMode(true);
                    break;
                case ["set-insecure-mode", var value] when bool.TryParse(value, out var enabled):
                    ServiceData.SetInsecureMode(enabled);
                    break;
                case ["version"] or ["--version"]:
                    Console.WriteLine($"SFW.Service version {BuildInfo.Version}");
                    Console.WriteLine($"sing-box version {Libbox.Version()}");
                    break;
                default:
                    Console.Error.WriteLine("Usage: SFW.Service [run | install | uninstall | start | stop | status | set-insecure-mode <true|false> | version]");
                    return 87;
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return ExitCode(error);
        }
    }

    internal static int ExitCode(Exception error) => error switch
    {
        Win32Exception native => native.NativeErrorCode,
        InvalidOperationException { InnerException: Win32Exception native } => native.NativeErrorCode,
        System.ServiceProcess.TimeoutException => 1053,
        _ => (error.HResult & 0x7FFF0000) == 0x70000 ? error.HResult & 0xFFFF : 1359,
    };
}
