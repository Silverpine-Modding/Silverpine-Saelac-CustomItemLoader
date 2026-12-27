#nullable enable

using HarmonyLib;
using Silverpine.ModdingTools;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SilverpineMods.CustomItemLoader;

internal static class GeneratedFurnitureFactory
{
    private const string PrefabPrefix = "cil_generated_furniture__";

    private static readonly FieldInfo PickupableBulkField =
        AccessTools.Field(typeof(Pickupable), "bulk");
    private static readonly FieldInfo PickupableValueField =
        AccessTools.Field(typeof(Pickupable), "value");
    private static readonly FieldInfo PickupableDescriptionField =
        AccessTools.Field(typeof(Pickupable), "description");
    private static readonly FieldInfo PickupableCategoryField =
        AccessTools.Field(typeof(Pickupable), "itemCategory");
    private static readonly FieldInfo SerializedGameObjectField =
        AccessTools.Field(
            typeof(ItemComponent_Pickupable),
            "serializedGameObject");
    private static readonly FieldInfo PickupableSpriteField =
        AccessTools.Field(typeof(ItemComponent_Pickupable), "sprite");

    private static readonly Dictionary<string, GeneratedFurnitureRecord>
        ByPrefabName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, GeneratedFurnitureRecord>
        BySpriteKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LegacyPrefabNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<GameObject, GeneratedFurnitureRecord> LiveInstances = new();

    internal static void Attach(
        Item item,
        ItemDefinition definition,
        string packId,
        string itemId,
        Sprite sourceSprite,
        Sprite[]? sourceRotationSprites,
        bool[]? rotationFollowsMain,
        CustomItemWorkbenchType workbenchType,
        LightDefinition? light)
    {
        FurnitureDefinition settings =
            definition.furniture ?? new FurnitureDefinition();
        settings.Validate(
            usesImage: definition.UsesImageVisuals,
            usesModel: !string.IsNullOrWhiteSpace(definition.model));

        string prefabName = AssetFiles.FurnitureName(packId, itemId);
        if (ByPrefabName.ContainsKey(prefabName) || BySpriteKey.ContainsKey(item.spriteName))
            throw new InvalidOperationException(
                $"Generated furniture prefab '{prefabName}' is duplicated.");

        Sprite placedSprite = Plugin.CreatePlacementScale(
            item,
            sourceSprite,
            definition.placementScale,
            definition.placementOffsets?.Get(0));
        Sprite[] sourceRotations = NormalizeRotations(
            sourceSprite,
            sourceRotationSprites);
        bool[] followsMain = NormalizeFollowsMain(rotationFollowsMain);
        Sprite[] placedRotations = CreatePlacedRotations(
            item,
            sourceRotations,
            definition.placementScale,
            definition.placementOffsets);
        GameObject template = new(prefabName);
        SerializablePrefabRegistration? registration = null;
        string legacyName = PrefabPrefix + packId + "__" + itemId;
        ModRegistration? alias = null;
        bool ownsLegacyName = false;
        try
        {
            CreateTemplate(template, item, placedSprite, placedRotations, settings);
            registration = SerializablePrefabs.Register(Plugin.PluginGuid, prefabName, template);
            ItemComponent_Pickupable component = new(template);
            item.AddItemComponent(component);
            CustomItemSafety.RequireValid(item, $"Generated furniture '{prefabName}'", item.spriteName);

            string qualifiedId = packId + ":" + itemId;
            var record = new GeneratedFurnitureRecord(
                qualifiedId,
                item.spriteName,
                template,
                item,
                component,
                settings,
                sourceRotations,
                placedRotations,
                followsMain,
                workbenchType,
                light);
            ByPrefabName.Add(prefabName, record);
            BySpriteKey.Add(item.spriteName, record);
            // Old saves used an ambiguous delimiter. Keep the first claimant
            // as its legacy target, but allow both new identities to register.
            ownsLegacyName = LegacyPrefabNames.Add(legacyName);
            if (ownsLegacyName)
                alias = SerializablePrefabs.RegisterAlias(Plugin.PluginGuid, legacyName, prefabName);
            else
                Plugin.Log.LogWarning($"Furniture '{qualifiedId}' shares legacy prefab name '{legacyName}'. New saves use distinct names; the legacy alias remains with the first registered item.");
        }
        catch
        {
            alias?.Dispose();
            if (ownsLegacyName) LegacyPrefabNames.Remove(legacyName);
            ByPrefabName.Remove(prefabName);
            BySpriteKey.Remove(item.spriteName);
            if (registration != null) registration.Unregister(destroyTemplate: true);
            else if (template != null) UnityEngine.Object.Destroy(template);
            throw;
        }
    }

