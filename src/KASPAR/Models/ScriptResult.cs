namespace KASPAR.Models;

/// <param name="Note">What the user still has to do before a successful change shows, or null.</param>
public sealed record ScriptResult(bool Success, string Message, string? Note = null);
