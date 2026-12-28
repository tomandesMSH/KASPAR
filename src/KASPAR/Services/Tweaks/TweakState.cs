namespace KASPAR.Services.Tweaks;

public enum TweakState
{
    /// <summary>Cannot be determined reliably (one-off actions, multi-choice tools, unreadable registry keys).</summary>
    Unknown,
    /// <summary>None of the tweak's values are in place.</summary>
    Off,
    /// <summary>Some, but not all, of the tweak's values are in place.</summary>
    Partial,
    /// <summary>Every value is exactly what the tweak writes.</summary>
    On,
}
