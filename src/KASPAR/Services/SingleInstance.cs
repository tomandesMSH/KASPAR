using System.Runtime.InteropServices;

namespace KASPAR.Services;

/// <summary>
/// Lets only one KASPAR run at a time. Each one keeps the values it saved for Revert in memory and writes the whole file,
/// so a second one would erase what the first has saved since.
/// </summary>
internal static class SingleInstance
{
    private const string Name = @"Local\KASPAR-B6B3C7F0-5C0E-4B53-9D51-2E8C3A0C7A11";

    /// <summary>Held until the process ends; Windows then gives it back by itself.</summary>
    private static Mutex? _claim;

    /// <summary>False if KASPAR already runs. Its window has been brought to the front then, and this one should quit.</summary>
    public static bool Claim()
    {
        _claim = Claim(Name, ShowOtherWindow, TimeSpan.FromSeconds(5));
        return _claim is not null;
    }

    /// <summary>The same for a command without a window: false if KASPAR already runs, whose window stays where it is.</summary>
    public static bool ClaimWithoutWindow()
    {
        _claim = Claim(Name, () => false, TimeSpan.FromSeconds(5));
        return _claim is not null;
    }

    /// <param name="showOther">Shows the window of the running one; false while it has none, because it just starts or ends.</param>
    /// <param name="patience">How long to wait for one that is about to end, or for its window.</param>
    internal static Mutex? Claim(string name, Func<bool> showOther, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (true)
        {
            if (TryCreate(name) is { } claim)
            {
                return claim;
            }
            if (showOther() || DateTime.UtcNow >= deadline)
            {
                return null;
            }
            Thread.Sleep(100);
        }
    }

    private static Mutex? TryCreate(string name)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: false, name, out var isNew);
            if (isNew)
            {
                return mutex;
            }
            mutex.Dispose();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null; // it exists, but belongs to a KASPAR with more rights
        }
    }

    private static bool ShowOtherWindow()
    {
        // With the class, because a File Explorer window of a folder named KASPAR has the same title.
        var window = FindWindow("WinUIDesktopWin32WindowClass", "KASPAR");
        if (window == 0 || !IsWindowVisible(window))
        {
            return false;
        }

        const int restore = 9; // SW_RESTORE
        if (IsIconic(window))
        {
            ShowWindow(window, restore);
        }
        SetForegroundWindow(window);
        return true;
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string title);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
