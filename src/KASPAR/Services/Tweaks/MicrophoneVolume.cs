using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace KASPAR.Services.Tweaks;

/// <summary>The part of a capture device the tweak changes.</summary>
internal interface IMicrophone
{
    string Id { get; }
    /// <summary>0 to 1.</summary>
    float Level { get; set; }
    bool Muted { get; set; }
}

/// <summary>The microphones of this PC.</summary>
internal interface IMicrophones
{
    /// <summary>The default microphone and the default one for calls, which is often another device. Never empty.</summary>
    IReadOnlyList<IMicrophone> Defaults();
    /// <summary>Null if the microphone is not connected or turned off.</summary>
    IMicrophone? Find(string id);
}

/// <summary>Sets the volume of the default microphones and unmutes them (replaces the pycaw-based Python scripts).</summary>
internal static partial class MicrophoneVolume
{
    private const int ERole_Multimedia = 1;
    private const int ERole_Communications = 2;
    private const uint DEVICE_STATE_ACTIVE = 1;
    private const int E_NOTFOUND = unchecked((int)0x80070490);
    private const string IdPrefix = @"Microphone\", LevelSuffix = @"\Level", MutedSuffix = @"\Muted";
    private const int EDataFlow_Capture = 1;
    private const uint CLSCTX_ALL = 23;
    private const int COINIT_MULTITHREADED = 0;

    private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static void Apply() => WithMicrophones(mics => Apply(mics, OriginalValueStore.Default));

    public static void Revert() => WithMicrophones(mics => Revert(mics, OriginalValueStore.Default));

    /// <summary>Whether <see cref="Revert()"/> has an earlier volume to bring back.</summary>
    public static bool HasSaved(OriginalValueStore originals) => originals.Ids(IdPrefix).Count > 0;

    internal static void Apply(IMicrophones mics, OriginalValueStore originals)
    {
        foreach (var mic in mics.Defaults())
        {
            Apply(mic, originals);
        }
    }

    /// <summary>
    /// Goes by the microphones that were changed, not by the ones that are the default now: the user may have switched
    /// to another one since, and its volume is none of our business. Changes nothing when no earlier volume is known.
    /// </summary>
    internal static void Revert(IMicrophones mics, OriginalValueStore originals)
    {
        var changed = originals.Ids(IdPrefix).Where(id => id.EndsWith(LevelSuffix, StringComparison.Ordinal))
            .Select(id => id[IdPrefix.Length..^LevelSuffix.Length]).ToList();
        if (changed.Count == 0)
        {
            throw new InvalidOperationException("no earlier volume is saved, so the microphone was left as it is.");
        }

        var missing = 0;
        foreach (var id in changed)
        {
            if (mics.Find(id) is { } mic)
            {
                Revert(mic, originals);
            }
            else
            {
                missing++;
            }
        }
        if (missing > 0)
        {
            // Its volume stays saved, so the next Revert can finish the job.
            throw new InvalidOperationException(
                (missing == 1 ? "a microphone that was changed is" : $"{missing} microphones that were changed are")
                + " not connected. Connect it and revert again to get its earlier volume back.");
        }
    }

    private static void Apply(IMicrophone mic, OriginalValueStore originals)
    {
        var (levelId, mutedId) = StoreIds(mic);
        var level = mic.Level;
        var muted = mic.Muted;
        // Running the tweak twice must not replace the user's own volume with the 100% of the first run.
        if (level < 0.995f || muted || originals.Find(levelId) is null)
        {
            originals.Save(new Dictionary<string, SavedValue?>
            {
                [levelId] = new(null, level.ToString("R", CultureInfo.InvariantCulture)),
                [mutedId] = new(muted ? 1 : 0, null),
            });
        }

        mic.Level = 1;
        mic.Muted = false;
    }

    /// <summary>Leaves the microphone as it is when the saved volume is damaged.</summary>
    private static void Revert(IMicrophone mic, OriginalValueStore originals)
    {
        var (levelId, mutedId) = StoreIds(mic);
        if (float.TryParse(originals.Find(levelId)?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var level)
            && level is >= 0 and <= 1)
        {
            mic.Level = level;
            mic.Muted = originals.Find(mutedId)?.Number == 1;
        }
        originals.Remove([levelId, mutedId]);
    }

    /// <summary>Per device; see <see cref="Revert(IMicrophones, OriginalValueStore)"/>.</summary>
    private static (string Level, string Muted) StoreIds(IMicrophone mic) =>
        (IdPrefix + mic.Id + LevelSuffix, IdPrefix + mic.Id + MutedSuffix);

