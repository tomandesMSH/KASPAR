namespace KASPAR.Services.Tweaks;

/// <summary>The change is made and saved, but the user has to do something before it shows. Not a failure of the tweak.</summary>
internal sealed class NotVisibleYetException(string message) : InvalidOperationException(message);
