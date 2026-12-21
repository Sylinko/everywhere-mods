namespace xionglongztz.FileContextMenu;

/// <summary>
/// Finds file paths among Everywhere's own command-line arguments (for example
/// <c>Everywhere.exe "C:\Reports\Q4.pdf"</c>).
/// </summary>
internal static class CommandLineFileResolver
{
    private static readonly HashSet<string> OptionsWithSeparateValue = new(StringComparer.OrdinalIgnoreCase)
    {
        "--dev-mod",
        "--control-pipe",
        "--process-role",
        "--rpc-endpoint",
        "--hosts-control"
    };

    /// <summary>
    /// Returns the existing files referenced by positional arguments.
    /// <paramref name="arguments"/> is expected to be <see cref="Environment.GetCommandLineArgs"/>-shaped,
    /// i.e. the executable path at index 0 followed by the process arguments.
    /// </summary>
    public static IReadOnlyList<string> Resolve(IReadOnlyList<string> arguments)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (string.IsNullOrWhiteSpace(argument)) continue;

            if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                var name = argument;
                var separator = argument.IndexOf('=');
                if (separator >= 0) name = argument[..separator];
                if (separator < 0 && OptionsWithSeparateValue.Contains(name)) i++;
                continue;
            }

            if (argument.StartsWith("-", StringComparison.Ordinal)) continue;

            // Protocol URLs are routed separately by FileOpenProtocolHandler.
            if (argument.Contains("://", StringComparison.Ordinal)) continue;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(argument);
            }
            catch
            {
                continue;
            }

            if (File.Exists(fullPath) && seen.Add(fullPath))
            {
                files.Add(fullPath);
            }
        }

        return files;
    }
}