    private sealed class EndpointMicrophone(string id, IAudioEndpointVolume volume) : IMicrophone
    {
        public string Id => id;

        public float Level
        {
            get
            {
                volume.GetMasterVolumeLevelScalar(out var level);
                return level;
            }
            set => volume.SetMasterVolumeLevelScalar(value, 0);
        }

        public bool Muted
        {
            get
            {
                volume.GetMute(out var muted);
                return muted;
            }
            set => volume.SetMute(value, 0);
        }
    }

    private sealed class SystemMicrophones(IMMDeviceEnumerator enumerator, ComWrappers comWrappers) : IMicrophones
    {
        public IReadOnlyList<IMicrophone> Defaults()
        {
            var mics = new List<IMicrophone>();
            foreach (var role in (int[])[ERole_Multimedia, ERole_Communications])
            {
                IMMDevice device;
                try
                {
                    enumerator.GetDefaultAudioEndpoint(EDataFlow_Capture, role, out device);
                }
                catch (COMException ex) when (ex.HResult == E_NOTFOUND)
                {
                    continue;
                }
                if (mics.All(m => m.Id != IdOf(device)))
                {
                    mics.Add(Open(device));
                }
            }
            return mics.Count > 0 ? mics : throw new InvalidOperationException("No microphone is connected.");
        }

        public IMicrophone? Find(string id)
        {
            IMMDevice device;
            try
            {
                enumerator.GetDevice(id, out device);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                return null; // the driver was removed, or the device got a new id
            }
            device.GetState(out var state);
            return state == DEVICE_STATE_ACTIVE ? Open(device) : null;
        }

        private EndpointMicrophone Open(IMMDevice device)
        {
            var iid = AudioEndpointVolumeIid;
            device.Activate(in iid, CLSCTX_ALL, 0, out var volumePtr);
            try
            {
                return new EndpointMicrophone(IdOf(device),
                    (IAudioEndpointVolume)comWrappers.GetOrCreateObjectForComInstance(volumePtr, CreateObjectFlags.None));
            }
            finally
            {
                Marshal.Release(volumePtr);
            }
        }

        private static string IdOf(IMMDevice device)
        {
            device.GetId(out var idPtr);
            try
            {
                return Marshal.PtrToStringUni(idPtr)!;
            }
            finally
            {
                Marshal.FreeCoTaskMem(idPtr);
            }
        }
    }

    private static void WithMicrophones(Action<IMicrophones> action)
    {
        // Callers run on a thread-pool thread; make sure COM is up on it. S_OK/S_FALSE need a matching uninit,
        // RPC_E_CHANGED_MODE (thread already initialised differently) does not.
        var hrInit = CoInitializeEx(0, COINIT_MULTITHREADED);
        try
        {
            var comWrappers = new StrategyBasedComWrappers();

            Marshal.ThrowExceptionForHR(CoCreateInstance(
                MMDeviceEnumeratorClsid, 0, CLSCTX_ALL, typeof(IMMDeviceEnumerator).GUID, out var enumeratorPtr));
            IMMDeviceEnumerator enumerator;
            try
            {
                enumerator = (IMMDeviceEnumerator)comWrappers.GetOrCreateObjectForComInstance(enumeratorPtr, CreateObjectFlags.None);
            }
            finally
            {
                Marshal.Release(enumeratorPtr);
            }

            action(new SystemMicrophones(enumerator, comWrappers));
        }
        finally
        {
            if (hrInit >= 0)
            {
                CoUninitialize();
            }
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, int dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    // Only the vtable prefix we need is declared for the first two interfaces; vtable order must match mmdeviceapi.h.

    [GeneratedComInterface]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    internal partial interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [GeneratedComInterface]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    internal partial interface IMMDevice
    {
        void Activate(in Guid iid, uint clsCtx, nint activationParams, out nint iface);
        void OpenPropertyStore(uint access, out nint properties);
        void GetId(out nint id);
        void GetState(out uint state);
    }

    // endpointvolume.h - every method up to GetMute must be present, in order. The event-context GUID* args are
    // always null here, so they are typed as nint.
    [GeneratedComInterface]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    internal partial interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out uint channelCount);
        void SetMasterVolumeLevel(float levelDb, nint eventContext);
        void SetMasterVolumeLevelScalar(float level, nint eventContext);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float levelDb, nint eventContext);
        void SetChannelVolumeLevelScalar(uint channel, float level, nint eventContext);
        void GetChannelVolumeLevel(uint channel, out float levelDb);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint eventContext);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
