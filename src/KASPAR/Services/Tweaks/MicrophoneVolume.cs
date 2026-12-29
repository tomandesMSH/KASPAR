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

/// <summary>Sets the default capture device's volume and unmutes it (replaces the pycaw-based Python scripts).</summary>
internal static partial class MicrophoneVolume
{
    private const int ERole_Multimedia = 1;
    private const int EDataFlow_Capture = 1;
    private const uint CLSCTX_ALL = 23;
    private const int COINIT_MULTITHREADED = 0;

    private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static void Apply() => WithDefaultMicrophone(mic => Apply(mic, OriginalValueStore.Default));

    public static void Revert() => WithDefaultMicrophone(mic => Revert(mic, OriginalValueStore.Default));

    internal static void Apply(IMicrophone mic, OriginalValueStore originals)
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

    /// <summary>Falls back to 0% when the earlier volume of this microphone is not known.</summary>
    internal static void Revert(IMicrophone mic, OriginalValueStore originals)
    {
        var (levelId, mutedId) = StoreIds(mic);
        var known = float.TryParse(originals.Find(levelId)?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var level)
            && level is >= 0 and <= 1;
        mic.Level = known ? level : 0;
        mic.Muted = known && originals.Find(mutedId)?.Number == 1;
        originals.Remove([levelId, mutedId]);
    }

    /// <summary>Per device, because another microphone may be the default one by the time of the revert.</summary>
    private static (string Level, string Muted) StoreIds(IMicrophone mic) =>
        ($@"Microphone\{mic.Id}\Level", $@"Microphone\{mic.Id}\Muted");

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

    private static void WithDefaultMicrophone(Action<IMicrophone> action)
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

            enumerator.GetDefaultAudioEndpoint(EDataFlow_Capture, ERole_Multimedia, out var device);

            var iid = AudioEndpointVolumeIid;
            device.Activate(in iid, CLSCTX_ALL, 0, out var volumePtr);
            IAudioEndpointVolume volume;
            try
            {
                volume = (IAudioEndpointVolume)comWrappers.GetOrCreateObjectForComInstance(volumePtr, CreateObjectFlags.None);
            }
            finally
            {
                Marshal.Release(volumePtr);
            }

            device.GetId(out var idPtr);
            var id = Marshal.PtrToStringUni(idPtr)!;
            Marshal.FreeCoTaskMem(idPtr);

            action(new EndpointMicrophone(id, volume));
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
    }

    [GeneratedComInterface]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    internal partial interface IMMDevice
    {
        void Activate(in Guid iid, uint clsCtx, nint activationParams, out nint iface);
        void OpenPropertyStore(uint access, out nint properties);
        void GetId(out nint id);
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
