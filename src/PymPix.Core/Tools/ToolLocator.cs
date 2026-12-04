namespace PymPix.Core.Tools;

/// <summary>
/// Finds external command-line tools. An environment variable
/// PYMPIX_TOOL_&lt;NAME&gt; (e.g. PYMPIX_TOOL_CJPEG) overrides the PATH lookup.
/// </summary>
public static class ToolLocator
{
    public static string? Find(string name)
    {
        var overrideVar = "PYMPIX_TOOL_" + name.ToUpperInvariant().Replace('-', '_');
        var fromEnv = Environment.GetEnvironmentVariable(overrideVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return File.Exists(fromEnv) ? fromEnv : null;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] suffixes = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var suffix in suffixes)
            {
                var candidate = Path.Combine(dir, name + suffix);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
