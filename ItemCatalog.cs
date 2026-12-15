#nullable enable
using System;
using System.Collections.Generic;

namespace SilverpineMods.CustomItemLoader;

// A scan or editor session has its own index. Match native FirstOrDefault
// semantics, including when a provider appends a template during registration.
internal sealed class ItemCatalog
{
    private readonly Dictionary<string, Item> names = new(StringComparer.OrdinalIgnoreCase);
    private List<Item>? library;
    private int indexed;

    internal void Invalidate()
    {
        library = null;
        names.Clear();
        indexed = 0;
    }

    internal Item? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var current = ItemLibrary.Items;
        if (current == null) return null;
        if (!ReferenceEquals(current, library) || current.Count < indexed)
        {
            Invalidate();
            library = current;
        }
        while (indexed < current.Count)
        {
            var item = current[indexed++];
            if (!string.IsNullOrWhiteSpace(item?.name)) names.TryAdd(item!.name, item);
        }
        return names.TryGetValue(name!, out var match) ? match : null;
    }
}
