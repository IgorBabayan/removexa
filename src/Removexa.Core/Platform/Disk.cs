namespace Removexa.Platform;

public static class Disk
{
    /// <summary>Bytes that the current user can still write on the volume of <paramref name="path"/>.</summary>
    public static long? FreeSpace(string path)
    {
        // The directory may not exist yet; its closest existing parent is on the same volume.
        var existing = Paths.Ancestors(path).FirstOrDefault(Directory.Exists);
        if (existing is null)
        {
            return null;
        }
        try
        {
            return new DriveInfo(existing).AvailableFreeSpace;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
