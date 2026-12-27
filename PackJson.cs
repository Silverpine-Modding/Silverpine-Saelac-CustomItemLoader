using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SilverpineMods.CustomItemLoader;

internal static class PackJson
{
    // Unknown fields belong to other mods. Do not turn ISO-looking strings
    // into local dates or interpret their $-prefixed keys as serializer metadata.
    private static readonly JsonSerializerSettings Settings = new()
    {
        DateParseHandling = DateParseHandling.None,
        MetadataPropertyHandling = MetadataPropertyHandling.Ignore
    };

    internal static T? Read<T>(string text) where T : class =>
        JsonConvert.DeserializeObject<T>(text, Settings);

    // Only registration is allowed to recover individual rows. Opening a
    // partially recovered document for editing could silently lose data on save.
    internal static ItemPackDefinition? ReadForRegistration(string text, Action<string> warn)
    {
        try { return Read<ItemPackDefinition>(text); }
        catch (JsonException)
        {
            var root = Read<JObject>(text);
            var property = root?.Property("items", StringComparison.OrdinalIgnoreCase);
            if (property?.Value is not JArray rows) throw;
            property.Remove();
            var serializer = JsonSerializer.Create(Settings);
            var pack = root!.ToObject<ItemPackDefinition>(serializer)!;
            pack.items = new List<ItemDefinition?>(rows.Count);
            for (int index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                try { pack.items.Add(row.ToObject<ItemDefinition>(serializer)); }
                catch (JsonException error)
                {
                    var id = (row as JObject)?.GetValue("id", StringComparison.OrdinalIgnoreCase);
                    warn($"Skipped items[{index}] '{id ?? "<missing>"}': {error.Message}");
                }
            }
            return pack;
        }
    }
}

internal sealed class ItemPackDefinition
{
    public string? packId;
    public bool enabled = true;
    public List<ItemDefinition?>? items;
    [JsonExtensionData] public IDictionary<string, JToken>? extensionData;

    internal void Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(packId))
            throw new InvalidDataException($"Pack '{path}' has no packId.");
        if (packId.Any(character =>
                !(char.IsLetterOrDigit(character) || character is '.' or '_' or '-')))
            throw new InvalidDataException(
                "packId may contain only letters, numbers, dots, underscores, and hyphens.");
        if (items == null || items.Count == 0)
            throw new InvalidDataException($"Pack '{packId}' contains no items.");
    }
}
