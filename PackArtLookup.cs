using System;
using System.Collections.Generic;
using System.IO;

namespace SilverpineMods.CustomItemLoader;

// One synchronous pack scan or art-index operation, never a process-wide cache.
// Old thumbnails used ambiguous concatenated names. Only build their ownership
// index if a legacy PNG actually exists, then reuse it for every remaining view.
internal sealed class PackArtLookup
{
    private static readonly string[] Variants = { "", "__furniture_right", "__furniture_back", "__furniture_left" };
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    private readonly Dictionary<string, Dictionary<string, string>> identities = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string?>> owners = new(StringComparer.OrdinalIgnoreCase);
    internal ModelHashes Hashes { get; } = new();

    internal string Resolve(string folder, string id)
    {
        if (!identities.TryGetValue(folder, out var map))
            identities.Add(folder, map = PackCacheIdentity.ReadMap(folder));
        return map.TryGetValue(id, out var stable) ? stable : id;
    }

    internal string Find(string folder, string pack, string item, string variant, Action<string> warn)
    {
        string stable = Resolve(folder, pack);
        return FindLegacy(folder, stable, item, variant, AssetFiles.ResolvedCachePath(folder, stable, item, variant), warn);
    }

    internal string FindLegacy(string folder, string stable, string item, string variant, string current, Action<string> warn)
    {
        if (File.Exists(current)) return current;
        string name = Name(stable, item, variant);
        string legacy = Path.Combine(folder, ".cache", name + ".png");
        if (!File.Exists(legacy)) return current;
        if (!owners.TryGetValue(folder, out var claims))
            owners.Add(folder, claims = Index(folder, warn));
        if (!claims.TryGetValue(name, out var owner) ||
            string.Equals(owner, current, StringComparison.OrdinalIgnoreCase)) return legacy;
        warn($"Ambiguous legacy GLB cache '{legacy}'. Re-render the affected items from their source GLBs.");
        return current;
    }

    private Dictionary<string, string?> Index(string folder, Action<string> warn)
    {
        var claims = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            ItemPackDefinition? pack;
            try { pack = PackJson.ReadForRegistration(File.ReadAllText(file.FullName), _ => { }); }
            catch (Exception error) { warn($"Cannot index '{file.Name}': {error.Message}"); continue; }
            if (pack?.items == null || pack.packId == null) continue;
            string stable = Resolve(folder, pack.packId);
            foreach (var item in pack.items)
            {
                if (item?.id == null || string.IsNullOrWhiteSpace(item.model)) continue;
                int count = item.furniture?.turnable == true ? 4 : 1;
                for (int i = 0; i < count; i++)
                {
                    string key = Name(stable, item.id, Variants[i]);
                    string path = AssetFiles.ResolvedCachePath(folder, stable, item.id, Variants[i]);
                    if (claims.TryGetValue(key, out var prior) && prior != path) claims[key] = null;
                    else claims[key] = path;
                }
            }
        }
        return claims;
    }

    private static string Name(string pack, string item, string variant)
    {
        string value = pack + "__" + item + variant;
        if (value.IndexOfAny(Invalid) >= 0)
            foreach (char invalid in Invalid) value = value.Replace(invalid, '_');
        return value;
    }
}