    internal static void UpdateSprite(string spriteKey, Sprite sourceSprite)
    {
        if (!BySpriteKey.TryGetValue(
                spriteKey,
                out GeneratedFurnitureRecord record))
            return;

        for (int index = 0; index < record.SourceRotationSprites.Length; index++)
            if (record.RotationFollowsMain[index])
                record.SourceRotationSprites[index] = sourceSprite;
        RefreshInstances(record);
        PickupableSpriteField.SetValue(record.ItemComponent, record.PlacedRotations[0]);
        SerializedGameObjectField.SetValue(
            record.ItemComponent,
            SerializationManager.SerializeSerializable(
                new List<GameObject> { record.Template }));
    }

    internal static void UpdateRotationSprite(
        string spriteKey,
        int rotationIndex,
        Sprite sourceSprite)
    {
        if (!BySpriteKey.TryGetValue(
                spriteKey,
                out GeneratedFurnitureRecord record) ||
            rotationIndex < 0 ||
            rotationIndex >= record.SourceRotationSprites.Length)
            return;

        record.SourceRotationSprites[rotationIndex] = sourceSprite;
        record.RotationFollowsMain[rotationIndex] = false;
        RefreshInstances(record);
    }

    private static void RefreshInstances(GeneratedFurnitureRecord record)
    {
        var placed = CreatePlacedRotations(record.ItemTemplate, record.SourceRotationSprites,
            GetPlacementScale(record.ItemTemplate));
        record.PlacedRotations = placed;
        ApplySprites(record.Template, placed[0], placed, record.Settings);
        if (record.Instances.Count == 0) return;
        // A renderer change can trigger other mods' callbacks. Snapshot just
        // the affected instances, not every pickupable in the current world.
        foreach (var instance in new List<GameObject>(record.Instances))
            if (instance != null) ApplySprites(instance, placed[0], placed, record.Settings);
    }

    internal static bool TryCreateItem(
        GameObject gameObject,
        out Item item)
    {
        if (TryGetRecord(
                gameObject,
                out GeneratedFurnitureRecord record) &&
            CustomItemApi.TryCreateItem(record.QualifiedId, out item))
            return true;

        item = null!;
        return false;
    }

    internal static void RestoreInstance(GameObject gameObject)
    {
        if (!TryGetRecord(
                gameObject,
                out GeneratedFurnitureRecord record))
            return;

        if (gameObject == record.Template) return;
        gameObject.hideFlags = HideFlags.None;
        LiveInstances[gameObject] = record;
        record.Instances.Add(gameObject);
        var placed = record.PlacedRotations;
        ApplySprites(gameObject, placed[0], placed, record.Settings);
        // Awake covers both new placement and instances reconstructed from saves.
        FurnitureSpriteLighting.ApplyDiffuse(gameObject.GetComponent<SpriteRenderer>());

        NPCVisibleObject visible =
            gameObject.GetComponent<NPCVisibleObject>() ??
            gameObject.AddComponent<NPCVisibleObject>();
        visible.description = record.ItemTemplate.name;
        ConfigureAdapters(gameObject, record);

        if (!gameObject.activeSelf)
            gameObject.SetActive(true);
    }

