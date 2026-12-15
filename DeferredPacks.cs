#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SilverpineMods.CustomItemLoader;

// A pack may depend on several providers. Retry only the rows for the slot
// that became available; an unrelated missing provider must not block them.
internal sealed class DeferredPacks
{
    private readonly Dictionary<string, HashSet<string>> bySlot = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(string slot, string path)
    {
        slot = slot.Trim();
        if (!bySlot.TryGetValue(slot, out var files))
            bySlot.Add(slot, files = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        files.Add(path);
    }

    internal string[] Take(string slot)
    {
        if (!bySlot.Remove(slot.Trim(), out var files)) return Array.Empty<string>();
        return files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal void Relocate(string oldPath, string newPath)
    {
        foreach (var files in bySlot.Values)
            if (files.Remove(oldPath)) files.Add(newPath);
    }
}
