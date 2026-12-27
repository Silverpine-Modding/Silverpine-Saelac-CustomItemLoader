#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SilverpineMods.CustomItemLoader;

// Cache keys also serve addon-defined views whose suffixes are not known here.
// Keep their original namespace when an author changes a draft's pack ID. This
// file travels with .cache; generated furniture/save IDs still use the real ID.
internal static class PackCacheIdentity
{
    private static string MapPath(string folder)
    {
        string cache = Path.Combine(folder, ".cache");
        string path = Path.Combine(cache, "pack-identities.map");
        foreach (string entry in new[] { cache, path })
            if ((File.Exists(entry) || Directory.Exists(entry)) && (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked cache folders or identity maps cannot be used for pack renaming.");
        return path;
    }

    internal static Dictionary<string, string> ReadMap(string folder) => Parse(Read(MapPath(folder)));

    internal static string Resolve(string folder, string packId)
    {
        string? text = Read(MapPath(folder));
        return text == null ? packId : Resolve(Parse(text), packId);
    }

    internal static Action? Bind(string folder, string packId, string originalId)
    {
        if (string.Equals(packId, originalId, StringComparison.OrdinalIgnoreCase)) return null;
        string path = MapPath(folder);
        if (!Directory.Exists(Path.GetDirectoryName(path))) return null;
        string? previous = Read(path);
        var identities = Parse(previous);
        string stable = Resolve(identities, originalId);
        if (string.Equals(Resolve(identities, packId), stable, StringComparison.OrdinalIgnoreCase)) return null;
        if (identities.ContainsKey(packId) || System.Linq.Enumerable.Contains(
                identities.Values, packId, StringComparer.OrdinalIgnoreCase))
            throw new IOException("This pack ID is already associated with different cached artwork. Choose a different ID.");
        identities.Add(packId, stable);
        string updated = JsonConvert.SerializeObject(identities, Formatting.Indented);
        if (System.Text.Encoding.UTF8.GetByteCount(updated) > 1024 * 1024)
            throw new InvalidDataException("Cache identity map is too large.");
        PackFileStore.Save(path, updated, previous);
        // Roll back only our own change if the following JSON commit fails.
        return () => PackFileStore.Save(path, previous ?? "{}", updated);
    }

    private static string? Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return null;
        if (file.Length > 1024 * 1024) throw new InvalidDataException("Cache identity map is too large.");
        return File.ReadAllText(path);
    }

    private static Dictionary<string, string> Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text == null) return result;
        try
        {
            if (text.Length > 1024 * 1024) throw new InvalidDataException("Cache identity map is too large.");
            var values = JObject.Parse(text, new JsonLoadSettings
                { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in values)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value?.Type != JTokenType.String ||
                    string.IsNullOrWhiteSpace((string?)pair.Value))
                    throw new InvalidDataException("Empty cache identity.");
                links.Add(pair.Key, (string)pair.Value!);
            }
            // Flatten each chain once, including maps created by older versions.
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in links.Keys)
            {
                if (result.ContainsKey(key)) continue;
                visiting.Clear();
                string current = key;
                while (links.TryGetValue(current, out var next))
                {
                    if (result.TryGetValue(current, out var stable)) { current = stable; break; }
                    if (!visiting.Add(current)) throw new InvalidDataException("Cache identities contain a cycle.");
                    current = next;
                }
                foreach (string alias in visiting) result.Add(alias, current);
            }
            return result;
        }
        catch (Exception error)
        {
            throw new InvalidDataException("The pack's .cache/pack-identities.map is invalid. Restore it from backup to keep cached artwork accessible.", error);
        }
    }

    private static string Resolve(Dictionary<string, string> identities, string packId)
    {
        return identities.TryGetValue(packId, out string? stable) ? stable : packId;
    }
}
