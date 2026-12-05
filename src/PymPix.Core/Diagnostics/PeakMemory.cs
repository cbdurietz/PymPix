namespace PymPix.Core.Diagnostics;

/// <summary>
/// Process peak resident memory on Linux: reset the high-water mark (VmHWM) by writing
/// "5" to /proc/self/clear_refs, run the work, read VmHWM. Returns null elsewhere.
/// </summary>
public static class PeakMemory
{
    public static bool IsSupported => OperatingSystem.IsLinux() && File.Exists("/proc/self/clear_refs");

    /// <summary>Resets the high-water mark and returns current RSS in bytes.</summary>
    public static long? Reset()
    {
        if (!IsSupported)
        {
            return null;
        }

        try
        {
            File.WriteAllText("/proc/self/clear_refs", "5");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return ReadKb("VmRSS:") * 1024;
    }

    /// <summary>Peak RSS in bytes since the last <see cref="Reset"/>.</summary>
    public static long? Peak() => IsSupported ? ReadKb("VmHWM:") * 1024 : null;

    /// <summary>Current resident memory in bytes.</summary>
    public static long? Current() => IsSupported ? ReadKb("VmRSS:") * 1024 : null;

    private static long? ReadKb(string field)
    {
        foreach (var line in File.ReadLines("/proc/self/status"))
        {
            if (line.StartsWith(field, StringComparison.Ordinal))
            {
                var digits = new string(line.Where(char.IsDigit).ToArray());
                return long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return null;
    }
}
