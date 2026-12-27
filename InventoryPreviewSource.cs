#nullable enable

using System;
using UnityEngine;

namespace SilverpineMods.CustomItemLoader;

internal readonly struct InventoryPreviewSource
{
    internal string Key { get; }
    private readonly Sprite? pickupSprite;

    internal InventoryPreviewSource(Item item)
    {
        // Pickupable.GenerateItem leaves the key empty. The component stores
        // the sprite, including the orientation when the item was picked up.
        Key = string.IsNullOrWhiteSpace(item.spriteName) ? "" : item.spriteName;
        pickupSprite = Key.Length == 0 ? item.GetItemComponent<ISpriteProvider>()?.Sprite : null;
    }

    // A GLB thumbnail can finish loading while the live model is being prepared.
    internal Sprite? Sprite => Key.Length == 0 ? pickupSprite :
        Plugin.CustomSprites.TryGetValue(Key, out var sprite) ? sprite : null;

    internal bool Matches(InventoryPreviewSource other) =>
        string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase) &&
        ReferenceEquals(pickupSprite, other.pickupSprite);
}
