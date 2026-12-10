using System.Text;

namespace PixelArtStudio.Core.IO;

/// <summary>
/// Writes files so a failure never damages the existing copy: the data goes to a temporary file in the same folder,
/// is flushed to disk, and only then replaces the target.
/// </summary>
public static class SafeFile
{
    /// <summary>How often the final swap is tried; virus scanners and indexers often hold a new file briefly.</summary>
    public const int SwapAttempts = 3;

    public const int SwapRetryDelayMs = 150;

    /// <summary>Creates the target's folder (and any parents) when it is missing.</summary>
    /// <exception cref="IOException">The file could not be written; the previous file, if any, is unchanged.</exception>
    /// <exception cref="UnauthorizedAccessException">The target is read-only or not writable; it is unchanged.</exception>
    public static void Write(string path, Action<Stream> write)
    {
        string fullPath = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(fullPath) ?? ".";
        EnsureFolder(dir);
        string tempPath = Path.Combine(dir, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            Swap(tempPath, fullPath);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    public static void WriteAllText(string path, string text) =>
        Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(text);
        });

    private static void Swap(string tempPath, string path)
    {
        for (int attempt = 1; attempt <= SwapAttempts; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(tempPath, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else File.Move(tempPath, path);
                return;
            }
            catch (PlatformNotSupportedException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < SwapAttempts)
            {
                Thread.Sleep(SwapRetryDelayMs);
            }
            catch (IOException)
            {
                break;   // e.g. a network share without File.Replace support
            }
        }
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>Creates <paramref name="dir"/> if needed, and names it in the error when that fails.</summary>
    private static void EnsureFolder(string dir)
    {
        if (Directory.Exists(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException($"Could not create the folder '{dir}': {ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new IOException($"Could not create the folder '{dir}': {ex.Message}", ex);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
