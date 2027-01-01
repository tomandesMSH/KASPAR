using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace KASPAR.Services.Tweaks;

/// <summary>Runs the command line tools of Windows without a window.</summary>
internal static class SystemCommand
{
    /// <summary>Returns the exit code. What the tool prints is not returned, because it depends on the language of Windows.</summary>
    /// <param name="percent">Gets the progress the tool prints, for the ones that do.</param>
    public static int Run(string tool, string arguments, TimeSpan timeout, Action<int>? percent = null)
    {
        var parser = new PercentParser();
        return RunTool(tool, arguments, timeout, piece =>
        {
            if (percent is not null && parser.Read(piece) is { } value)
            {
                percent(value);
            }
        });
    }

    /// <summary>Also returns what the tool prints, for the ones that can be told to print it in English.</summary>
    /// <param name="encoding">For the tools that do not use the one of the console.</param>
    public static (int ExitCode, string Output) Read(string tool, string arguments, TimeSpan timeout, Encoding? encoding = null)
    {
        var text = new StringBuilder();
        var code = RunTool(tool, arguments, timeout, piece =>
        {
            lock (text)
            {
                text.Append(piece);
            }
        }, encoding);
        lock (text)
        {
            return (code, text.ToString());
        }
    }

    private static int RunTool(string tool, string arguments, TimeSpan timeout, Action<string> output, Encoding? encoding = null)
    {
        using var process = Process.Start(new ProcessStartInfo(PathOf(tool), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
        }) ?? throw new InvalidOperationException($"{tool} could not be started.");

        // Both have to be read, or the tool stops as soon as one of them is full.
        var printed = ReadAsync(process.StandardOutput, output);
        var errors = ReadAsync(process.StandardError, null);
        if (!process.WaitForExit(timeout))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException($"{tool} did not finish in time.");
        }
        // Not for long: a program the tool started may keep them open.
        Task.WaitAll([printed, errors], TimeSpan.FromSeconds(5));
        return process.ExitCode;
    }

    /// <summary>With the full path, so no other program of the same name can run with administrator rights.</summary>
    internal static string PathOf(string tool)
    {
        // A 32-bit KASPAR would otherwise get the 32-bit tools, and DISM refuses to work then.
        var folder = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative")
            : Environment.SystemDirectory;
        return Path.Combine(folder, tool);
    }

    private static async Task ReadAsync(StreamReader reader, Action<string>? output)
    {
        var buffer = new char[256];
        int length;
        while ((length = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            output?.Invoke(new string(buffer, 0, length));
        }
    }
}

/// <summary>Finds the latest percentage in the output of a tool, which arrives in pieces of any length.</summary>
internal sealed partial class PercentParser
{
    private string _rest = "";

    /// <summary>The last percentage that is complete after this piece, or null if there is no new one.</summary>
    public int? Read(string piece)
    {
        // sfc.exe writes UTF-16, so every other character is a zero.
        var text = _rest + piece.Replace("\0", "");
        var last = Percentage().Matches(text).LastOrDefault();
        var rest = last is null ? text : text[(last.Index + last.Length)..];
        _rest = rest.Length > 16 ? rest[^16..] : rest;
        return last is null ? null : Math.Min(int.Parse(last.Groups[1].Value), 100);
    }

    [GeneratedRegex(@"([0-9]{1,3})(?:[.,][0-9]+)?\s?%")]
    private static partial Regex Percentage();
}
