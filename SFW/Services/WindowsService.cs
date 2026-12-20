using Microsoft.Win32;

namespace SFW.Services;

internal static partial class WindowsService
{
    internal const string Name = "sing-box-windows";
    internal const string Executable = "SFW.Service.exe";
    internal const string CrashDumpFolder = @"%LOCALAPPDATA%\sing-box\crash_dumps";
    private static readonly string BundledExecutable = Path.Combine(AppContext.BaseDirectory, Executable);

    internal static string ImagePath => $"\"{BundledExecutable}\" run";

    internal static string? RegisteredImagePath => Registry.GetValue(
        $@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\{Name}", "ImagePath", null) as string;

    internal static bool IsInstalled => string.Equals(RegisteredImagePath, ImagePath, StringComparison.OrdinalIgnoreCase);
}
