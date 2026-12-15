#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace SilverpineMods.CustomItemLoader;

// Scoped to one registration pass or preview operation, never the whole session.
internal sealed class ModelHashes
{
    private readonly Dictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);

    internal Source Get(string path)
    {
        if (!sources.TryGetValue(path, out var source) || !source.IsCurrent())
            sources[path] = source = new Source(path);
        return source;
    }

    internal sealed class Source
    {
        private readonly string path;
        private readonly long length;
        private readonly DateTime written;
        private readonly byte[] digest;
        internal string Base64 { get; }
        internal string Hex => BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();

        internal Source(string path)
        {
            this.path = path;
            using var stream = File.OpenRead(path);
            length = stream.Length;
            written = File.GetLastWriteTimeUtc(path);
            using var sha = SHA256.Create();
            digest = sha.ComputeHash(stream);
            Base64 = Convert.ToBase64String(digest);
        }

        internal bool IsCurrent()
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length == length && file.LastWriteTimeUtc == written;
        }
    }
}
