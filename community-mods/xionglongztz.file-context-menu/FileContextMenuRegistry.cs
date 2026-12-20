using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Everywhere.I18N;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using xionglongztz.FileContextMenu.I18N;

namespace xionglongztz.FileContextMenu;

/// <summary>Where the file context-menu entry is currently registered.</summary>
internal enum ContextMenuRegistrationScope
{
    None,
    CurrentUser,
    AllUsers
}

/// <summary>Outcome of an enable/disable request.</summary>
internal enum ContextMenuUpdateResult
{
    NoChange,
    InstalledAllUsers,
    InstalledCurrentUser,
    Removed,
    Failed
}

/// <summary>
/// Maintains <c>HKEY_CLASSES_ROOT\*\shell\Everywhere</c> for the current Everywhere executable.
/// <para>
/// Machine-wide registration lives in <c>HKLM\Software\Classes\*\shell\Everywhere</c> (the storage behind the
/// merged <c>HKEY_CLASSES_ROOT</c> view). When Everywhere is not elevated, the mod first tries a
/// UAC-elevated <c>reg.exe import</c>, and if elevation is declined or unavailable it falls back to the
/// per-user <c>HKCU\Software\Classes\*\shell\Everywhere</c> key, which Explorer merges into the same
/// context menu without administrator rights.
/// </para>
/// All members are blocking and must be called from a worker thread.
/// </summary>
internal sealed class FileContextMenuRegistry
{
    internal const string ShellKeyName = "Everywhere";
    internal const string NoElevationEnvironmentVariable = "EVERYWHERE_FILE_MENU_NO_ELEVATION";

    private const string ShellSubKeyPath = @"Software\Classes\*\shell\Everywhere";
    private const string CommandSubKeyName = "command";
    private const string MachineRegistryPath = @"HKEY_LOCAL_MACHINE\Software\Classes\*\shell\Everywhere";
    private const string RegFileHeader = "Windows Registry Editor Version 5.00";
    private const int ErrorCancelled = 1223;
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;
    private static readonly TimeSpan ElevatedOperationTimeout = TimeSpan.FromSeconds(90);

    private readonly string _dataDirectory;
    private readonly ILogger _logger;

    public FileContextMenuRegistry(string executablePath, string dataDirectory, ILogger logger)
    {
        ExecutablePath = executablePath;
        _dataDirectory = dataDirectory;
        _logger = logger;
    }

    /// <summary>Full path of the Everywhere executable written to the <c>Icon</c> value and the <c>command</c> key.</summary>
    public string ExecutablePath { get; }

    /// <summary>
    /// When <see langword="true"/>, the verb launches <c>"exe" "sylinko-everywhere://ask-everywhere?path=%1"</c>
    /// so both a fresh instance and an already running instance receive the file. Otherwise it launches
    /// <c>"exe" "%1"</c> and only a fresh instance can pick the path up from its command line.
    /// </summary>
    public bool UseUrlProtocol { get; set; }

    /// <summary>The menu label written as the key's default value.</summary>
    public string MenuText => LocaleKey.FileContextMenu_MenuText.I18N();

    /// <summary><c>"&lt;Everywhere.exe&gt;",0</c>.</summary>
    public string IconValue => $"\"{ExecutablePath}\",0";

    /// <summary>The shell verb command line.</summary>
    public string CommandValue => UseUrlProtocol
        ? $"\"{ExecutablePath}\" \"{FileOpenProtocol.BuildUrl("%1")}\""
        : $"\"{ExecutablePath}\" \"%1\"";

    /// <summary>Gets whether the entry exists in either the machine or the per-user hive.</summary>
    public bool IsInstalled => InstalledScope != ContextMenuRegistrationScope.None;

