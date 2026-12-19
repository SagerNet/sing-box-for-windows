using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text;

namespace SFW;

internal static class CrashLog
{
    private const uint MinidumpSignature = 0x504D444D;
    private const uint StowedException = 0xC000027B;
    private enum StreamType : uint { ModuleList = 4, Exception = 6, MiscInfo = 15 }

    internal static string WriteManaged(string directory, Exception error, string? message = null)
    {
        var detail = string.IsNullOrWhiteSpace(message) || message == error.Message ? null : message;
        var code = $"0x{error.HResult:X8}";
        using var log = File.CreateText(Path.Combine(directory, "managed.log"));
        log.WriteLine($"HRESULT: {code}");
        if (detail != null) log.WriteLine(detail);
        log.WriteLine(error);
        return $"{code} {detail ?? error.Message}";
    }

    internal static string WriteNative(string directory, FileInfo dump)
    {
        using var reader = new BinaryReader(dump.OpenRead());
        var stream = reader.BaseStream;
        try
        {
            if (reader.ReadUInt32() != MinidumpSignature) return "Invalid minidump signature.";
            stream.Position = 8;
            var count = reader.ReadUInt32();
            stream.Position = reader.ReadUInt32();
            uint exception = 0, modules = 0, misc = 0;
            for (var i = 0u; i < count; i++)
            {
                var type = (StreamType)reader.ReadUInt32();
                reader.ReadUInt32();
                var rva = reader.ReadUInt32();
                switch (type)
                {
                    case StreamType.ModuleList: modules = rva; break;
                    case StreamType.Exception: exception = rva; break;
                    case StreamType.MiscInfo: misc = rva; break;
                }
            }
            if (exception == 0) return "The minidump contains no exception record.";
            stream.Position = exception;
            var thread = reader.ReadUInt32();
            stream.Position = exception + 8L;
            var code = reader.ReadUInt32();
            stream.Position = exception + 24L;
            var address = reader.ReadUInt64();
            var location = Location(reader, modules, address);
            var reason = $"0x{code:X8} at {location}";
            using var log = File.CreateText(Path.Combine(directory, "native.log"));
            log.WriteLine($"Exception: 0x{code:X8}");
            log.WriteLine($"Thread: {thread}");
            log.WriteLine($"Location: {location}");
            if (code == StowedException && misc != 0)
            {
                stream.Position = misc + 4L;
                const uint processIdAndTimes = 0x1 | 0x2;
                if ((reader.ReadUInt32() & processIdAndTimes) == processIdAndTimes &&
                    ReadWerExceptionCode(reader.ReadUInt32(), reader.ReadUInt32()) is { } error && error != code)
                {
                    log.WriteLine($"Windows Error Reporting: 0x{error:X8}");
                    reason += $" (0x{error:X8})";
                }
            }
            return reason;
        }
        catch (EndOfStreamException) { return "Incomplete minidump."; }
    }

    private static string Location(BinaryReader reader, uint modules, ulong address)
    {
        if (modules == 0) return $"0x{address:X}";
        var stream = reader.BaseStream;
        stream.Position = modules;
        var count = reader.ReadUInt32();
        for (var i = 0u; i < count; i++)
        {
            const int moduleSize = 108;
            var entry = modules + 4L + (long)i * moduleSize;
            stream.Position = entry;
            var image = reader.ReadUInt64();
            if (address < image || address - image >= reader.ReadUInt32()) continue;
            stream.Position = entry + 20;
            stream.Position = reader.ReadUInt32();
            var length = reader.ReadUInt32();
            if (length > 65536) break;
            var name = Encoding.Unicode.GetString(reader.ReadBytes((int)length));
            return $"{Path.GetFileName(name)}+0x{address - image:X}";
        }
        return $"0x{address:X}";
    }

    private static uint? ReadWerExceptionCode(uint pid, uint started)
    {
        try
        {
            var crash = ReadEvent("Application Error", 1000, $"Data[@Name='ProcessId']='0x{pid:x}'",
                "ProcessCreationTime", "IntegratorReportId");
            if (crash is not [ulong time, string reportId] || DateTimeOffset.FromFileTime((long)time).ToUnixTimeSeconds() != started ||
                !Guid.TryParse(reportId, out var id)) return null;
            var report = ReadEvent("Windows Error Reporting", 1001,
                $"Data[@Name='ReportId']='{id}' and Data[@Name='EventName']='APPCRASH'", "P7");
            if (report is [string value] && uint.TryParse(value, NumberStyles.HexNumber, null, out var code)) return code;
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException) { }
        return null;
    }

    private static IList<object?>? ReadEvent(string provider, int id, string filter, params string[] fields)
    {
        var query = new EventLogQuery("Application", PathType.LogName,
            $"*[System[Provider[@Name='{provider}'] and EventID={id}] and EventData[{filter}]]") { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        using var entry = reader.ReadEvent();
        if (entry is not EventLogRecord record) return null;
        using var selector = new EventLogPropertySelector(fields.Select(field => $"Event/EventData/Data[@Name='{field}']"));
        return record.GetPropertyValues(selector);
    }
}
