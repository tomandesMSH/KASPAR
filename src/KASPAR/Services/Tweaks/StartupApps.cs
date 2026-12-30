using System.Diagnostics;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>One program that starts when the user signs in.</summary>
/// <param name="Command">The command line from the registry, or the path of the file in the Startup folder.</param>
/// <param name="ApprovalKey">The key where Windows notes under <paramref name="ApprovalName"/> whether the entry is turned off.</param>
internal sealed record StartupApp(
    string Name, string Command, bool Enabled, RegistryHive Hive, string ApprovalKey, string ApprovalName);

/// <summary>
/// Lists the programs that start with Windows and turns them on or off the way Task Manager does: the entry itself stays,
/// only a note under StartupApproved changes. Store apps keep their switch elsewhere and are not covered.
/// </summary>
internal static class StartupApps
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static IReadOnlyList<StartupApp> List() => List(
        new SystemRegistry(),
        SignedInUser.StartupFolder(),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));

    internal static IReadOnlyList<StartupApp> List(IRegistry registry, string userFolder, string commonFolder) =>
        FromKey(registry, RegistryHive.CurrentUser, RunKey, "Run")
            .Concat(FromKey(registry, RegistryHive.LocalMachine, RunKey, "Run"))
            .Concat(FromKey(registry, RegistryHive.LocalMachine, RunKey32, "Run32"))
            .Concat(FromFolder(registry, RegistryHive.CurrentUser, userFolder))
            .Concat(FromFolder(registry, RegistryHive.LocalMachine, commonFolder))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static void SetEnabled(StartupApp app, bool enabled) => SetEnabled(new SystemRegistry(), app, enabled);

    /// <summary>Writes 12 bytes: the state, and for a program that is off also the time it was turned off.</summary>
    internal static void SetEnabled(IRegistry registry, StartupApp app, bool enabled)
    {
        var data = new byte[12];
        data[0] = (byte)(enabled ? 2 : 3);
        if (!enabled)
        {
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        }
        registry.WriteValue(app.Hive, app.ApprovalKey, app.ApprovalName, data);
    }

    /// <summary>Who made the program, or a hint that it is gone; null if there is nothing to say.</summary>
    public static string? Describe(StartupApp app) => Describe(app.Command);

    internal static string? Describe(string command)
    {
        // Reading from a network path could block the window for a long time.
        if (ExecutablePath(SignedInUser.Expand(command)) is not { } path || path.StartsWith(@"\\") || !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        if (!File.Exists(path))
        {
            return "The program no longer exists";
        }
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string?[] parts = [info.FileDescription?.Trim(), info.CompanyName?.Trim()];
            var text = string.Join(" - ", parts.Where(p => !string.IsNullOrEmpty(p)).Distinct());
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The program in a command line such as "C:\App\app.exe" /background, or null if it cannot be told. Variables have to be replaced before.</summary>
    internal static string? ExecutablePath(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }

        // Without quotes the path may contain spaces, so it ends at the first .exe that ends a word.
        for (var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i >= 0;
             i = command.IndexOf(".exe", i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + ".exe".Length;
            if (end == command.Length || char.IsWhiteSpace(command[end]))
            {
                return command[..end];
            }
        }
        return null;
    }

    private static IEnumerable<StartupApp> FromKey(IRegistry registry, RegistryHive hive, string path, string approval)
    {
        foreach (var name in registry.ValueNames(hive, path))
        {
            // Windows skips entries without a command too.
            if (name.Length > 0 && registry.ReadValue(hive, path, name) is string command && !string.IsNullOrWhiteSpace(command))
            {
                yield return Create(registry, name, command, hive, approval, name);
            }
        }
    }

    private static IEnumerable<StartupApp> FromFolder(IRegistry registry, RegistryHive hive, string folder)
    {
        // Empty if Windows does not know the folder, for example for an account without a profile.
        if (!Directory.Exists(folder))
        {
            yield break;
        }
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (!file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                yield return Create(registry, Path.GetFileNameWithoutExtension(file.Name), file.FullName, hive, "StartupFolder", file.Name);
            }
        }
    }

    private static StartupApp Create(
        IRegistry registry, string name, string command, RegistryHive hive, string approval, string approvalName)
    {
        // An odd first byte means off. Entries nobody ever switched have no note and are on.
        var off = registry.ReadValue(hive, Approved + approval, approvalName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
        return new StartupApp(name, command, !off, hive, Approved + approval, approvalName);
    }
}
