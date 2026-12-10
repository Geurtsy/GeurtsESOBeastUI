namespace GeurtsESOBeastUI;

internal static class EsoWindowsLocalDump
{
    private const uint Signature = 0x504D444D;
    private const int HeaderSize = 32;
    private const int DirectoryEntrySize = 12;
    private const int ExceptionStream = 6;
    private const int MiscInfoStream = 15;
    private const uint ProcessIdAndTimes = 0x3;
    private static readonly string[] GameExecutables = ["eso64.exe", "eso.exe"];

    internal static FileInfo? Find(string directory, EsoApplicationError fault, long sizeLimit)
    {
        if (fault.Process.ProcessId <= 0) return null;

        foreach (var executable in GameExecutables)
        {
            var file = new FileInfo(Path.Combine(directory, FormattableString.Invariant($"{executable}.{fault.Process.ProcessId}.dmp")));
            try
            {
                if (!file.Exists || file.Length < HeaderSize || file.Length > sizeLimit
                    || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                // Wait for Windows to finish writing the dump before checking its identity.
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new BinaryReader(stream);
                if (file.Length == stream.Length && Matches(reader, fault)) return file;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        return null;
    }

    private static bool Matches(BinaryReader reader, EsoApplicationError fault)
    {
        var stream = reader.BaseStream;
        if (reader.ReadUInt32() != Signature) return false;
        _ = reader.ReadUInt32(); // Format version.
        var count = reader.ReadUInt32();
        var directory = reader.ReadUInt32();
        _ = reader.ReadUInt32(); // Checksum.
        var capturedAt = DateTimeOffset.FromUnixTimeSeconds(reader.ReadUInt32());
        if (count is 0 or > 256 || directory < HeaderSize || directory + (long)count * DirectoryEntrySize > stream.Length
            || (capturedAt - fault.OccurredAt).Duration() >= EsoApplicationError.ExitMatchWindow)
            return false;

        var matchedProcess = false;
        var matchedException = false;
        for (var index = 0; index < count; index++)
        {
            stream.Position = directory + index * DirectoryEntrySize;
            var type = reader.ReadUInt32();
            var size = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            if (type != MiscInfoStream && type != ExceptionStream) continue;
            if (offset < HeaderSize || offset + (long)size > stream.Length) return false;
            stream.Position = offset;
            if (type == MiscInfoStream)
            {
                if (size < 24) return false;
                var infoSize = reader.ReadUInt32();
                if (infoSize < 24 || infoSize > size) return false;
                var flags = reader.ReadUInt32();
                var pid = reader.ReadUInt32();
                var started = reader.ReadUInt32();
                matchedProcess = (flags & ProcessIdAndTimes) == ProcessIdAndTimes && pid == fault.Process.ProcessId
                    && started == fault.Process.StartedAt.ToUnixTimeSeconds();
            }
            else
            {
                if (size < 168) return false;
                stream.Position += 8; // Skip the thread ID and alignment before MINIDUMP_EXCEPTION.
                var code = reader.ReadUInt32();
                matchedException = fault.ExceptionCode is null
                    || string.Equals($"0x{code:X8}", fault.ExceptionCode, StringComparison.OrdinalIgnoreCase);
            }
        }

        return matchedProcess && matchedException;
    }
}
