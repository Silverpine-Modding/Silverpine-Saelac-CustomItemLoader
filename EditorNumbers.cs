using System;
using System.Collections.Generic;
using System.Linq;

namespace SilverpineMods.CustomItemLoader;

// An incomplete edit (for example "-" or "1e") cannot yet be represented
// in the typed definition. Keep the text with its item until fixed or removed.
internal sealed class EditorNumbers
{
    internal readonly Dictionary<string, string> Text = new();
    internal readonly HashSet<string> Invalid = new();

    internal void Forget(string prefix)
    {
        foreach (var key in Text.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
        {
            Text.Remove(key);
            Invalid.Remove(key);
        }
    }

    internal static string? ErrorIn(Dictionary<ItemDefinition, EditorNumbers> drafts)
    {
        foreach (var entry in drafts)
            if (entry.Value.Invalid.Count != 0)
                return $"'{entry.Key.id}': {entry.Value.Invalid.First()}";
        return null;
    }
}