    internal static void ForgetInstance(GameObject instance)
    {
        // Names can change during placement; detach by identity on teardown.
        if (LiveInstances.Remove(instance, out var record)) record.Instances.Remove(instance);
    }

    // Native pickupable queries deserialize a temporary prefab and call
    // ObjectPool.CallStarts for each answer. Only bypass those reads when
    // the owning item is one of our generated furniture definitions.
    internal static bool TryGetPlacement(ItemComponent_Pickupable component, out GeneratedFurnitureRecord record)
    {
        record = null!;
        return component.item?.spriteName is string key && BySpriteKey.TryGetValue(key, out record!);
    }

    private static void CreateTemplate(
        GameObject template,
        Item item,
        Sprite sprite,
        Sprite[] rotationSprites,
        FurnitureDefinition settings)
    {
        template.SetActive(false);
        template.hideFlags = HideFlags.HideAndDontSave;
        UnityEngine.Object.DontDestroyOnLoad(template);

        SpriteRenderer renderer = FurnitureSpriteLighting.GetOrCreateRenderer(template);
        renderer.sprite = sprite;

        BoxCollider2D collider = template.AddComponent<BoxCollider2D>();
        ApplyCollider(
            collider,
            settings.turnable ? rotationSprites : new[] { sprite });

        template.AddComponent<TurfRegistrar>();
        TurfCollider turfCollider = template.AddComponent<TurfCollider>();
        turfCollider.passable = !settings.blocksMovement;
        turfCollider.abyss = false;

        NPCVisibleObject visible = template.AddComponent<NPCVisibleObject>();
        visible.description = item.name;

        Pickupable pickupable = template.AddComponent<Pickupable>();
        PickupableBulkField.SetValue(
            pickupable,
            Mathf.Max(0, Mathf.RoundToInt(item.bulk)));
        PickupableValueField.SetValue(pickupable, item.value);
        PickupableDescriptionField.SetValue(pickupable, item.description);
        PickupableCategoryField.SetValue(pickupable, item.itemCategory);
        pickupable.vendorCanCarry = false;
        pickupable.snappingOffset = settings.snappingOffset;
        pickupable.allowWallPlacement = settings.allowWallPlacement;
        pickupable.owned = false;

        template.AddComponent<YSorter>();
        if (settings.bed)
            template.AddComponent<Bed>();
        if (settings.turnable)
        {
            Turnable turnable = template.AddComponent<Turnable>();
            turnable.sprites = rotationSprites;
        }
        // Keep the native serializable light host present even when the
        // configured adapter is disabled. This avoids changing the prefab's
        // serialized component layout when a pack toggles its light.
        template.AddComponent<LightAttacher>();
    }

    private static void ConfigureAdapters(
        GameObject gameObject,
        GeneratedFurnitureRecord record)
    {
        CustomItemWorkbenchAdapter workbench =
            gameObject.GetComponent<CustomItemWorkbenchAdapter>();
        if (record.WorkbenchType == CustomItemWorkbenchType.None)
        {
            if (workbench != null)
                UnityEngine.Object.Destroy(workbench);
        }
        else
        {
            workbench ??=
                gameObject.AddComponent<CustomItemWorkbenchAdapter>();
            workbench.Configure(record.WorkbenchType);
        }

        CustomItemAlwaysOnLightAdapter lightAdapter =
            gameObject.GetComponent<CustomItemAlwaysOnLightAdapter>() ??
            gameObject.AddComponent<CustomItemAlwaysOnLightAdapter>();
        lightAdapter.Configure(record.Light);
    }

