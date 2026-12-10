using System.IO.Compression;

namespace PoE2Modpack.Updater;

/// <summary>Unpacks a zip file without trusting it: no entry may land outside the target folder (absolute paths, "..", drive letters and
/// alternate data streams are refused), and the number of entries and the real number of bytes written are limited.</summary>
public static class SafeZip
{
    public static void Extract(string zipPath, string destDir, long maxTotalBytes = 3L << 30, int maxEntries = 50_000)
    {
        Directory.CreateDirectory(destDir);
        var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > maxEntries) throw new InvalidDataException("The archive has too many entries.");

        long written = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(part => part == ".." || part.EndsWith(' ') || part.EndsWith('.') && part != "."))
                throw new InvalidDataException($"The archive contains an unsafe path: \"{entry.FullName}\".");
            var target = Path.GetFullPath(Path.Combine(destDir, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The archive contains a path outside the target folder: \"{entry.FullName}\".");

            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var src = entry.Open();
            using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            var buf = new byte[81920]; int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                written += n;
                if (written > maxTotalBytes) throw new InvalidDataException("The archive expands to more than the allowed size.");
                dst.Write(buf, 0, n);
            }
        }
    }
}
