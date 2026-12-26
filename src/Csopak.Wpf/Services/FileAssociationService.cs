using System.IO;
using Microsoft.Win32;

namespace Csopak.Wpf.Services;

internal static class FileAssociationService
{
    private const string ClassesPath = @"Software\Classes";
    private const string PakProgId = "CSOArchiveTools.PAK";
    private const string NarProgId = "CSOArchiveTools.NAR";

    public static void Register()
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine the application executable path.");
        string exeName = Path.GetFileName(executable);
        string baseDirectory = AppContext.BaseDirectory;
        string pakIcon = GetIconPath(baseDirectory, "csopak-gui.ico", executable);
        string narIcon = GetIconPath(baseDirectory, "csopak-gui-nar.ico", executable);

        using RegistryKey classes = Registry.CurrentUser.CreateSubKey(ClassesPath, writable: true)
            ?? throw new UnauthorizedAccessException("Could not open the current user's file type registrations.");

        RegisterProgId(classes, PakProgId, "CSO Archive Tools (PAK)", pakIcon, executable);
        RegisterProgId(classes, NarProgId, "CSO Archive Tools (NAR)", narIcon, executable);
        AddOpenWith(classes, ".pak", PakProgId);
        AddOpenWith(classes, ".nar", NarProgId);
        RegisterApplication(classes, exeName, executable);
    }

    public static void Unregister()
    {
        using RegistryKey? classes = Registry.CurrentUser.OpenSubKey(ClassesPath, writable: true);
        if (classes is null) return;

        RemoveOpenWith(classes, ".pak", PakProgId);
        RemoveOpenWith(classes, ".nar", NarProgId);
        classes.DeleteSubKeyTree(PakProgId, throwOnMissingSubKey: false);
        classes.DeleteSubKeyTree(NarProgId, throwOnMissingSubKey: false);

        string? exeName = Environment.ProcessPath is { } path ? Path.GetFileName(path) : null;
        if (exeName is not null)
            classes.DeleteSubKeyTree($@"Applications\{exeName}", throwOnMissingSubKey: false);
    }

    private static string GetIconPath(string directory, string sidecarName, string executable)
    {
        string sidecar = Path.Combine(directory, sidecarName);
        // Framework-dependent distribution ships format-specific icons beside the app.
        // The single-file portable build has no sidecars, so both types use the EXE icon.
        return File.Exists(sidecar) ? sidecar : executable;
    }

    private static void RegisterProgId(RegistryKey classes, string progId, string displayName,
        string iconPath, string executable)
    {
        using RegistryKey key = classes.CreateSubKey(progId, writable: true)
            ?? throw new UnauthorizedAccessException($"Could not register {progId}.");
        key.SetValue(null, displayName, RegistryValueKind.String);
        using RegistryKey icon = key.CreateSubKey("DefaultIcon", writable: true)
            ?? throw new UnauthorizedAccessException($"Could not set the {progId} icon.");
        icon.SetValue(null, $"\"{iconPath}\",0", RegistryValueKind.String);
        using RegistryKey command = key.CreateSubKey(@"shell\open\command", writable: true)
            ?? throw new UnauthorizedAccessException($"Could not set the {progId} open command.");
        command.SetValue(null, $"\"{executable}\" \"%1\"", RegistryValueKind.String);
    }

    private static void AddOpenWith(RegistryKey classes, string extension, string progId)
    {
        using RegistryKey key = classes.CreateSubKey($@"{extension}\OpenWithProgids", writable: true)
            ?? throw new UnauthorizedAccessException($"Could not add the application to {extension} Open With.");
        key.SetValue(progId, string.Empty, RegistryValueKind.String);
    }

    private static void RemoveOpenWith(RegistryKey classes, string extension, string progId)
    {
        using RegistryKey? key = classes.OpenSubKey($@"{extension}\OpenWithProgids", writable: true);
        key?.DeleteValue(progId, throwOnMissingValue: false);
    }

    private static void RegisterApplication(RegistryKey classes, string exeName, string executable)
    {
        using RegistryKey app = classes.CreateSubKey($@"Applications\{exeName}", writable: true)
            ?? throw new UnauthorizedAccessException("Could not register the application with Windows.");
        app.SetValue("FriendlyAppName", "CSO Archive Tools", RegistryValueKind.String);
        using RegistryKey supported = app.CreateSubKey("SupportedTypes", writable: true)
            ?? throw new UnauthorizedAccessException("Could not register supported archive types.");
        supported.SetValue(".pak", string.Empty, RegistryValueKind.String);
        supported.SetValue(".nar", string.Empty, RegistryValueKind.String);
        using RegistryKey icon = app.CreateSubKey("DefaultIcon", writable: true)
            ?? throw new UnauthorizedAccessException("Could not set the application icon.");
        icon.SetValue(null, $"\"{executable}\",0", RegistryValueKind.String);
        using RegistryKey command = app.CreateSubKey(@"shell\open\command", writable: true)
            ?? throw new UnauthorizedAccessException("Could not set the application open command.");
        command.SetValue(null, $"\"{executable}\" \"%1\"", RegistryValueKind.String);
    }
}