    private static void ApplySprites(
        GameObject gameObject,
        Sprite mainSprite,
        Sprite[] rotationSprites,
        FurnitureDefinition settings)
    {
        // Existing renderers can be temporarily unlit/tinted by native pickup
        // highlighting. A late GLB sprite update must not overwrite that state.
        SpriteRenderer renderer = FurnitureSpriteLighting.GetOrCreateRenderer(gameObject);
        renderer.sprite = mainSprite;

        BoxCollider2D collider =
            gameObject.GetComponent<BoxCollider2D>() ??
            gameObject.AddComponent<BoxCollider2D>();
        ApplyCollider(
            collider,
            settings.turnable ? rotationSprites : new[] { mainSprite });

        TurfCollider turfCollider =
            gameObject.GetComponent<TurfCollider>();
        if (turfCollider != null)
            turfCollider.passable = !settings.blocksMovement;

        Turnable turnable = gameObject.GetComponent<Turnable>();
        if (turnable != null)
        {
            int index = turnable.GetIndex();
            turnable.sprites = rotationSprites;
            turnable.SetRotation(index);
        }
    }

    private static void ApplyCollider(
        BoxCollider2D collider,
        IReadOnlyList<Sprite> sprites)
    {
        Vector2 minimum = sprites[0].bounds.min;
        Vector2 maximum = sprites[0].bounds.max;
        for (int index = 1; index < sprites.Count; index++)
        {
            Bounds bounds = sprites[index].bounds;
            minimum = Vector2.Min(minimum, bounds.min);
            maximum = Vector2.Max(maximum, bounds.max);
        }
        collider.size = maximum - minimum;
        collider.offset = (minimum + maximum) * 0.5f;
    }

    private static Sprite[] NormalizeRotations(
        Sprite mainSprite,
        Sprite[]? rotations)
    {
        var result = new Sprite[4];
        for (int index = 0; index < result.Length; index++)
            result[index] =
                rotations is { Length: 4 } && rotations[index] != null
                    ? rotations[index]
                    : mainSprite;
        result[0] = mainSprite;
        return result;
    }

    private static bool[] NormalizeFollowsMain(bool[]? followsMain)
    {
        var result = new[] { true, true, true, true };
        if (followsMain is not { Length: 4 })
            return result;
        Array.Copy(followsMain, result, result.Length);
        result[0] = true;
        return result;
    }

    private static Sprite[] CreatePlacedRotations(
        Item item,
        IReadOnlyList<Sprite> sourceSprites,
        float placementScale,
        PlacementOffsets? offsets = null)
    {
        if (offsets == null) Plugin.PlacementOffsetsByItem.TryGetValue(item.spriteName, out offsets);
        var result = new Sprite[4];
        for (int index = 0; index < result.Length; index++)
            result[index] = Plugin.CreatePlacementScale(
                item,
                sourceSprites[index],
                placementScale,
                offsets?.Get(index));
        return result;
    }

    private static float GetPlacementScale(Item item) =>
        Plugin.PlacementScales.TryGetValue(
            item.spriteName,
            out float scale)
            ? scale
            : 1f;

