using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KASPAR.Services.Tweaks;

/// <summary>What a battery holds now and what it was made for, in mWh unless <paramref name="IsRelative"/> is set.</summary>
/// <param name="Cycles">How often it was charged and used up; 0 if it does not count.</param>
internal sealed record Battery(uint Designed, uint Full, uint Cycles, bool IsRelative)
{
    /// <summary>Null if it does not tell. A new battery can hold a little more than promised.</summary>
    public int? Percent => Designed is 0 or uint.MaxValue || Full is 0 or uint.MaxValue
        ? null : (int)Math.Min(100, Math.Round(100.0 * Full / Designed));

    public string Condition
    {
        get
        {
            var state = Percent switch
            {
                null => "Does not tell how worn it is",
                < 50 => $"Worn out: holds {Percent}% of what it did when new. A new battery would last much longer",
                < 80 => $"Worn: holds {Percent}% of what it did when new",
                _ => $"Good: holds {Percent}% of what it did when new",
            };
            var details = new[]
            {
                Percent is null || IsRelative ? null : $"{WattHours(Full)} of {WattHours(Designed)} Wh",
                Cycles is 0 or uint.MaxValue ? null : $"{Cycles.ToString("N0", CultureInfo.InvariantCulture)} charge cycles",
            }.OfType<string>().ToList();
            return details.Count == 0 ? state : $"{state}. {string.Join(", ", details)}";
        }
    }

    private static string WattHours(uint milliwattHours) => (milliwattHours / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
}

/// <summary>Asks the batteries of a laptop themselves, the way "powercfg /batteryreport" does. Changes nothing.</summary>
internal static class Batteries
{
    private const uint QueryTag = 0x294040;
    private const uint QueryInformation = 0x294044;
    internal const int InformationSize = 36;

    private const uint SystemBattery = 0x80000000;
    private const uint CapacityRelative = 0x40000000;
    private const uint ShortTerm = 0x20000000;

    /// <summary>Empty on a PC without a battery.</summary>
    public static IReadOnlyList<Battery> List() => Paths().Select(Read).OfType<Battery>().ToList();

    /// <summary>Null for the battery of a mouse or of an emergency power supply, which does not run this PC.</summary>
    internal static Battery? Parse(ReadOnlySpan<byte> information)
    {
        var capabilities = BinaryPrimitives.ReadUInt32LittleEndian(information);
        if ((capabilities & SystemBattery) == 0 || (capabilities & ShortTerm) != 0)
        {
            return null;
        }
        // In between are the technology and the chemistry, and after the capacities three levels for warnings.
        return new Battery(
            BinaryPrimitives.ReadUInt32LittleEndian(information[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(information[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(information[32..]),
            (capabilities & CapacityRelative) != 0);
    }

    private static Battery? Read(string path)
    {
        const uint readAndWrite = 0xC0000000;
        const uint shareReadAndWrite = 3;
        const uint openExisting = 3;
        using var battery = CreateFile(path, readAndWrite, shareReadAndWrite, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        if (battery.IsInvalid)
        {
            return null;
        }
        // The tag is 0 when the slot is empty.
        var tag = new byte[4];
        if (!DeviceIoControl(battery, QueryTag, new byte[4], 4, tag, tag.Length, out _, IntPtr.Zero)
            || BinaryPrimitives.ReadUInt32LittleEndian(tag) == 0)
        {
            return null;
        }
        // The tag, then two zeros: the kind of information, which is the general one, and a rate that is not used.
        var question = new byte[12];
        tag.CopyTo(question, 0);
        var answer = new byte[InformationSize];
        return DeviceIoControl(battery, QueryInformation, question, question.Length, answer, answer.Length, out var length, IntPtr.Zero)
            && length >= InformationSize ? Parse(answer) : null;
    }

    private static IEnumerable<string> Paths()
    {
        var batteries = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        if (CM_Get_Device_Interface_List_Size(out var length, ref batteries, null, 0) != 0 || length < 2)
        {
            return [];
        }
        var paths = new char[length];
        return CM_Get_Device_Interface_List(ref batteries, null, paths, length, 0) == 0
            ? new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : [];
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static extern uint CM_Get_Device_Interface_List_Size(out uint length, ref Guid interfaceClass, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static extern uint CM_Get_Device_Interface_List(ref Guid interfaceClass, string? deviceId, [Out] char[] buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
