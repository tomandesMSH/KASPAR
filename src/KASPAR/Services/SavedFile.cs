namespace KASPAR.Services;

/// <summary>Reads the small files KASPAR keeps its lists in.</summary>
internal static class SavedFile
{
    /// <summary>
    /// The text of a file, or null if there is none. Throws an <see cref="IOException"/> if it cannot be read right now, for
    /// example because a backup program has it open: taking it for empty would make the next write erase what is in it.
    /// </summary>
    public static string? Read(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 5)
                {
                    throw new IOException($"{Path.GetFileName(path)} cannot be read. Try again in a moment. ({ex.Message})", ex);
                }
                Thread.Sleep(100);
            }
        }
    }
}