    private static bool TryGetRecord(
        GameObject gameObject,
        out GeneratedFurnitureRecord record)
    {
        record = null!;
        if (ByPrefabName.Count == 0 || gameObject == null)
            return false;

        // Match Silverpine's name before the first space or '(' without Split
        // allocations for every non-custom pickup in the world.
        string name = gameObject.name;
        if (!name.StartsWith(PrefabPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        int end = name.IndexOfAny(PrefabDelimiters);
        return ByPrefabName.TryGetValue(end < 0 ? name : name.Substring(0, end), out record!);
    }

    private static readonly char[] PrefabDelimiters = { ' ', '(' };

}

internal sealed class GeneratedFurnitureRecord
{
    internal GeneratedFurnitureRecord(
        string qualifiedId,
        string spriteKey,
        GameObject template,
        Item itemTemplate,
        ItemComponent_Pickupable itemComponent,
        FurnitureDefinition settings,
        Sprite[] sourceRotationSprites,
        Sprite[] placedRotations,
        bool[] rotationFollowsMain,
        CustomItemWorkbenchType workbenchType,
        LightDefinition? light)
    {
        QualifiedId = qualifiedId;
        SpriteKey = spriteKey;
        Template = template;
        ItemTemplate = itemTemplate;
        ItemComponent = itemComponent;
        Settings = settings;
        SourceRotationSprites = sourceRotationSprites;
        PlacedRotations = placedRotations;
        RotationFollowsMain = rotationFollowsMain;
        WorkbenchType = workbenchType;
        Light = light;
    }

    internal string QualifiedId { get; }
    internal string SpriteKey { get; }
    internal GameObject Template { get; }
    internal Item ItemTemplate { get; }
    internal ItemComponent_Pickupable ItemComponent { get; }
    internal FurnitureDefinition Settings { get; }
    internal Sprite[] SourceRotationSprites { get; }
    internal Sprite[] PlacedRotations { get; set; }
    internal HashSet<GameObject> Instances { get; } = new();
    internal bool[] RotationFollowsMain { get; }
    internal CustomItemWorkbenchType WorkbenchType { get; }
    internal LightDefinition? Light { get; }
}

[HarmonyPatch(typeof(Pickupable), "Awake")]
internal static class GeneratedFurnitureAwakePatch
{
    private static void Postfix(Pickupable __instance) =>
        GeneratedFurnitureFactory.RestoreInstance(__instance.gameObject);
}

[HarmonyPatch(typeof(ItemComponent_Pickupable), "GetSnappingOffset")]
internal static class GeneratedFurnitureSnapPatch
{
    private static bool Prefix(ItemComponent_Pickupable __instance, ref int __result)
    {
        if (!GeneratedFurnitureFactory.TryGetPlacement(__instance, out var record)) return true;
        __result = record.Settings.snappingOffset;
        return false;
    }
}

[HarmonyPatch(typeof(ItemComponent_Pickupable), "CanBePlacedOnWalls")]
internal static class GeneratedFurnitureWallPatch
{
    private static bool Prefix(ItemComponent_Pickupable __instance, ref bool __result)
    {
        if (!GeneratedFurnitureFactory.TryGetPlacement(__instance, out var record)) return true;
        __result = record.Settings.allowWallPlacement;
        return false;
    }
}

[HarmonyPatch(typeof(ItemComponent_Pickupable), "IsTurnable")]
internal static class GeneratedFurnitureTurnPatch
{
    private static bool Prefix(ItemComponent_Pickupable __instance, ref bool __result)
    {
        if (!GeneratedFurnitureFactory.TryGetPlacement(__instance, out var record)) return true;
        __result = record.Settings.turnable;
        return false;
    }
}

[HarmonyPatch(typeof(ItemComponent_Pickupable), "GetSprite")]
internal static class GeneratedFurnitureCursorPatch
{
    private static bool Prefix(ItemComponent_Pickupable __instance, int rotation, ref Sprite __result)
    {
        if (!GeneratedFurnitureFactory.TryGetPlacement(__instance, out var record)) return true;
        __result = record.PlacedRotations[VisualRules.FurnitureView(record.Settings.turnable, rotation)];
        return __result == null;
    }
}

[HarmonyPatch(typeof(Pickupable), "OnDestroy")]
internal static class GeneratedFurnitureDestroyPatch
{
    private static void Prefix(Pickupable __instance) =>
        GeneratedFurnitureFactory.ForgetInstance(__instance.gameObject);
}

[HarmonyPatch(typeof(Pickupable), nameof(Pickupable.GenerateItem))]
internal static class GeneratedFurniturePickupPatch
{
    private static bool Prefix(
        GameObject targetGameObject,
        ref Item __result)
    {
        if (!GeneratedFurnitureFactory.TryCreateItem(
                targetGameObject,
                out Item item))
            return true;

        __result = item;
        return false;
    }
}
