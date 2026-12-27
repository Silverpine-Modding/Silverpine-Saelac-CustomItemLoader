#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SilverpineMods.CustomItemLoader;

internal static class AssetFiles
{
    internal static string Resolve(string folder, string relative, bool requireExists = true)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
            throw new InvalidDataException("Asset paths must be relative to their asset folder.");
        string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string path = Path.GetFullPath(Path.Combine(folder, relative));
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, comparison))
            throw new InvalidDataException("Asset path leaves its folder.");
        if (requireExists && !File.Exists(path))
            throw new FileNotFoundException("Referenced asset was not found.", path);
        // A nested directory junction may point outside the pack even when
        // the normalized path starts with the correct folder.
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked asset paths are not supported.");
            if (string.Equals(current, root, comparison)) break;
        }
        return path;
    }

    // Length-delimited tuple: neither an item ID nor an addon suffix can alias
    // another cache entry. Keep the full digest, not a truncated display hash.
    internal static string CachePath(string folder, string pack, string item, string variant)
        => ResolvedCachePath(folder, PackCacheIdentity.Resolve(folder, pack), item, variant);

    internal static string ResolvedCachePath(string folder, string identity, string item, string variant)
        => Path.Combine(folder, ".cache", "v2-" + IdentityHash(identity, item, variant) + ".png");

    internal static string FurnitureName(string pack, string item) =>
        "cil_generated_furniture__v2_" + IdentityHash(pack, item, "furniture");

    private static string IdentityHash(string pack, string item, string variant)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            writer.Write(pack.ToLowerInvariant());
            writer.Write(item.ToLowerInvariant());
            writer.Write(variant.ToLowerInvariant());
        }
        return Hash(bytes.ToArray());
    }

    internal static string ImportImage(string source, string assets)
    {
        byte[] bytes = File.ReadAllBytes(source);
        Directory.CreateDirectory(assets);
        string destination = Path.Combine(assets,
            Hash(bytes) + Path.GetExtension(source).ToLowerInvariant());
        if (File.Exists(destination))
        {
            if (!Equal(bytes, File.ReadAllBytes(destination)))
                throw new IOException("The content-addressed asset already exists with different contents: " + destination);
            return destination;
        }
        WriteNewFile(destination, bytes);
        return destination;
    }

    internal static void CopyCache(string source, string destination)
    {
        if (!File.Exists(source)) return;
        byte[] image = File.ReadAllBytes(source);
        string key = Path.ChangeExtension(source, ".key");
        string targetKey = Path.ChangeExtension(destination, ".key");
        byte[]? keyBytes = File.Exists(key) ? File.ReadAllBytes(key) : null;
        // Check both halves before publishing either. An interrupted copy can
        // be resumed, but never attach a different render key to an image.
        if (File.Exists(targetKey) && (keyBytes == null || !Equal(keyBytes, File.ReadAllBytes(targetKey))))
            throw new IOException("A different cache key already exists: " + targetKey);
        WriteNewFile(destination, image);
        if (keyBytes != null) WriteNewFile(targetKey, keyBytes);
    }

    private static void WriteNewFile(string destination, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
        {
            if (!Equal(bytes, File.ReadAllBytes(destination)))
                throw new IOException("An asset already exists with different contents: " + destination);
            return;
        }
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void WriteCache(string imagePath, byte[] png, string key)
    {
        // Commit complete images, never truncate the only distributed visual.
        // Image first: an interrupted key write merely triggers a re-render
        // when the source model is available; cache-only readers keep valid art.
        string keyPath = Path.ChangeExtension(imagePath, ".key");
        if (File.Exists(keyPath) && File.ReadAllText(keyPath) != key)
            ReplaceGeneratedFile(keyPath, Array.Empty<byte>());
        ReplaceGeneratedFile(imagePath, png);
        ReplaceGeneratedFile(keyPath, Encoding.UTF8.GetBytes(key));
    }

    private static void ReplaceGeneratedFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
}