    /// <summary>Gets where the entry is registered.</summary>
    public ContextMenuRegistrationScope InstalledScope
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return ContextMenuRegistrationScope.None;
            if (KeyExists(Registry.LocalMachine)) return ContextMenuRegistrationScope.AllUsers;
            if (KeyExists(Registry.CurrentUser)) return ContextMenuRegistrationScope.CurrentUser;
            return ContextMenuRegistrationScope.None;
        }
    }

    /// <summary>Gets whether every value in the active registration matches the current executable and configuration.</summary>
    public bool IsUpToDate
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                if (KeyExists(Registry.LocalMachine)) return IsEntryUpToDate(Registry.LocalMachine);
                if (KeyExists(Registry.CurrentUser)) return IsEntryUpToDate(Registry.CurrentUser);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read the existing file context menu registration.");
            }

            return false;
        }
    }

    /// <summary>Registers the context-menu entry, preferring a machine-wide registration.</summary>
    public ContextMenuUpdateResult Enable()
    {
        if (!OperatingSystem.IsWindows()) return ContextMenuUpdateResult.Failed;

        // Already correct machine-wide registration: nothing to elevate for.
        if (TryIsEntryUpToDate(Registry.LocalMachine))
        {
            var removedUserEntry = RemoveCurrentUserEntry();
            if (removedUserEntry) NotifyShellAssociationsChanged();
            return ContextMenuUpdateResult.InstalledAllUsers;
        }

        // 1. Direct write (succeeds when Everywhere already runs elevated).
        if (TryWriteMachineEntry())
        {
            RemoveCurrentUserEntry();
            NotifyShellAssociationsChanged();
            return ContextMenuUpdateResult.InstalledAllUsers;
        }

        // 2. Ask for administrator rights through a UAC prompt (one reg.exe import).
        if (CanRequestElevation && TryWriteMachineEntryElevated())
        {
            RemoveCurrentUserEntry();
            NotifyShellAssociationsChanged();
            return ContextMenuUpdateResult.InstalledAllUsers;
        }

        // 3. Per-user fallback: HKCU\Software\Classes merges into HKEY_CLASSES_ROOT without admin rights.
        if (TryWriteCurrentUserEntry())
        {
            NotifyShellAssociationsChanged();
            return ContextMenuUpdateResult.InstalledCurrentUser;
        }

        return ContextMenuUpdateResult.Failed;
    }

    /// <summary>Removes the context-menu entry from both the per-user and the machine hive.</summary>
    public ContextMenuUpdateResult Disable()
    {
        if (!OperatingSystem.IsWindows()) return ContextMenuUpdateResult.NoChange;

        var existed = false;

        if (KeyExists(Registry.CurrentUser))
        {
            existed = true;
            RemoveCurrentUserEntry();
        }

        if (KeyExists(Registry.LocalMachine))
        {
            existed = true;
            if (!TryDeleteMachineEntry())
            {
                if (CanRequestElevation) TryDeleteMachineEntryElevated();
                else if (IsProcessElevated()) TryDeleteMachineEntry();
            }
        }

        if (existed) NotifyShellAssociationsChanged();

        if (IsInstalled)
        {
            _logger.LogWarning("The file context menu entry is still registered after a removal attempt.");
            return ContextMenuUpdateResult.Failed;
        }

        return existed ? ContextMenuUpdateResult.Removed : ContextMenuUpdateResult.NoChange;
    }

    /// <summary>
    /// Removes only the per-user registration. Used when the mod is disabled/unloaded: it never prompts for
    /// elevation, and a machine-wide entry is intentionally kept so a hot reload does not have to elevate twice.
    /// </summary>
    public void RemoveCurrentUserEntryAndNotify()
    {
        if (!OperatingSystem.IsWindows()) return;
        if (RemoveCurrentUserEntry()) NotifyShellAssociationsChanged();
    }

    private bool RemoveCurrentUserEntry()
    {
        try
        {
            if (!KeyExists(Registry.CurrentUser)) return false;
            Registry.CurrentUser.DeleteSubKeyTree(ShellSubKeyPath, throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to remove the per-user file context menu entry.");
            return false;
        }
    }

    private bool TryWriteMachineEntry()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(ShellSubKeyPath);
            if (key is null) return false;
            WriteValues(key);
            return IsEntryUpToDate(Registry.LocalMachine);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Direct machine-wide registry write is not permitted.");
            return false;
        }
    }

    private bool TryWriteCurrentUserEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(ShellSubKeyPath);
            if (key is null) return false;
            WriteValues(key);
            return IsEntryUpToDate(Registry.CurrentUser);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write the per-user file context menu entry.");
            return false;
        }
    }

    private void WriteValues(RegistryKey shellKey)
    {
        shellKey.SetValue(null, MenuText, RegistryValueKind.String);
        shellKey.SetValue("Icon", IconValue, RegistryValueKind.String);
        using var commandKey = shellKey.CreateSubKey(CommandSubKeyName);
        commandKey?.SetValue(null, CommandValue, RegistryValueKind.String);
    }

    private bool TryWriteMachineEntryElevated()
    {
        var content = BuildInstallRegContent();
        if (!TryRunElevatedRegImport(content, "install"))
        {
            return false;
        }

        if (IsEntryUpToDate(Registry.LocalMachine)) return true;

        _logger.LogWarning("The elevated registry import reported success but the entry could not be verified.");
        return false;
    }

    private bool TryDeleteMachineEntry()
    {
        try
        {
            if (!KeyExists(Registry.LocalMachine)) return true;
            Registry.LocalMachine.DeleteSubKeyTree(ShellSubKeyPath, throwOnMissingSubKey: false);
            return !KeyExists(Registry.LocalMachine);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Direct machine-wide registry removal is not permitted.");
            return false;
        }
    }

    private bool TryDeleteMachineEntryElevated()
    {
        var content = BuildUninstallRegContent();
        if (!TryRunElevatedRegImport(content, "uninstall")) return false;
        return !KeyExists(Registry.LocalMachine);
    }

    private bool TryRunElevatedRegImport(string regContent, string operationName)
    {
        var tempPath = Path.Combine(_dataDirectory, $"file-context-menu-{Guid.NewGuid():N}.reg");
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            File.WriteAllText(tempPath, regContent, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

            var startInfo = new ProcessStartInfo("reg.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"import \"{tempPath}\""
            };
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                _logger.LogWarning("Could not start the elevated registry helper for {Operation}.", operationName);
                return false;
            }

            if (!process.WaitForExit(ElevatedOperationTimeout))
            {
                _logger.LogWarning("Timed out waiting for the elevated registry helper ({Operation}).", operationName);
                return false;
            }

            if (process.ExitCode != 0)
            {
                _logger.LogWarning("The elevated registry helper exited with code {ExitCode} ({Operation}).", process.ExitCode, operationName);
                return false;
            }

            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            _logger.LogInformation("The user cancelled the UAC elevation prompt ({Operation}).", operationName);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to run the elevated registry helper ({Operation}).", operationName);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best effort cleanup of the temporary .reg file.
            }
        }
    }

    internal string BuildInstallRegContent()
    {
        var builder = new StringBuilder();
        builder.AppendLine(RegFileHeader);
        builder.AppendLine();
        builder.AppendLine($"[{MachineRegistryPath}]");
        builder.AppendLine($"@=\"{EscapeRegString(MenuText)}\"");
        builder.AppendLine($"\"Icon\"=\"{EscapeRegString(IconValue)}\"");
        builder.AppendLine();
        builder.AppendLine($"[{MachineRegistryPath}\\{CommandSubKeyName}]");
        builder.AppendLine($"@=\"{EscapeRegString(CommandValue)}\"");
        builder.AppendLine();
        return builder.ToString();
    }

    private static string BuildUninstallRegContent()
    {
        return $"{RegFileHeader}\r\n\r\n[-{MachineRegistryPath}]\r\n\r\n";
    }

    private static string EscapeRegString(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private bool IsEntryUpToDate(RegistryKey root)
    {
        using var key = root.OpenSubKey(ShellSubKeyPath);
        if (key is null) return false;
        if (!string.Equals(key.GetValue(null) as string, MenuText, StringComparison.Ordinal)) return false;
        if (!string.Equals(key.GetValue("Icon") as string, IconValue, StringComparison.Ordinal)) return false;
        using var commandKey = key.OpenSubKey(CommandSubKeyName);
        return string.Equals(commandKey?.GetValue(null) as string, CommandValue, StringComparison.Ordinal);
    }

    private bool TryIsEntryUpToDate(RegistryKey root)
    {
        try
        {
            return IsEntryUpToDate(root);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read the machine-wide file context menu registration.");
            return false;
        }
    }

    private static bool KeyExists(RegistryKey root)
    {
        try
        {
            using var key = root.OpenSubKey(ShellSubKeyPath);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Gets whether the current process may ask for administrator rights through a UAC prompt.
    /// Dev Host / test runs and the documented environment override never show UAC prompts.
    /// </summary>
    private static bool CanRequestElevation =>
        OperatingSystem.IsWindows() && !IsProcessElevated() && !IsNoElevationEnvironment();

    private static bool IsNoElevationEnvironment()
    {
        if (string.Equals(Environment.GetEnvironmentVariable(NoElevationEnvironmentVariable), "1", StringComparison.Ordinal))
        {
            return true;
        }

        var arguments = Environment.GetCommandLineArgs();
        for (var i = 1; i < arguments.Length; i++)
        {
            var argument = arguments[i];
            if (argument.Equals("--dev-host", StringComparison.OrdinalIgnoreCase) ||
                argument.StartsWith("--control-pipe", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static void NotifyShellAssociationsChanged()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
        }
        catch
        {
            // Explorer refreshes lazily when the notification cannot be delivered.
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);
}