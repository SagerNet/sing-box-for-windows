using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Box.Installer
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                switch (args[0])
                {
                    case "prepare":
                        return DirectoryAccessControl.PrepareApplicationData(args[1], args[2], args[3]);
                    case "close":
                        return CloseApplication(args[1]);
                    case "shortcut":
                        return Shortcut.SetApplicationID(args[1], args[2]);
                    default:
                        return 1;
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }

        private static IEnumerable<Process> ApplicationProcesses(string directory)
        {
            var current = Path.Combine(directory, "SFW.exe");
            var legacy = Path.Combine(directory, "sing-box.exe");
            foreach (var process in Process.GetProcesses())
            {
                string executable;
                try
                {
                    if (!string.Equals(process.ProcessName, "SFW", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(process.ProcessName, "sing-box", StringComparison.OrdinalIgnoreCase))
                    {
                        process.Dispose();
                        continue;
                    }
                    executable = process.MainModule?.FileName;
                }
                catch (Exception error) when (error is Win32Exception || error is InvalidOperationException)
                {
                    process.Dispose();
                    continue;
                }
                if (current.Equals(executable, StringComparison.OrdinalIgnoreCase) ||
                    legacy.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    yield return process;
                else
                    process.Dispose();
            }
        }

        private static int CloseApplication(string directory)
        {
            foreach (var process in ApplicationProcesses(directory))
            {
                using (process)
                {
                    if (process.HasExited) continue;
                    try { process.Kill(); }
                    catch (InvalidOperationException) when (process.HasExited) { continue; }
                    if (!process.WaitForExit(5000)) return 1;
                }
            }
            using var remainingProcess = ApplicationProcesses(directory).FirstOrDefault();
            return remainingProcess == null ? 0 : 1;
        }
    }
}
