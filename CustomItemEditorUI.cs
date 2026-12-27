#nullable enable

using Newtonsoft.Json;
using Silverpine.ModdingTools;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SilverpineMods.CustomItemLoader;

internal sealed partial class CustomItemEditorUI : ModToolBehaviour
{
    private const float DesignWidth = 1920f;
    private const float DesignHeight = 1080f;
    private const float ChoiceArrowWidth = 32f;
    private const float ChoiceMinimumValueWidth = 80f;
    private const float ChoiceMaximumValueWidth = 300f;
    private static readonly string[] EditorTabs = { "Item", "Appearance", "Placement", "Gameplay" };
    private static readonly string[] VisualTabs = { "Base Item", "Image", "GLB Model", "Cached art" };
    private static readonly string[] PreviewTabs = { "Inventory", "World" };
    private readonly Dictionary<IReadOnlyList<string>, float> choiceWidths = new();
    private readonly List<string?> slotIds = new();
    private readonly List<string> slotLabels = new();
    private IReadOnlyList<CustomEquipmentSlotInfo>? slotSnapshot;
    private Item? slotSource;
    private string? slotSelection;
    private int slotIndex;
    private const float TerrainTileScreenSize = 96f;

    private static readonly string[] Categories =
        Enum.GetNames(typeof(ItemCategory));
    private static readonly string[] Sounds =
        Enum.GetNames(typeof(ItemSound));
    private static readonly string[] PlacementModes =
        Enum.GetNames(typeof(PlacementMode));
    private static readonly string[] WorkbenchTypes =
        Enum.GetNames(typeof(CustomItemWorkbenchType));
    private static readonly string[] MarketBehaviors =
        Enum.GetNames(typeof(CustomItemMarketBehavior));
    private static readonly string[] FurnitureRotationNames =
        { "Front", "Right", "Back", "Left" };

    private static CustomItemEditorUI? instance;

    private readonly List<PackDocument> documents = new();
    private readonly ItemCatalog templates = new();
    private EditorNumbers numbers = new();
    private Dictionary<string, string> numberText => numbers.Text;
    private HashSet<string> invalidNumbers => numbers.Invalid;
    private IReadOnlyList<CustomAttributeModifierField>? knownFields;
    private CustomAttributeItemKind knownKinds;
    private CustomAttributeModifierField[] availableFields = Array.Empty<CustomAttributeModifierField>();
    private readonly List<UnityEngine.Object> previewObjects = new();
    private readonly List<UnityEngine.Object> placementPreviewObjects = new();
    private readonly Sprite?[] furnitureRotationPreviews = new Sprite?[4];
    private PackDocument? document;
    private int selectedItem;
    private int furniturePreviewRotation;
    private Vector2 packScroll;
    private Vector2 itemScroll;
    private Vector2 detailsScroll;
    private Vector2 cloneScroll;
    private Sprite? preview;
    private Sprite? placementPreview;
    private Sprite? grassTerrainSprite;
    private string placementPreviewNote = "";
    private string status = "";
    private string cloneSearch = "";
    private string[] cloneNames = Array.Empty<string>(), cloneMatches = Array.Empty<string>();
    private int cloneCount = -1;
    private string? matchedSearch, matchedName;
    private bool open;
    private bool generatingPreview;
    private int previewGeneration;
    private bool filePickerOpen;
    private bool closeConfirmation;
    private bool grassTerrainLookupAttempted;
    private bool identityExpanded = true;
    private bool baseBehaviorExpanded = true;
    private bool inheritedGameplayExpanded;
    private bool attributesExpanded;
    private bool worldPlacementExpanded = true;
    private bool generatedFurnitureExpanded = true;
    private bool gameValuesExpanded = true;
    private bool clonePickerExpanded;
    private GUIStyle? wrappedTextAreaStyle;

    private sealed class PackDocument
    {
        internal string Path = "";
        internal PackWorkspace Workspace = new();
        internal ItemPackDefinition Pack = new();
        internal string? SourceText;
        internal string SavedSnapshot = "";
        internal readonly Dictionary<ItemDefinition, EditorNumbers> Drafts = new();
        internal bool HasUnsavedChanges => SourceText == null || EditorNumbers.ErrorIn(Drafts) != null ||
            SavedSnapshot != JsonConvert.SerializeObject(Pack);
    }

    internal static void Open(ModToolSession session)
    {
        if (instance == null)
        {
            GameObject root = new("Custom Item Editor IMGUI");
            instance = root.AddComponent<CustomItemEditorUI>();
        }
        else
        {
            instance.gameObject.SetActive(true);
        }

        instance.AttachSession(session);
        session.EscapeHandler = instance.HandleEscapeRequest;
        instance.open = true;
        instance.closeConfirmation = false;
        instance.packPickerOpen = false;
        instance.removeConfirmation = false;
        instance.CloseArtLibrary();
        instance.grassTerrainSprite = null;
        instance.grassTerrainLookupAttempted = false;
        instance.RefreshDocuments();
    }

    private ItemDefinition? CurrentItem =>
        document?.Pack.items != null &&
        selectedItem >= 0 &&
        selectedItem < document.Pack.items.Count
            ? document.Pack.items[selectedItem]
            : null;

    private void Update()
    {
        if (filePickerOpen &&
            (GenericListUI.Instance == null ||
             !GenericListUI.Instance.gameObject.activeInHierarchy))
            EndFilePickerModal();

        // Escape is routed exclusively through ModTools' session handler.
        // Polling it here as well would race the framework's emergency close.
    }

    private void OnGUI()
    {
        if (!open || filePickerOpen)
            return;

        using ModGuiScope scope = ModGui.BeginScaled(DesignWidth, DesignHeight);
        GUI.enabled = true;
        GUI.color = Color.white;
        GUI.backgroundColor = Color.white;
        GUI.depth = -1000;

        GUISkin previousSkin = GUI.skin;
        EnsureEditorSkin();
        GUI.skin = editorSkin;
        try
        {
            if (closeConfirmation)
            {
                GUILayout.BeginArea(new Rect(560, 365, 800, 350), GUI.skin!.box);
                GUILayout.Label("Unsaved pack changes", editorHeading!);
                GUILayout.Label("One or more packs have unsaved edits. Keep editing to save each pack, or discard all unsaved edits and return to Mods.");
                if (GUILayout.Button("Keep editing")) closeConfirmation = false;
                if (GUILayout.Button("Discard unsaved edits and close"))
                { CloseImmediately(); GUIUtility.ExitGUI(); }
                GUILayout.EndArea();
                return;
            }
            Color old = GUI.color;
            GUI.color = new Color(0.055f, 0.075f, 0.095f, 0.99f);
            GUI.DrawTexture(
                new Rect(0, 0, DesignWidth, DesignHeight),
                Texture2D.whiteTexture);
            GUI.color = old;

            GUILayout.BeginArea(
                new Rect(12, 10, DesignWidth - 24, DesignHeight - 20));
            DrawHeader();
            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            DrawLibrarySidebar();
            GUILayout.Space(EditorFormLayout.PanelGap);
            if (assetLibraryOpen)
                DrawArtLibrary();
            else
            {
                DrawDetailsPanel();
                GUILayout.Space(EditorFormLayout.PanelGap);
                DrawPersistentPreview();
            }
            GUILayout.EndHorizontal();
            if (invalidNumbers.Count != 0)
                GUILayout.Label("Invalid numeric input: " + invalidNumbers.First() + ". Correct it before saving.");
            if (!string.IsNullOrWhiteSpace(status))
            {
                GUILayout.Space(10);
                GUILayout.Label(status, GUI.skin!.box);
            }
            GUILayout.EndArea();
        }
        finally { GUI.skin = previousSkin; }
    }

    private void DrawHeader()
    {
        GUILayout.BeginHorizontal(GUI.skin.box);
        GUILayout.Label("Custom Item Editor", GUILayout.Width(230));
        GUILayout.Label(document == null
            ? "Create or select an item pack."
            : string.IsNullOrWhiteSpace(document.Path)
                ? "New unsaved pack"
                : Path.GetFileName(document.Path));
        if (DrawActionButton("Asset library", 150))
        { OpenArtLibrary(); GUIUtility.ExitGUI(); }
        GUI.enabled = document != null;
        if (DrawActionButton("Save Pack", 110))
        { SaveCurrent(); GUIUtility.ExitGUI(); }
        GUI.enabled = true;
        if (DrawActionButton("Back to Mods", 150))
        { Close(); GUIUtility.ExitGUI(); }
        GUILayout.EndHorizontal();
    }


    private void DrawDetailsPanel()
    {
        GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(EditorFormLayout.DetailsWidth));
        ItemDefinition? item = CurrentItem;
        if (item == null)
        {
            GUILayout.FlexibleSpace();
            GUILayout.Label("No item selected.");
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
            return;
        }

        GUILayout.Label(item.name ?? "Unnamed item", editorHeading!);
        GUILayout.Label(item.id ?? "", editorMuted!);
        int nextTab = GUILayout.Toolbar(editorTab, EditorTabs, editorAction!, GUILayout.MinHeight(44));
        if (nextTab != editorTab) { editorTab = nextTab; detailsScroll = Vector2.zero; CancelOffsetDrag(); GUIUtility.ExitGUI(); }
        GUILayout.Space(14);
        detailsScroll = GUILayout.BeginScrollView(detailsScroll);
        formWidth = EditorFormLayout.ContentWidth;
        GUILayout.BeginVertical(GUILayout.Width(formWidth));
        if (editorTab == 0 && DrawFoldout("Identity", ref identityExpanded))
        {
            DrawText("Item ID", item.id ?? "", value => item.id = value);
            DrawText("Display name", item.name ?? "", value => item.name = value);
            BeginField("Description");
            string description = DrawWrappedTextInput(
                item.description ?? "",
                allowLineBreaks: true,
                minimumHeight: 70f);
            if (description != (item.description ?? "")) item.description = description;
            EndField();
        }

        if (editorTab == 0 && DrawFoldout("Prefab inheritance", ref baseBehaviorExpanded))
        {
            DrawCloneChoice(item);
            GUILayout.Space(5);
            DrawEquipmentSlotChoice(item);
        }

        if (editorTab == 3 && DrawFoldout("Inherited component overrides", ref inheritedGameplayExpanded))
            DrawComponentOverrides(item);

        if (editorTab == 3 && DrawFoldout(
                "Equipped attribute modifiers",
                ref attributesExpanded))
            DrawAttributeModifiers(item);

        if (editorTab == 2 && DrawFoldout(
                "World placement and interaction",
                ref worldPlacementExpanded))
        {
            DrawColumnPair(
                () =>
                {
                    DrawChoice(
                    "Placement",
                    item.placement ?? PlacementModes[0],
                    PlacementModes,
                    value =>
                    {
                        item.placement = value;
                        numbers.Forget("item.furniture.");
                        if (value.Equals(
                                nameof(PlacementMode.ClonedPrefab),
                                StringComparison.OrdinalIgnoreCase))
                        {
                            item.workbench = nameof(CustomItemWorkbenchType.None);
                            numbers.Forget("light.");
                            numbers.Forget("item.placementScale");
                            item.light = null;
                        }
                        item.furniture = value.Equals(
                            nameof(PlacementMode.GeneratedPrefab),
                            StringComparison.OrdinalIgnoreCase)
                            ? item.furniture ?? new FurnitureDefinition()
                            : null;
                        furniturePreviewRotation = 0;
                        RefreshPreview();
                    });
                    DrawHelp(IsClonedPrefabPlacement(item)
                        ? "Keeps the clone's original prefab, mechanics, and appearance."
                        : IsGeneratedPrefabPlacement(item)
                            ? "Generates pickupable furniture using the selected visual."
                            : "Uses the selected visual as a persistent placed WorldItem.");
                },
                () =>
                {
                    GUI.enabled = !IsClonedPrefabPlacement(item);
                    DrawChoice(
                        "Workbench action",
                        item.workbench ?? WorkbenchTypes[0],
                        WorkbenchTypes,
                        value => item.workbench = value);
                    GUI.enabled = true;
                    DrawHelp(IsClonedPrefabPlacement(item)
                        ? "Workbench adapters require Sprite or GeneratedPrefab placement."
                        : "Adds a workbench interaction to the placed object.");
                });
            bool clonedPrefabPlacement = IsClonedPrefabPlacement(item);
            bool generatedPrefabPlacement =
                IsGeneratedPrefabPlacement(item);
            bool supportsAdapters = !clonedPrefabPlacement;
            GUI.enabled = !clonedPrefabPlacement;
            DrawFloat(
                "Placed sprite scale",
                "item.placementScale",
                item.placementScale,
                value =>
                {
                    item.placementScale = value;
                    RefreshPlacementPreview();
                });
            GUI.enabled = true;
            DrawHelp(clonedPrefabPlacement
                ? "Not used by ClonedPrefab; its original prefab keeps its own scale."
                : "Scales this item's selected visual in the placement cursor and world.");
            DrawLightSettings(item, supportsAdapters);
            if (generatedPrefabPlacement &&
                DrawFoldout(
                    "Generated furniture",
                    ref generatedFurnitureExpanded))
                DrawFurnitureSettings(item);
        }

        if (editorTab == 0 && DrawFoldout("Game values", ref gameValuesExpanded))
        {
            DrawColumnPair(
                () => DrawChoice(
                    "Category",
                    item.category ?? Categories[0],
                    Categories,
                    value => item.category = value),
                () => DrawChoice(
                    "Sound",
                    item.sound ?? Sounds[0],
                    Sounds,
                    value => item.sound = value));
            DrawColumnPair(
                () => DrawInt(
                    "Gold value",
                    "item.value",
                    item.value,
                    value => item.value = value),
                () => DrawFloat(
                    "Bulk / weight",
                    "item.bulk",
                    item.bulk,
                    value => item.bulk = value));
            DrawMarketAndRepair(item);
        }

        if (editorTab == 1)
            DrawVisuals(item);
        GUILayout.Space(16);
        GUILayout.EndVertical();
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
    }

    private void DrawMarketAndRepair(ItemDefinition item)
    {
        DrawColumnPair(
            () =>
            {
                DrawChoice("Market crate", item.market ?? MarketBehaviors[0], MarketBehaviors,
                    value => item.market = value);
                DrawHelp(GetMarketBehaviorDescription(item.market));
            },
            () =>
            {
                DrawBool("Repair material", item.repairMaterial, value => item.repairMaterial = value);
                DrawHelp("Fills repair-bench material slots. The item's final gold value determines how much repair value it provides.");
            });
    }

    private bool DrawFoldout(string label, ref bool expanded)
    {
        if (GUILayout.Button(
                (expanded ? "▼  " : "▶  ") + label,
                editorFoldout!, GUILayout.MinHeight(46), GUILayout.ExpandWidth(true)))
            expanded = !expanded;
        return expanded;
    }

    private static string GetMarketBehaviorDescription(string? value)
    {
        if (value?.Equals(
                nameof(CustomItemMarketBehavior.Include),
                StringComparison.OrdinalIgnoreCase) == true)
            return "Always appears on the market board and can be sold through the market crate.";
        if (value?.Equals(
                nameof(CustomItemMarketBehavior.Exclude),
                StringComparison.OrdinalIgnoreCase) == true)
            return "Never appears on the market board or enters the market crate system.";
        return "Uses Silverpine's original rule: the custom sprite key must contain herb or ore.";
    }

    private void DrawComponentOverrides(ItemDefinition item)
    {
        Item? source = GetCloneTemplate(item);
        if (source == null)
        {
            GUILayout.Label(
                item.componentOverrides == null
                    ? "Choose a base item to expose its supported gameplay components."
                    : "The saved clone is unavailable. Existing overrides are " +
                      "preserved, but saving will require a valid clone.");
            return;
        }

        bool supported = false;
        ItemComponent_Edible? edible =
            source.GetItemComponent<ItemComponent_Edible>();
        if (edible != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Food and drink effects",
                item.componentOverrides?.edible != null, "override.edible.");
            if (enabled && item.componentOverrides?.edible == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.edible = new EdibleOverridesDefinition
                {
                    hungerRestored =
                        ItemComponentOverrideAccess.Get<int>(
                            edible, "hungerLoss"),
                    thirstRestored =
                        ItemComponentOverrideAccess.Get<int>(
                            edible, "thirstLoss"),
                    sanityChange =
                        ItemComponentOverrideAccess.Get<int>(
                            edible, "sanityGain"),
                    wellFed =
                        ItemComponentOverrideAccess.Get<bool>(
                            edible, "wellFed")
                };
            }
            else if (!enabled && item.componentOverrides?.edible != null)
            {
                item.componentOverrides.edible = null;
            }

            EdibleOverridesDefinition? values =
                item.componentOverrides?.edible;
            if (values != null)
            {
                DrawColumnPair(
                    () => DrawInt(
                        "Hunger restored",
                        "override.edible.hunger",
                        values.hungerRestored,
                        value => values.hungerRestored = value),
                    () => DrawInt(
                        "Thirst restored",
                        "override.edible.thirst",
                        values.thirstRestored,
                        value => values.thirstRestored = value));
                DrawColumnPair(
                    () => DrawInt(
                        "Sanity change",
                        "override.edible.sanity",
                        values.sanityChange,
                        value => values.sanityChange = value),
                    () => DrawBool(
                        "Well Fed effect",
                        values.wellFed,
                        value => values.wellFed = value));
            }
        }

        ItemComponent_MeleeWeapon? melee =
            source.GetItemComponent<ItemComponent_MeleeWeapon>();
        if (melee != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Melee weapon statistics",
                item.componentOverrides?.meleeWeapon != null, "override.melee.");
            if (enabled && item.componentOverrides?.meleeWeapon == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.meleeWeapon =
                    new MeleeWeaponOverridesDefinition
                    {
                        minimumDamage =
                            ItemComponentOverrideAccess.Get<int>(
                                melee, "minDamage"),
                        maximumDamage =
                            ItemComponentOverrideAccess.Get<int>(
                                melee, "maxDamage"),
                        criticalChance =
                            ItemComponentOverrideAccess.Get<float>(
                                melee, "critChance"),
                        parryChance =
                            ItemComponentOverrideAccess.Get<float>(
                                melee, "parryChance"),
                        energyCost =
                            ItemComponentOverrideAccess.Get<int>(
                                melee, "energyCost")
                    };
            }
            else if (!enabled &&
                     item.componentOverrides?.meleeWeapon != null)
            {
                item.componentOverrides.meleeWeapon = null;
            }

            MeleeWeaponOverridesDefinition? values =
                item.componentOverrides?.meleeWeapon;
            if (values != null)
            {
                DrawColumnPair(
                    () => DrawInt(
                        "Minimum damage",
                        "override.melee.minimumDamage",
                        values.minimumDamage,
                        value => values.minimumDamage = value),
                    () => DrawInt(
                        "Maximum damage",
                        "override.melee.maximumDamage",
                        values.maximumDamage,
                        value => values.maximumDamage = value));
                DrawColumnPair(
                    () => DrawFloat(
                        "Critical chance",
                        "override.melee.criticalChance",
                        values.criticalChance,
                        value => values.criticalChance = value),
                    () => DrawFloat(
                        "Parry chance",
                        "override.melee.parryChance",
                        values.parryChance,
                        value => values.parryChance = value));
                DrawInt(
                    "Energy cost",
                    "override.melee.energyCost",
                    values.energyCost,
                    value => values.energyCost = value);
            }
        }

        ItemComponent_RangedWeapon? ranged =
            source.GetItemComponent<ItemComponent_RangedWeapon>();
        if (ranged != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Ranged weapon statistics",
                item.componentOverrides?.rangedWeapon != null, "override.ranged.");
            if (enabled && item.componentOverrides?.rangedWeapon == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.rangedWeapon =
                    new RangedWeaponOverridesDefinition
                    {
                        minimumDamage =
                            ItemComponentOverrideAccess.Get<int>(
                                ranged, "minDamage"),
                        maximumDamage =
                            ItemComponentOverrideAccess.Get<int>(
                                ranged, "maxDamage"),
                        ammunitionItem =
                            ItemComponentOverrideAccess.Get<string>(
                                ranged, "ammunitionItemName")
                    };
            }
            else if (!enabled &&
                     item.componentOverrides?.rangedWeapon != null)
            {
                item.componentOverrides.rangedWeapon = null;
            }

            RangedWeaponOverridesDefinition? values =
                item.componentOverrides?.rangedWeapon;
            if (values != null)
            {
                DrawColumnPair(
                    () => DrawInt(
                        "Minimum damage",
                        "override.ranged.minimumDamage",
                        values.minimumDamage,
                        value => values.minimumDamage = value),
                    () => DrawInt(
                        "Maximum damage",
                        "override.ranged.maximumDamage",
                        values.maximumDamage,
                        value => values.maximumDamage = value));
                DrawText(
                    "Ammunition item",
                    values.ammunitionItem ?? "",
                    value => values.ammunitionItem = value);
            }
        }

        ItemComponent_Clothing? clothing =
            source.GetItemComponent<ItemComponent_Clothing>();
        if (clothing != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Armor defense values",
                item.componentOverrides?.armor != null, "override.armor.");
            if (enabled && item.componentOverrides?.armor == null)
            {
                Dictionary<DamageType, int> inherited =
                    ItemComponentOverrideAccess.GetArmorValues(clothing);
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.armor = new ArmorOverridesDefinition
                {
                    normalDefense = inherited[DamageType.Normal],
                    fireDefense = inherited[DamageType.Fire],
                    frostDefense = inherited[DamageType.Frost]
                };
            }
            else if (!enabled && item.componentOverrides?.armor != null)
            {
                item.componentOverrides.armor = null;
            }

            ArmorOverridesDefinition? values =
                item.componentOverrides?.armor;
            if (values != null)
            {
                DrawColumnPair(
                    () => DrawInt(
                        "Normal defense",
                        "override.armor.normalDefense",
                        values.normalDefense,
                        value => values.normalDefense = value),
                    () => DrawInt(
                        "Fire defense",
                        "override.armor.fireDefense",
                        values.fireDefense,
                        value => values.fireDefense = value));
                DrawInt(
                    "Frost defense",
                    "override.armor.frostDefense",
                    values.frostDefense,
                    value => values.frostDefense = value);
                GUILayout.Label(
                    "These are base armor values; item Quality applies " +
                    "Silverpine's normal armor multiplier in game. True " +
                    "damage remains unarmored.");
            }
        }

        ItemComponent_Durability? durability =
            source.GetItemComponent<ItemComponent_Durability>();
        if (durability != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Durability",
                item.componentOverrides?.durability != null, "override.durability.");
            if (enabled && item.componentOverrides?.durability == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.durability =
                    new DurabilityOverridesDefinition
                    {
                        maximum =
                            ItemComponentOverrideAccess.Get<float>(
                                durability, "maxDurability")
                    };
            }
            else if (!enabled &&
                     item.componentOverrides?.durability != null)
            {
                item.componentOverrides.durability = null;
            }

            DurabilityOverridesDefinition? values =
                item.componentOverrides?.durability;
            if (values != null)
                DrawFloat(
                    "Maximum durability",
                    "override.durability.maximum",
                    values.maximum,
                    value => values.maximum = value);
        }

        ItemComponent_Fuel? fuel =
            source.GetItemComponent<ItemComponent_Fuel>();
        if (fuel != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Fuel duration",
                item.componentOverrides?.fuel != null, "override.fuel.");
            if (enabled && item.componentOverrides?.fuel == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.fuel = new FuelOverridesDefinition
                {
                    minutes =
                        ItemComponentOverrideAccess.Get<int>(fuel, "minutes")
                };
            }
            else if (!enabled && item.componentOverrides?.fuel != null)
            {
                item.componentOverrides.fuel = null;
            }

            FuelOverridesDefinition? values = item.componentOverrides?.fuel;
            if (values != null)
                DrawInt(
                    "Fuel minutes",
                    "override.fuel.minutes",
                    values.minutes,
                    value => values.minutes = value);
        }

        ItemComponent_Expirable? expiration =
            source.GetItemComponent<ItemComponent_Expirable>();
        if (expiration != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Expiration",
                item.componentOverrides?.expiration != null, "override.expiration.");
            if (enabled && item.componentOverrides?.expiration == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.expiration =
                    new ExpirationOverridesDefinition
                    {
                        turnsRemaining =
                            ItemComponentOverrideAccess.Get<int>(
                                expiration, "turnsToExpire")
                    };
            }
            else if (!enabled &&
                     item.componentOverrides?.expiration != null)
            {
                item.componentOverrides.expiration = null;
            }

            ExpirationOverridesDefinition? values =
                item.componentOverrides?.expiration;
            if (values != null)
                DrawInt(
                    "Turns until expiry",
                    "override.expiration.turns",
                    values.turnsRemaining,
                    value => values.turnsRemaining = value);
        }

        ItemComponent_Cookable? cookable =
            source.GetItemComponent<ItemComponent_Cookable>();
        if (cookable != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Cooking result",
                item.componentOverrides?.cookable != null, "override.cookable.");
            if (enabled && item.componentOverrides?.cookable == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.cookable =
                    new CookableOverridesDefinition
                    {
                        resultItem = cookable.resultItem
                    };
            }
            else if (!enabled &&
                     item.componentOverrides?.cookable != null)
            {
                item.componentOverrides.cookable = null;
            }

            CookableOverridesDefinition? values =
                item.componentOverrides?.cookable;
            if (values != null)
                DrawText(
                    "Cooked result item",
                    values.resultItem ?? "",
                    value => values.resultItem = value);
        }

        ItemComponent_Potion? potion =
            source.GetItemComponent<ItemComponent_Potion>();
        if (potion != null)
        {
            supported = true;
            bool enabled = DrawOverrideToggle(
                "Potion potency",
                item.componentOverrides?.potion != null, "override.potion.");
            if (enabled && item.componentOverrides?.potion == null)
            {
                item.componentOverrides ??= new ComponentOverridesDefinition();
                item.componentOverrides.potion = new PotionOverridesDefinition
                {
                    potency =
                        ItemComponentOverrideAccess.Get<float>(
                            potion, "potency")
                };
            }
            else if (!enabled && item.componentOverrides?.potion != null)
            {
                item.componentOverrides.potion = null;
            }

            PotionOverridesDefinition? values =
                item.componentOverrides?.potion;
            if (values != null)
                DrawFloat(
                    "Potency",
                    "override.potion.potency",
                    values.potency,
                    value => values.potency = value);
        }

        if (!supported)
            GUILayout.Label(
                "This base item has no gameplay components currently exposed " +
                "for overrides.");
        else
            GUILayout.Label(
                "Enable only the inherited component groups you want to change.");

        if (item.componentOverrides?.IsEmpty == true)
            item.componentOverrides = null;
    }

    private bool DrawOverrideToggle(string label, bool current, string prefix)
    {
        bool next = GUILayout.Toggle(
            current,
            (current ? "✓  " : "") + label,
            GUI.skin.button);
        if (next != current) numbers.Forget(prefix);
        return next;
    }

    private void DrawAttributeModifiers(ItemDefinition item)
    {
        Item? source = GetCloneTemplate(item);
        CustomAttributeItemKind itemKinds = source == null
            ? CustomAttributeItemKind.None
            : CustomAttributeModifierApi.GetItemKinds(source);
        bool compatible =
            source != null &&
            itemKinds != CustomAttributeItemKind.None &&
            source.GetEquipmentSlotType() != EquipmentSlotType.NotEquipable &&
            (string.IsNullOrWhiteSpace(item.equipmentSlot) ||
             !CustomEquipmentSlotRegistry.TryGetSlot(
                 item.equipmentSlot,
                 out CustomEquipmentSlotInfo selectedSlot) ||
             selectedSlot.SlotType != EquipmentSlotType.NotEquipable);
        if (!compatible)
        {
            GUILayout.Label(
                item.attributeModifiers == null
                    ? "Choose an equipable armor, clothing, or weapon base item to add " +
                      "equipped modifiers."
                    : "The selected clone is not compatible. Existing modifier " +
                      "values are preserved, but saving requires an equipable " +
                      "armor, clothing, or weapon clone.");
            if (item.attributeModifiers != null && GUILayout.Button("Clear incompatible modifiers"))
            {
                item.attributeModifiers = null;
                numbers.Forget("attributes.");
            }
            return;
        }

        bool enabled = DrawOverrideToggle(
            "Enable equipped modifiers",
            item.attributeModifiers != null, "attributes.");
        if (enabled && item.attributeModifiers == null)
            item.attributeModifiers = new AttributeModifiersDefinition();
        else if (!enabled && item.attributeModifiers != null)
        {
            item.attributeModifiers = null;
        }

        AttributeModifiersDefinition? values = item.attributeModifiers;
        if (values == null)
            return;

        GUILayout.Label(
            "Basic modifiers are applied while this item is equipped and stack " +
            "with other equipment and enchantments.");
        DrawColumnPair(
            () => DrawInt(
                "Maximum health",
                "attributes.maxHealth",
                values.maxHealth,
                value => values.maxHealth = value),
            () => DrawInt(
                "Maximum energy",
                "attributes.maxEnergy",
                values.maxEnergy,
                value => values.maxEnergy = value));
        DrawColumnPair(
            () => DrawInt(
                "Carry capacity",
                "attributes.carryCapacity",
                values.carryCapacity,
                value => values.carryCapacity = value),
            () => DrawInt(
                "Normal armor bonus",
                "attributes.normalArmor",
                values.normalArmor,
                value => values.normalArmor = value));
        DrawColumnPair(
            () => DrawInt(
                "Fire armor bonus",
                "attributes.fireArmor",
                values.fireArmor,
                value => values.fireArmor = value),
            () => DrawInt(
                "Frost armor bonus",
                "attributes.frostArmor",
                values.frostArmor,
                value => values.frostArmor = value));

        var allFields = CustomAttributeModifierApi.GetExtensionFields();
        if (!ReferenceEquals(knownFields, allFields) || knownKinds != itemKinds)
        {
            knownKinds = itemKinds;
            knownFields = allFields;
            availableFields = allFields.Where(field => field.Supports(itemKinds)).ToArray();
        }
        IReadOnlyList<CustomAttributeModifierField> extensionFields = availableFields;
        if (extensionFields.Count == 0)
        {
            GUILayout.Label(
                "Install AttributeExpansion to expose critical chance, parry, " +
                "regeneration, movement, potion, market, reflection, and " +
                "durability modifiers here.");
        }
        else
        {
            GUILayout.Space(5);
            GUILayout.Label("AttributeExpansion modifiers");
            for (int index = 0; index < extensionFields.Count; index += 2)
            {
                CustomAttributeModifierField left = extensionFields[index];
                if (index + 1 < extensionFields.Count)
                {
                    CustomAttributeModifierField right =
                        extensionFields[index + 1];
                    DrawColumnPair(
                        () => DrawExtensionModifier(values, left),
                        () => DrawExtensionModifier(values, right));
                }
                else
                {
                    DrawExtensionModifier(values, left);
                }
            }
            GUILayout.Label(
                "Percentage and multiplier fields use decimal values: " +
                "0.10 means +10%. Hover-independent explanations appear below.");
            foreach (CustomAttributeModifierField field in extensionFields)
                GUILayout.Label($"{field.DisplayName}: {field.Description}");
        }

        if (values.IsEmpty)
            GUILayout.Label("All modifier values are currently zero.");
    }

    private void DrawExtensionModifier(
        AttributeModifiersDefinition values,
        CustomAttributeModifierField field)
    {
        DrawFloat(
            field.DisplayName,
            "attributes.extension." + field.Id,
            values.GetExtensionValue(field),
            value => values.SetExtensionValue(field.Id, value));
    }

    private void DrawBool(
        string label,
        bool value,
        Action<bool> assign)
    {
        BeginField(label);
        bool next = GUILayout.Toggle(value, value ? "Enabled" : "Disabled", editorAction!,
            GUILayout.Width(144), GUILayout.MinHeight(EditorFormLayout.ControlHeight));
        if (next != value)
            assign(next);
        EndField();
    }

    private Item? GetCloneTemplate(ItemDefinition item) => templates.Find(item.clone);

    private void DrawCloneChoice(ItemDefinition item)
    {
        BeginField("Clone item");
        GUILayout.BeginHorizontal();
        string cloneAction = clonePickerExpanded ? "Hide browser" : "Change…";
        DrawWrappedValue(
            string.IsNullOrWhiteSpace(item.clone)
                ? "(No clone — inert item)"
                : item.clone!,
            GetActionButtonReservation(cloneAction, 105) + GetActionButtonReservation("Clear", 70));
        if (DrawActionButton(cloneAction, 105))
        {
            cloneCount = -1;
            templates.Invalidate();
            clonePickerExpanded = !clonePickerExpanded;
        }
        GUI.enabled = !string.IsNullOrWhiteSpace(item.clone);
        if (DrawActionButton("Clear", 70))
        {
            item.clone = null;
            item.componentOverrides = null;
            item.attributeModifiers = null;
            numbers.Forget("override.");
            numbers.Forget("attributes.");
            clonePickerExpanded = false;
            RefreshPreview();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        EndField();

        if (!clonePickerExpanded)
        {
            DrawHelp(
                string.IsNullOrWhiteSpace(item.clone)
                    ? "Choose Change… to select inherited gameplay behavior."
                    : "The selected prefab supplies this item's gameplay components.");
            return;
        }

        BeginField("Find base item");
        GUILayout.BeginHorizontal();
        cloneSearch = DrawWrappedTextInput(cloneSearch,
            reservedWidth: GetActionButtonReservation("×", 32));
        if (DrawActionButton("×", 32))
            cloneSearch = "";
        GUILayout.EndHorizontal();
        EndField();

        if (cloneCount != ItemLibrary.Items.Count)
        {
            cloneNames = ItemLibrary.Items.Where(value => !string.IsNullOrWhiteSpace(value?.name))
                .Select(value => value.name).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
            cloneCount = ItemLibrary.Items.Count;
            matchedSearch = null;
        }
        if (matchedSearch != cloneSearch || matchedName != item.name)
        {
            cloneScroll = Vector2.zero;
            matchedSearch = cloneSearch;
            matchedName = item.name;
            cloneMatches = cloneNames.Where(value =>
                !string.Equals(value, item.name, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(cloneSearch) ||
                 value.IndexOf(cloneSearch, StringComparison.OrdinalIgnoreCase) >= 0)).Take(80).ToArray();
        }
        string[] matches = cloneMatches;

        cloneScroll = GUILayout.BeginScrollView(
            cloneScroll,
            GUI.skin.box,
            GUILayout.Height(125));
        foreach (string match in matches)
        {
            Color old = GUI.backgroundColor;
            if (string.Equals(
                    match,
                    item.clone,
                    StringComparison.OrdinalIgnoreCase))
                GUI.backgroundColor = new Color(0.55f, 0.75f, 0.92f);
            if (GUILayout.Button(match))
            {
                if (!string.Equals(
                        item.clone,
                        match,
                        StringComparison.OrdinalIgnoreCase))
                {
                    item.clone = match;
                    item.componentOverrides = null;
                    item.attributeModifiers = null;
                    numbers.Forget("override.");
                    numbers.Forget("attributes.");
                }
                RefreshPreview();
                clonePickerExpanded = false;
                status = "Selected base behavior: " + match;
            }
            GUI.backgroundColor = old;
        }
        if (matches.Length == 0)
            GUILayout.Label("No matching base items.");
        GUILayout.EndScrollView();
    }

    private void DrawEquipmentSlotChoice(ItemDefinition item)
    {
        IReadOnlyList<CustomEquipmentSlotInfo> registered =
            CustomEquipmentSlotRegistry.GetSlots();
        var ids = slotIds;
        var labels = slotLabels;
        var source = GetCloneTemplate(item);
        if (!ReferenceEquals(registered, slotSnapshot) || !ReferenceEquals(source, slotSource) ||
            slotSelection != item.equipmentSlot)
        {
            slotSnapshot = registered;
            slotSource = source;
            slotSelection = item.equipmentSlot;
            choiceWidths.Remove(labels);
            ids.Clear();
            labels.Clear();
            ids.Add(null);
            labels.Add(GetInheritedSlotLabel(item));
            slotIndex = slotSelection == null ? 0 : -1;
            foreach (var slot in registered)
            {
                if (string.Equals(slotSelection?.Trim(), slot.Id, StringComparison.OrdinalIgnoreCase))
                    slotIndex = ids.Count;
                ids.Add(slot.Id);
                labels.Add(slot.IsBaseGame ? slot.DisplayName : $"{slot.DisplayName} [{slot.Id}]");
            }
            if (slotIndex < 0)
            {
                ids.Insert(1, slotSelection);
                labels.Insert(1, $"Unavailable [{slotSelection}]");
                slotIndex = 1;
            }
        }
        int index = slotIndex;

        BeginField("Equipment slot");
        GUILayout.BeginHorizontal();
        if (DrawActionButton("◀", GetChoiceArrowWidth()))
        {
            int next = (index - 1 + ids.Count) % ids.Count;
            item.equipmentSlot = ids[next];
        }

        DrawChoiceValue(labels[index], labels);

        if (DrawActionButton("▶", GetChoiceArrowWidth()))
        {
            int next = (index + 1) % ids.Count;
            item.equipmentSlot = ids[next];
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        EndField();

        if (item.equipmentSlot == null)
        {
            DrawHelp(
                "Uses the cloned item's slot. Without a clone, the item is " +
                "not equipable.");
        }
        else if (CustomEquipmentSlotRegistry.TryGetSlot(
                     item.equipmentSlot,
                     out CustomEquipmentSlotInfo selected) &&
                 selected.NumericValue ==
                 (int)EquipmentSlotType.NotEquipable)
        {
            DrawHelp(
                "Explicitly disables equipping, even when the clone is equipable.");
        }
        else
        {
            DrawHelp(
                "Overrides the clone's slot. Add-on mods can register more " +
                "choices through CustomEquipmentSlotRegistry.");
        }
    }

    private string GetInheritedSlotLabel(ItemDefinition item)
    {
        Item? source = GetCloneTemplate(item);
        if (source == null)
            return "Inherit (not equipable)";

        int numericValue = (int)source.GetEquipmentSlotType();
        return CustomEquipmentSlotRegistry.TryGetSlot(
            numericValue,
            out CustomEquipmentSlotInfo slot)
            ? $"Inherit ({slot.DisplayName})"
            : $"Inherit (slot {numericValue})";
    }

    private void DrawVisuals(ItemDefinition item)
    {
        int mode = !string.IsNullOrWhiteSpace(item.artAssetId) ? 3 : item.useCloneVisuals
            ? 0
            : item.model != null
                ? 2
                : 1;
        int next = GUILayout.Toolbar(
            mode,
            VisualTabs, editorAction!, GUILayout.MinHeight(44));
        if (next != mode)
        {
            if (next == 3) { OpenArtLibrary(); GUIUtility.ExitGUI(); return; }
            numbers.Forget("icon.");
            numbers.Forget("item.furniture.glbRotations.");
            item.artAssetId = null;
            item.artOriginalName = null;
            item.cachedArtRotations = null;
            if (next == 0)
            {
                item.useCloneVisuals = true;
                item.image = null;
                item.model = null;
                if (item.furniture != null)
                    item.furniture.glbRotations = null;
            }
            else if (next == 1)
            {
                item.useCloneVisuals = false;
                item.image = "";
                item.model = null;
                if (item.furniture != null)
                    item.furniture.glbRotations = null;
            }
            else
            {
                item.useCloneVisuals = false;
                item.model = "";
                item.image = null;
                item.icon ??= new IconDefinition();
                if (item.furniture != null)
                    item.furniture.rotationSprites = null;
            }
            ClearPreview();
            if (next == 0)
                RefreshPreview();
            GUIUtility.ExitGUI();
        }

        if (next == 0)
        {
            Item? source = GetCloneTemplate(item);
            GUILayout.Label(
                source == null
                    ? "Choose a clone under Prefab inheritance to use its " +
                      "base-game inventory and placement visuals."
                    : $"Using the cloned visuals from {source.name}. No " +
                      "custom image or GLB is required.");
        }
        else if (next == 1)
        {
            DrawAssetPath(
                "Image",
                item.image ?? "",
                value => { item.image = value; item.artOriginalName = null; },
                () => BrowseAsset(
                    path => HasExtension(path, ".png", ".jpg", ".jpeg"),
                    value => item.image = value));
        }
        else if (next == 3)
        {
            GUILayout.Label(item.artOriginalName ?? "Cached asset", editorHeading!);
            GUILayout.Label("Pack-local cached images; the source GLB is not required.");
            if (GUILayout.Button("Choose cached asset")) { OpenArtLibrary(); GUIUtility.ExitGUI(); }
        }
        else
        {
            var icon = item.icon ?? new IconDefinition();
            DrawAssetPath(
                "GLB model",
                item.model ?? "",
                value => { item.model = value; item.artOriginalName = null; },
                () => BrowseModelAsset(
                    value => item.model = value));
            if (!string.IsNullOrWhiteSpace(item.artOriginalName))
                GUILayout.Label(item.artOriginalName, editorMuted!);
            BeginField("Rotation X / Y / Z");
            GUILayout.BeginHorizontal();
            float[] rotation = icon.rotation is { Length: 3 } ? icon.rotation : new[] { 20f, 135f, 0f };
            for (int axis = 0; axis < 3; axis++)
            {
                int captured = axis;
                DrawFloatInline(
                    "icon.rotation." + axis,
                    rotation[axis],
                    value => { item.icon = icon; icon.rotation = rotation; rotation[captured] = value; });
                if (axis < 2) GUILayout.Space(12);
            }
            GUILayout.EndHorizontal();
            EndField();
            DrawColumnPair(
                () => DrawFloat(
                    "Zoom",
                    "icon.zoom",
                    icon.zoom,
                    value => { item.icon = icon; icon.zoom = value; }),
                () => DrawInt(
                    "Resolution",
                    "icon.resolution",
                    icon.resolution,
                    value => { item.icon = icon; icon.resolution = value; }));
            DrawHelp(
                "GLBs are imported into BepInEx/shared/ArtLibrary/models/ " +
                "as shared authoring sources with readable names plus a short " +
                "content hash, outside every pack. Several items or packs can " +
                "reference one model. " +
                "Render GLB Preview " +
                "writes distributable PNGs into the pack's .cache folder; " +
                "cache-only installs use a static inventory image instead of " +
                "the live 3D spin.");
        }

        GUILayout.Space(5);
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Refresh Preview"))
                RefreshPreview();
            GUI.enabled = next == 2 && !generatingPreview;
            if (GUILayout.Button(
                    generatingPreview ? "Generating…" : "Render GLB Preview"))
                GenerateGlbPreview();
            GUI.enabled = true;
            if (GUILayout.Button("Clear Preview"))
                ClearPreview();
            GUILayout.EndHorizontal();
            GUI.enabled = preview != null;
            if (GUILayout.Button("Add current art to shared library")) PublishCurrentArt();
            GUI.enabled = true;
            if (IsGeneratedPrefabPlacement(item) && item.furniture?.turnable == true)
                DrawFurnitureRotations(item, item.furniture);
        }
    }


    private void DrawPreviewBox(Sprite? sprite, bool placed)
    {
        Rect rect = GUILayoutUtility.GetRect(
            200, 400, 320, 400, GUILayout.ExpandWidth(true));
        Color old = GUI.color;
        GUI.color = placed
            ? new Color(0.11f, 0.16f, 0.13f, 1f)
            : new Color(0.12f, 0.14f, 0.16f, 1f);
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = old;
        if (sprite == null)
        {
            GUI.Label(rect, "No preview loaded.");
            return;
        }

        if (!placed)
        {
            DrawSpriteTexture(
                sprite,
                FitRect(rect, sprite.rect.width, sprite.rect.height));
            return;
        }

        DrawWorldPlacement(sprite, rect);
    }

    private void DrawGrassTerrainTile(Rect rect)
    {
        Color old = GUI.color;
        GUI.color = new Color(0.04f, 0.055f, 0.045f, 0.9f);
        GUI.DrawTexture(
            new Rect(rect.x - 2f, rect.y - 2f, rect.width + 4f, rect.height + 4f),
            Texture2D.whiteTexture);
        GUI.color = Color.white;

        Sprite? grass = GetGrassTerrainSprite();
        if (grass != null)
        {
            DrawSpriteTexture(grass, rect);
            GUI.color = old;
            return;
        }

        GUI.color = new Color(0.22f, 0.39f, 0.18f, 1f);
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = new Color(0.28f, 0.47f, 0.21f, 0.7f);
        float patch = rect.width * 0.18f;
        GUI.DrawTexture(
            new Rect(rect.x + patch, rect.y + patch * 0.6f, patch, patch * 0.55f),
            Texture2D.whiteTexture);
        GUI.DrawTexture(
            new Rect(
                rect.xMax - patch * 1.7f,
                rect.yMax - patch * 1.3f,
                patch * 0.8f,
                patch * 0.5f),
            Texture2D.whiteTexture);
        GUI.color = old;
    }

    private Sprite? GetGrassTerrainSprite()
    {
        if (grassTerrainSprite != null)
            return grassTerrainSprite;
        if (grassTerrainLookupAttempted)
            return null;

        grassTerrainLookupAttempted = true;
        foreach (SpriteRenderer renderer in
                 Resources.FindObjectsOfTypeAll<SpriteRenderer>())
        {
            if (renderer == null || renderer.sprite == null)
                continue;
            string objectName = renderer.gameObject.name;
            if (!objectName.Equals(
                    "prefab_tile_grass",
                    StringComparison.OrdinalIgnoreCase) &&
                !objectName.StartsWith(
                    "prefab_tile_grass (",
                    StringComparison.OrdinalIgnoreCase))
                continue;

            grassTerrainSprite = renderer.sprite;
            Plugin.Log.LogInfo(
                $"Item editor is using terrain sprite " +
                $"'{grassTerrainSprite.name}' as its one-tile size reference.");
            return grassTerrainSprite;
        }

        foreach (Sprite candidate in Resources.FindObjectsOfTypeAll<Sprite>())
        {
            if (candidate == null || !candidate.name.Equals(
                    "grass",
                    StringComparison.OrdinalIgnoreCase))
                continue;
            grassTerrainSprite = candidate;
            return grassTerrainSprite;
        }

        Plugin.Log.LogWarning(
            "Item editor could not locate prefab_tile_grass; " +
            "using the built-in one-tile grass reference.");
        return null;
    }

    private static Rect FitRect(Rect bounds, float width, float height)
    {
        float scale = Mathf.Min(bounds.width / width, bounds.height / height);
        float fittedWidth = width * scale;
        float fittedHeight = height * scale;
        return new Rect(
            bounds.center.x - fittedWidth * 0.5f,
            bounds.center.y - fittedHeight * 0.5f,
            fittedWidth,
            fittedHeight);
    }

    private static void DrawSpriteTexture(Sprite sprite, Rect destination)
    {
        Rect source = sprite.textureRect;
        Texture texture = sprite.texture;
        Rect coordinates = new(
            source.x / texture.width,
            source.y / texture.height,
            source.width / texture.width,
            source.height / texture.height);
        GUI.DrawTextureWithTexCoords(
            destination,
            texture,
            coordinates,
            alphaBlend: true);
    }

    private void DrawAssetPath(
        string label,
        string value,
        Action<string> assign,
        Action browse)
    {
        BeginField(label);
        GUILayout.BeginHorizontal();
        string next = DrawWrappedTextInput(value,
            reservedWidth: GetActionButtonReservation("Browse", 75));
        if (next != value)
            assign(next);
        if (DrawActionButton("Browse", 75))
            browse();
        GUILayout.EndHorizontal();
        EndField();
    }

    private void DrawLightSettings(
        ItemDefinition item,
        bool supportsAdapters)
    {
        GUILayout.Space(5);
        bool current = item.light?.enabled == true;
        GUI.enabled = supportsAdapters;
        bool next = GUILayout.Toggle(current, "Always-on lantern light");
        GUI.enabled = true;
        if (next != current)
        {
            numbers.Forget("light.");
            item.light = next ? new LightDefinition() : null;
        }

        if (item.light == null || !item.light.enabled)
        {
            DrawHelp(supportsAdapters
                ? "Optional Silverpine-style area light for this placed object."
                : "Always-on lights require Sprite or GeneratedPrefab placement.");
            return;
        }

        var color = item.light.Color;
        float[]? channels = item.light.color is { Length: 3 } ? item.light.color : null;
        BeginField("Light color R / G / B");
        GUILayout.BeginHorizontal();
        for (int channel = 0; channel < 3; channel++)
        {
            int captured = channel;
            DrawFloatInline(
                "light.color." + channel,
                color[channel],
                value =>
                {
                    channels ??= new[] { color.r, color.g, color.b };
                    channels[captured] = value;
                    item.light.color = channels;
                });
            if (channel < 2) GUILayout.Space(12);
        }
        GUILayout.EndHorizontal();
        EndField();
        DrawColumnPair(
            () => DrawFloat(
                "Light radius",
                "light.radius",
                item.light.radius,
                value => item.light.radius = value),
            () => DrawFloat(
                "Light intensity",
                "light.intensity",
                item.light.intensity,
                value => item.light.intensity = value));
        item.light.flicker = GUILayout.Toggle(
            item.light.flicker,
            "Lantern flicker");
        GUILayout.Label(
            "Defaults match Silverpine's portable oil lantern.");
    }

    private void DrawFurnitureSettings(ItemDefinition item)
    {
        var furniture = item.furniture ?? DefaultFurniture;
        DrawColumnPair(
            () => DrawBool(
                "Blocks movement",
                furniture.blocksMovement,
                value => (item.furniture ??= new FurnitureDefinition()).blocksMovement = value),
            () => DrawBool(
                "Turnable",
                furniture.turnable,
                value =>
                {
                    (item.furniture ??= new FurnitureDefinition()).turnable = value;
                    numbers.Forget("item.furniture.glbRotations.");
                    furniture = item.furniture;
                    if (value && item.cachedArtRotations != null)
                        furniture.rotationSprites = JsonConvert.DeserializeObject<FurnitureRotationSpritesDefinition>(
                            JsonConvert.SerializeObject(item.cachedArtRotations));
                    if (!value)
                    {
                        furniture.rotationSprites = null;
                        furniture.glbRotations = null;
                        furniturePreviewRotation = 0;
                    }
                    RefreshPreview();
                }));
        DrawColumnPair(
            () => DrawBool(
                "Bed / sleeping",
                furniture.bed,
                value => (item.furniture ??= new FurnitureDefinition()).bed = value),
            () => DrawBool(
                "Wall placement",
                furniture.allowWallPlacement,
                value => (item.furniture ??= new FurnitureDefinition()).allowWallPlacement = value));
        DrawInt(
            "Snapping offset",
            "item.furniture.snappingOffset",
            furniture.snappingOffset,
            value => (item.furniture ??= new FurnitureDefinition()).snappingOffset = value);
        if (furniture.turnable)
            GUILayout.Label("Edit directional art under Appearance; position each view in the World preview.");
        GUILayout.Label(
            "Turnable cycles Front → Right → Back → Left. Bed uses " +
            "Silverpine's native Sleep rules. The generated prefab returns " +
            "this exact custom item when picked up.");
    }

    private void DrawFurnitureRotations(
        ItemDefinition item,
        FurnitureDefinition furniture)
    {
        GUILayout.Space(5);
        GUILayout.Label("Directional turnable appearance");
        if (item.model != null)
        {
            var rotations = furniture.glbRotations ?? DefaultRotations;
            DrawColumnPair(
                () => DrawFloat(
                    "Right yaw offset",
                    "item.furniture.glbRotations.rightYawOffset",
                    rotations.rightYawOffset,
                    value => (furniture.glbRotations ??= new FurnitureGlbRotationsDefinition()).rightYawOffset = value),
                () => DrawFloat(
                    "Back yaw offset",
                    "item.furniture.glbRotations.backYawOffset",
                    rotations.backYawOffset,
                    value => (furniture.glbRotations ??= new FurnitureGlbRotationsDefinition()).backYawOffset = value));
            DrawFloat(
                "Left yaw offset",
                "item.furniture.glbRotations.leftYawOffset",
                rotations.leftYawOffset,
                value => (furniture.glbRotations ??= new FurnitureGlbRotationsDefinition()).leftYawOffset = value);
            GUILayout.Label(
                "Front uses the inventory GLB rotation. Side views reuse its " +
                "X/Z, zoom, and resolution and add these Y-axis offsets. " +
                "Render GLB Preview generates all four views.");
            return;
        }

        var sprites = furniture.rotationSprites;
        GUILayout.Label(
            item.useCloneVisuals
                ? "Front uses the cloned base-item visual. Optional side " +
                  "images fall back to Front when omitted."
                : "Front uses the main item image. Optional side images " +
                  "fall back to Front when omitted.");
        DrawDirectionalImagePath(
            "Right sprite",
            sprites?.right,
            value => (furniture.rotationSprites ??= new FurnitureRotationSpritesDefinition()).right = value);
        DrawDirectionalImagePath(
            "Back sprite",
            sprites?.back,
            value => (furniture.rotationSprites ??= new FurnitureRotationSpritesDefinition()).back = value);
        DrawDirectionalImagePath(
            "Left sprite",
            sprites?.left,
            value => (furniture.rotationSprites ??= new FurnitureRotationSpritesDefinition()).left = value);
    }

    private void DrawDirectionalImagePath(
        string label,
        string? current,
        Action<string?> assign)
    {
        DrawAssetPath(
            label,
            current ?? "",
            value =>
            {
                assign(string.IsNullOrWhiteSpace(value) ? null : value);
            },
            () => BrowseAsset(
                path => HasExtension(path, ".png", ".jpg", ".jpeg"),
                value => assign(value)));
    }

    private void DrawText(
        string label,
        string value,
        Action<string> assign)
    {
        BeginField(label);
        string next = DrawWrappedTextInput(value);
        if (next != value)
            assign(next);
        EndField();
    }

    private void DrawInt(
        string label,
        string key,
        int value,
        Action<int> assign)
    {
        BeginField(label);
        if (!numberText.TryGetValue(key, out string text))
            numberText[key] = text = value.ToString(CultureInfo.InvariantCulture);
        string next = GUILayout.TextField(text, GUILayout.MinWidth(80), GUILayout.MinHeight(EditorFormLayout.ControlHeight));
        if (text != next)
        {
            numberText[key] = next;
            if (int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                invalidNumbers.Remove(key);
                if (parsed != value) assign(parsed);
            }
            else invalidNumbers.Add(key);
        }
        EndField();
    }

    private void DrawFloat(
        string label,
        string key,
        float value,
        Action<float> assign)
    {
        BeginField(label);
        DrawFloatInline(key, value, assign);
        EndField();
    }

    private void DrawFloatInline(
        string key,
        float value,
        Action<float> assign)
    {
        if (!numberText.TryGetValue(key, out string text))
            numberText[key] = text = value.ToString("R", CultureInfo.InvariantCulture);
        string next = GUILayout.TextField(text, GUILayout.MinWidth(80), GUILayout.MinHeight(EditorFormLayout.ControlHeight));
        if (text == next) return;
        numberText[key] = next;
        if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
            !float.IsNaN(parsed) && !float.IsInfinity(parsed))
        {
            invalidNumbers.Remove(key);
            if (VisualRules.Changed(value, parsed)) assign(parsed);
        }
        else invalidNumbers.Add(key);
    }

    private void ResetNumbers()
    {
        var item = CurrentItem;
        if (item == null || document == null) { numbers = new EditorNumbers(); return; }
        if (!document.Drafts.TryGetValue(item, out var draft))
            document.Drafts.Add(item, draft = new EditorNumbers());
        numbers = draft;
    }

    private string DrawWrappedTextInput(
        string value,
        bool allowLineBreaks = false,
        float minimumHeight = 0f,
        float? availableWidth = null,
        float reservedWidth = 0f)
    {
        wrappedTextAreaStyle ??= new GUIStyle(GUI.skin.textArea)
        {
            wordWrap = true,
            stretchWidth = false,
            stretchHeight = false,
            fixedWidth = 0f,
            fixedHeight = 0f,
            alignment = TextAnchor.UpperLeft,
            contentOffset = Vector2.zero,
            clipping = TextClipping.Clip
        };

        // Reserve adjacent actions before measuring. The same width and style
        // are then used for painting, so every wrapped line fits in the box.
        GUIStyle style = wrappedTextAreaStyle;
        float width = EditorFormLayout.TextInputWidth(availableWidth ?? formWidth, style.margin.horizontal, reservedWidth);
        float height = EditorFormLayout.TextInputHeight(
            style.CalcHeight(new GUIContent(EditorFormLayout.TextMeasurement(value)), width), minimumHeight);
        string next = GUILayout.TextArea(value, style, GUILayout.Width(width), GUILayout.Height(height));

        if (!allowLineBreaks)
            next = next.Replace("\r", "").Replace("\n", "");
        return next;
    }

    private void DrawWrappedValue(string value, float reservedWidth)
    {
        GUIStyle style = editorValue!;
        float width = EditorFormLayout.TextInputWidth(formWidth, style.margin.horizontal, reservedWidth);
        GUIContent content = new(value);
        float height = EditorFormLayout.TextInputHeight(style.CalcHeight(content, width), 0f);
        GUILayout.Label(content, style, GUILayout.Width(width), GUILayout.Height(height));
    }

    private void DrawChoice(
        string label,
        string current,
        IReadOnlyList<string> values,
        Action<string> assign)
    {
        BeginField(label);
        GUILayout.BeginHorizontal();
        int index = IndexOf(values, current);
        if (DrawActionButton("◀", GetChoiceArrowWidth()))
            assign(values[(index - 1 + values.Count) % values.Count]);
        DrawChoiceValue(values[index], values);
        if (DrawActionButton("▶", GetChoiceArrowWidth()))
            assign(values[(index + 1) % values.Count]);
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
        EndField();
    }

    private void DrawChoiceValue(string selected, IReadOnlyList<string> values)
    {
        // Measure and paint with exactly the same style (font AND padding).
        // Measuring GUI.skin.label then painting a padded textArea made even
        // "Miscellaneous" and "Automatic" wrap their final character.
        GUIStyle style = editorValue!;
        if (!choiceWidths.TryGetValue(values, out float measured))
        {
            measured = ChoiceMinimumValueWidth;
            for (int i = 0; i < values.Count; i++)
                measured = Mathf.Max(measured, Mathf.Ceil(style.CalcSize(new GUIContent(values[i])).x) + 4f);
            choiceWidths.Add(values, measured);
        }
        float width = EditorFormLayout.ChoiceWidth(formWidth,
            Mathf.Min(measured, ChoiceMaximumValueWidth), GetChoiceArrowWidth());
        GUIContent content = new(selected);
        float height = EditorFormLayout.ChoiceHeight(style.CalcHeight(content, width));
        GUILayout.Space(6);
        // Explicit height also covers unusually long addon slot names at the
        // bounded width. The row grows downward instead of hiding lines.
        GUILayout.Label(content, style, GUILayout.Width(width), GUILayout.Height(height));
        GUILayout.Space(6);
    }

    private float GetChoiceArrowWidth() =>
        Mathf.Max(ChoiceArrowWidth, editorAction!.CalcSize(new GUIContent("◀")).x + 12f,
            editorAction.CalcSize(new GUIContent("▶")).x + 12f);

    private void DrawColumnPair(Action left, Action right)
    {
        float available = formWidth;
        if (!EditorFormLayout.UseColumns(available))
        {
            left();
            right();
            return;
        }
        float column = EditorFormLayout.ColumnWidth(available);
        GUILayout.BeginHorizontal();
        try
        {
            formWidth = column;
            GUILayout.BeginVertical(GUILayout.Width(column));
            left();
            GUILayout.EndVertical();
            GUILayout.Space(EditorFormLayout.ColumnGap);
            GUILayout.BeginVertical(GUILayout.Width(column));
            right();
            GUILayout.EndVertical();
        }
        finally { formWidth = available; }
        GUILayout.EndHorizontal();
    }

    private static bool IsClonedPrefabPlacement(ItemDefinition item) =>
        item.placement?.Equals(
            nameof(PlacementMode.ClonedPrefab),
            StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsGeneratedPrefabPlacement(ItemDefinition item) =>
        item.placement?.Equals(
            nameof(PlacementMode.GeneratedPrefab),
            StringComparison.OrdinalIgnoreCase) == true;

    // Display-only defaults: opening a panel must not modify the document.
    private static readonly FurnitureDefinition DefaultFurniture = new();
    private static readonly FurnitureGlbRotationsDefinition DefaultRotations = new();

    private static int IndexOf(
        IReadOnlyList<string> values,
        string current)
    {
        for (int i = 0; i < values.Count; i++)
            if (values[i].Equals(
                    current,
                    StringComparison.OrdinalIgnoreCase))
                return i;
        return 0;
    }

    private void CreateNewPack()
    {
        string id = "my.item.pack";
        for (int suffix = 2; documents.Any(p => string.Equals(p.Pack.packId, id, StringComparison.OrdinalIgnoreCase)) ||
             Directory.Exists(Path.GetDirectoryName(PackFileStore.NewPackPath(Plugin.DefinitionDirectory, id))) ||
             File.Exists(Path.GetDirectoryName(PackFileStore.NewPackPath(Plugin.DefinitionDirectory, id))); suffix++)
            id = "my.item.pack." + suffix;
        document = new PackDocument
        {
            Pack = new ItemPackDefinition
            {
                packId = id,
                items = new List<ItemDefinition?> { NewItem() }
            }
        };
        documents.Add(document);
        selectedItem = 0;
        SelectionChanged();
        status =
            "New pack created. Choose base-item visuals, an image, or a GLB " +
            "before saving.";
    }

    private void AddItem()
    {
        if (document == null)
            return;
        document.Pack.items ??= new List<ItemDefinition?>();
        ItemDefinition added = NewItem();
        for (int suffix = 2; document.Pack.items.Any(i =>
                 string.Equals(i?.id, added.id, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(i?.name, added.name, StringComparison.OrdinalIgnoreCase)); suffix++)
        {
            added.id = "new_item_" + suffix;
            added.name = "New Item " + suffix;
        }
        document.Pack.items.Add(added);
        selectedItem = document.Pack.items.Count - 1;
        SelectionChanged();
    }

    private void DuplicateItem()
    {
        if (document?.Pack.items == null || CurrentItem == null)
            return;
        ItemDefinition? copy = PackJson.Read<ItemDefinition>(
            JsonConvert.SerializeObject(CurrentItem));
        if (copy == null)
            return;
        string sourceId = copy.id ?? "item";
        string sourceName = copy.name ?? "Item";
        copy.id = sourceId + "_copy";
        copy.name = sourceName + " Copy";
        for (int suffix = 2; document.Pack.items.Any(i =>
                 string.Equals(i?.id, copy.id, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(i?.name, copy.name, StringComparison.OrdinalIgnoreCase)); suffix++)
        {
            copy.id = sourceId + "_copy" + suffix;
            copy.name = sourceName + " Copy " + suffix;
        }
        try
        {
            if (!copy.useCloneVisuals && !string.IsNullOrWhiteSpace(copy.model))
            {
                string folder = GetPackFolder();
                var lookup = new PackArtLookup();
                if (!File.Exists(ItemPackLoader.ResolveModelSourcePath(folder, copy.model!, false)))
                    ValidateDistributionCaches(CurrentItem!, folder, lookup);
                foreach (string variant in new[] { "", "__furniture_front", "__furniture_right", "__furniture_back", "__furniture_left" })
                    AssetFiles.CopyCache(
                        lookup.Find(folder, CachePackId, sourceId, variant, WarnCache),
                        AssetFiles.ResolvedCachePath(folder, lookup.Resolve(folder, CachePackId), copy.id, variant));
            }
            document.Pack.items.Add(copy);
            selectedItem = document.Pack.items.Count - 1;
            SelectionChanged();
        }
        catch (Exception error) { status = "Duplicate failed: " + error.Message; }
    }

    private static ItemDefinition NewItem() => new()
    {
        id = "new_item",
        name = "New Item",
        description = "",
        image = "",
        clone = null,
        category = nameof(ItemCategory.Miscellaneous),
        sound = nameof(ItemSound.None),
        market = nameof(CustomItemMarketBehavior.Automatic),
        repairMaterial = false,
        placement = nameof(PlacementMode.Sprite),
        placementScale = 1f,
        workbench = nameof(CustomItemWorkbenchType.None),
        light = null,
        value = 0,
        bulk = 1f
    };

    private void RefreshDocuments()
    {
        templates.Invalidate();
        string previous = document?.Path ?? "";
        documents.Clear();
        foreach (string path in PackFileStore.FindPacks(Plugin.DefinitionDirectory, message => Plugin.Log.LogWarning(message)))
        {
            try
            {
                string sourceText = File.ReadAllText(path);
                ItemPackDefinition? pack = PackJson.Read<ItemPackDefinition>(sourceText);
                if (pack != null)
                    documents.Add(new PackDocument { Path = path, Pack = pack, Workspace = new PackWorkspace(path, pack.packId),
                        SourceText = sourceText, SavedSnapshot = JsonConvert.SerializeObject(pack) });
            }
            catch (Exception exception)
            {
                status =
                    $"Could not read {Path.GetFileName(path)}: {exception.Message}";
                Plugin.Log.LogError(
                    $"Item editor could not read '{path}': {exception}");
            }
        }

        PackDocument? restored = documents.FirstOrDefault(value =>
            value.Path.Equals(previous, StringComparison.OrdinalIgnoreCase));
        if (restored != null)
            SelectDocument(restored);
        else if (documents.Count > 0)
            SelectDocument(documents[0]);
        else if (document != null && string.IsNullOrWhiteSpace(document.Path))
            SelectionChanged();
        else
        {
            document = null;
            selectedItem = 0;
            SelectionChanged();
        }
    }

    private void SelectDocument(PackDocument value)
    {
        document = value;
        selectedItem = 0;
        SelectionChanged();
        status = "Loaded " + Path.GetFileName(value.Path);
    }

    private void SelectItem(int index)
    {
        selectedItem = index;
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        CancelOffsetDrag();
        removeConfirmation = false;
        if (assetLibraryOpen) CloseArtLibrary();
        ResetNumbers();
        furniturePreviewRotation = 0;
        cloneSearch = "";
        cloneScroll = Vector2.zero;
        clonePickerExpanded = false;
        detailsScroll = Vector2.zero;
        RefreshPreview();
    }

    private void SaveCurrent()
    {
        if (document == null)
            return;

        try
        {
            if (EditorNumbers.ErrorIn(document.Drafts) is string invalid)
                throw new InvalidDataException("Correct the numeric field on " + invalid);
            if ((document.SourceText == null || !string.Equals(CachePackId, document.Pack.packId, StringComparison.OrdinalIgnoreCase)) &&
                documents.Any(p => p != document &&
                    string.Equals(p.Pack.packId, document.Pack.packId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Another open pack already uses this pack ID.");
            // Check destination ownership before validation creates any caches.
            document.Workspace.Destination(Plugin.DefinitionDirectory, document.Path,
                document.Pack.packId ?? "", document.SourceText);
            document.Pack.Validate(
                string.IsNullOrWhiteSpace(document.Path)
                    ? "new pack"
                    : document.Path);
            string workspaceFolder = GetPackFolder();
            var lookup = new PackArtLookup();
            templates.Invalidate();
            var names = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (ItemDefinition? item in document.Pack.items!)
            {
                if (item == null)
                    throw new InvalidDataException(
                        "The pack contains a null item.");
                item.Validate();
                if (!string.IsNullOrWhiteSpace(item.clone) && GetCloneTemplate(item) == null &&
                    (!names.Contains(item.clone!) || item.useCloneVisuals))
                    throw new InvalidDataException(
                        $"Item '{item.id}' references unavailable clone '{item.clone}'. " +
                        "Register the source first or select a different clone.");
                if (item.componentOverrides != null)
                {
                    Item? source = GetCloneTemplate(item);
                    if (source == null)
                        throw new InvalidDataException(
                            $"Item '{item.id}' has componentOverrides but no " +
                            "valid clone item.");
                    item.componentOverrides.ValidateAgainst(source);
                    string? ammoName = item.componentOverrides.rangedWeapon?.ammunitionItem?.Trim();
                    if (!string.IsNullOrWhiteSpace(ammoName))
                    {
                        ItemDefinition? localAmmo = document.Pack.items.FirstOrDefault(i =>
                            string.Equals(i?.name?.Trim(), ammoName, StringComparison.OrdinalIgnoreCase));
                        Item? ammo = localAmmo != null ? GetCloneTemplate(localAmmo) : templates.Find(ammoName);
                        if (ammo?.GetItemComponent<ItemComponent_Charges>() == null)
                            throw new InvalidDataException($"Item '{item.id}': ammunition '{ammoName}' must inherit ItemComponent_Charges (for example a quiver).");
                    }
                }
                if (item.attributeModifiers != null)
                {
                    Item? source = GetCloneTemplate(item);
                    if (source == null)
                        throw new InvalidDataException(
                            $"Item '{item.id}' has attributeModifiers but no " +
                            "valid clone item.");
                    item.attributeModifiers.ValidateAgainst(source);
                }
                ValidateEnum<ItemCategory>(item.category, "category");
                ValidateEnum<ItemSound>(item.sound, "sound");
                ValidateEnum<PlacementMode>(item.placement, "placement");
                ValidateEnum<CustomItemWorkbenchType>(
                    item.workbench,
                    "workbench");
                ValidateEnum<CustomItemMarketBehavior>(
                    item.market,
                    "market");
                ValidateFurniturePickupableInvariant(item);
                if (item.placement?.Equals(
                        nameof(PlacementMode.ClonedPrefab),
                        StringComparison.OrdinalIgnoreCase) == true &&
                    !item.workbench?.Equals(
                        nameof(CustomItemWorkbenchType.None),
                        StringComparison.OrdinalIgnoreCase) == true)
                    throw new InvalidDataException(
                        "Workbench adapters require Sprite or GeneratedPrefab placement.");
                if (item.placement?.Equals(
                        nameof(PlacementMode.ClonedPrefab),
                        StringComparison.OrdinalIgnoreCase) == true &&
                    item.light?.enabled == true)
                    throw new InvalidDataException(
                        "Always-on lights require Sprite or GeneratedPrefab placement.");
                if (!item.placement?.Equals(
                        nameof(PlacementMode.GeneratedPrefab),
                        StringComparison.OrdinalIgnoreCase) == true &&
                    item.furniture != null)
                    throw new InvalidDataException(
                        "Furniture settings require GeneratedPrefab placement.");
                if (!names.Add(item.name!.Trim()))
                    throw new InvalidDataException(
                        $"Duplicate item name '{item.name}'.");
                if (!ids.Add(item.id!))
                    throw new InvalidDataException(
                        $"Duplicate item ID '{item.id}'.");
                ValidateAsset(item, workspaceFolder, lookup);
            }

            string json = JsonConvert.SerializeObject(
                document.Pack,
                Formatting.Indented,
                new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore
                });
            string oldFolder = document.Workspace.Folder;
            string oldPath = document.Path;
            ++previewGeneration; // Pending renders must not publish into the old folder.
            document.Path = document.Workspace.Save(Plugin.DefinitionDirectory, document.Path,
                document.Pack.packId ?? "", document.SourceText,
                destination => PackFileStore.Save(destination, json, document.SourceText));
            document.SourceText = json;
            CustomItemApi.SourceSaved(oldPath, document.Path);
            document.SavedSnapshot = JsonConvert.SerializeObject(document.Pack);
            string saved = Path.GetFileName(document.Path);
            // Keep other documents (and their unsaved edits) in memory.
            document.Drafts.Clear();
            ResetNumbers();
            status =
                $"Saved {saved}. " +
                (string.Equals(oldFolder, document.Workspace.Folder, StringComparison.Ordinal) ? "" :
                    $"Pack folder is now '{Path.GetFileName(document.Workspace.Folder)}'. ") +
                "Restart Silverpine to register changes.";
        }
        catch (Exception exception)
        {
            // A failed rollback must not leave this document pointing at an old
            // path and accidentally create a second pack on the next attempt.
            if (!string.IsNullOrEmpty(document.Path) && !string.IsNullOrEmpty(document.Workspace.Folder))
                document.Path = Path.Combine(document.Workspace.Folder, Path.GetFileName(document.Path));
            status = "Save failed: " + exception.Message;
            Plugin.Log.LogError("Item editor save failed: " + exception);
        }
    }

    private void ValidateFurniturePickupableInvariant(
        ItemDefinition item)
    {
        if (!string.Equals(item.category,
                nameof(ItemCategory.Furniture),
                StringComparison.OrdinalIgnoreCase))
            return;

        if (item.placement?.Equals(
                nameof(PlacementMode.GeneratedPrefab),
                StringComparison.OrdinalIgnoreCase) == true)
            return;

        if (item.placement?.Equals(
                nameof(PlacementMode.ClonedPrefab),
                StringComparison.OrdinalIgnoreCase) == true &&
            GetCloneTemplate(item)?
                .GetItemComponent<ItemComponent_Pickupable>() != null)
            return;

        throw new InvalidDataException(
            $"Item '{item.id}' uses category 'Furniture' without a " +
            "pickupable furniture placement. Use GeneratedPrefab, or use " +
            "ClonedPrefab with a pickupable furniture clone; otherwise " +
            "choose a non-Furniture category.");
    }

    private void ValidateAsset(ItemDefinition item, string folder, PackArtLookup lookup)
    {
        if (!item.useCloneVisuals)
        {
            string relative = !string.IsNullOrWhiteSpace(item.image)
                ? item.image!
                : item.model!;
            bool usesModel = !string.IsNullOrWhiteSpace(item.model);
            string path = usesModel
                ? ItemPackLoader.ResolveModelSourcePath(
                    folder,
                    relative,
                    requireExists: false)
                : ResolveAsset(folder, relative);
            if (!string.IsNullOrWhiteSpace(item.image) &&
                !HasExtension(path, ".png", ".jpg", ".jpeg"))
                throw new InvalidDataException(
                    $"Item '{item.id}' uses an unsupported image type.");
            if (!string.IsNullOrWhiteSpace(item.model) &&
                !HasExtension(path, ".glb"))
                throw new InvalidDataException(
                    $"Item '{item.id}' model must be a GLB.");
            if (usesModel && !File.Exists(path))
                ValidateDistributionCaches(item, folder, lookup);
        }
        if (item.UsesImageVisuals &&
            item.furniture?.turnable == true &&
            item.furniture.rotationSprites != null)
            for (int rotationIndex = 1; rotationIndex < 4; rotationIndex++)
            {
                string? directional =
                    item.furniture.rotationSprites.GetPath(rotationIndex);
                if (string.IsNullOrWhiteSpace(directional))
                    continue;
                string directionalPath = ResolveAsset(
                    folder,
                    directional!);
                if (!HasExtension(
                        directionalPath,
                        ".png",
                        ".jpg",
                        ".jpeg"))
                    throw new InvalidDataException(
                        $"Item '{item.id}' " +
                        $"{FurnitureRotationNames[rotationIndex]} rotation " +
                        "uses an unsupported image type.");
            }
    }

    private static void WarnCache(string message) => Plugin.Log.LogWarning(message);

    private void ValidateDistributionCaches(ItemDefinition item, string folder, PackArtLookup lookup)
    {
        string packId = CachePackId;
        if (string.IsNullOrWhiteSpace(packId) ||
            string.IsNullOrWhiteSpace(item.id))
            throw new InvalidDataException(
                "A cache-only GLB item requires valid pack and item IDs.");

        string mainCache = lookup.Find(folder, packId, item.id!, "", WarnCache);
        if (!File.Exists(mainCache))
            throw new InvalidDataException(
                $"Item '{item.id}' has no source GLB and its generated " +
                $"cache is missing: {mainCache}");

        if (!IsGeneratedPrefabPlacement(item) ||
            item.furniture?.turnable != true)
            return;

        for (int rotationIndex = 1; rotationIndex < 4; rotationIndex++)
        {
            string rotationName =
                FurnitureRotationNames[rotationIndex].ToLowerInvariant();
            string cache = lookup.Find(folder, packId, item.id!, "__furniture_" + rotationName, WarnCache);
            if (!File.Exists(cache))
                throw new InvalidDataException(
                    $"Cache-only turnable item '{item.id}' is missing its " +
                    $"{rotationName} cache: {cache}");
        }
    }

    private static void ValidateEnum<T>(string? value, string field)
        where T : struct
    {
        if (!Enum.TryParse(value, true, out T parsed) ||
            !Enum.IsDefined(typeof(T), parsed))
            throw new InvalidDataException(
                $"'{value}' is not a valid {field}.");
    }

    private void BrowseAsset(
        Predicate<string> predicate,
        Action<string> assign)
    {
        EndFilePickerModal();
        filePickerOpen = true;
        try
        {
            FilePickerUI.GetFileSelection(predicate, selected =>
            {
                EndFilePickerModal();
                if (selected == "Exit")
                    return;
                try
                {
                    string folder = GetPackFolder();
                    string relative = SharedArtApi.ImportImage(selected, folder);
                    assign(relative);
                    if (CurrentItem?.image == relative)
                        CurrentItem.artOriginalName = Path.GetFileNameWithoutExtension(selected);
                    RefreshPreview();
                    status = "Imported asset as " + relative;
                }
                catch (Exception exception)
                {
                    status = "Asset import failed: " + exception.Message;
                    Plugin.Log.LogError(
                        "Item editor asset import failed: " + exception);
                }
            });

            if (GenericListUI.Instance == null ||
                !GenericListUI.Instance.gameObject.activeInHierarchy)
                EndFilePickerModal();
        }
        catch
        {
            EndFilePickerModal();
            throw;
        }
    }

    private void BrowseModelAsset(Action<string> assign)
    {
        EndFilePickerModal();
        filePickerOpen = true;
        try
        {
            FilePickerUI.GetFileSelection(
                path => HasExtension(path, ".glb"),
                selected =>
                {
                    EndFilePickerModal();
                    if (selected == "Exit")
                        return;
                    try
                    {
                        string relative =
                            ItemPackLoader.ImportModelSource(selected);
                        assign(relative);
                        if (CurrentItem != null)
                            CurrentItem.artOriginalName = SharedArtLibrary.OriginalModelName(selected);
                        RefreshPreview();
                        status =
                            "Imported shared authoring model as " + relative;
                    }
                    catch (Exception exception)
                    {
                        status =
                            "Model import failed: " + exception.Message;
                        Plugin.Log.LogError(
                            "Item editor model import failed: " + exception);
                    }
                });

            if (GenericListUI.Instance == null ||
                !GenericListUI.Instance.gameObject.activeInHierarchy)
                EndFilePickerModal();
        }
        catch
        {
            EndFilePickerModal();
            throw;
        }
    }

    private void EndFilePickerModal()
    {
        filePickerOpen = false;
    }

    private void RefreshPreview()
    {
        ClearPreview();
        ItemDefinition? item = CurrentItem;
        if (item == null)
            return;
        PackArtLookup? lookup = null;

        try
        {
            if (item.useCloneVisuals)
            {
                Item? source = GetCloneTemplate(item);
                if (source == null)
                {
                    status = "Choose a valid clone to preview its visuals.";
                    return;
                }
                preview = source.Sprite;
                if (preview == null)
                {
                    status =
                        $"Base item '{source.name}' has no usable sprite.";
                    return;
                }
            }
            else if (!string.IsNullOrWhiteSpace(item.image))
            {
                preview = LoadPreviewSprite(
                    ResolveAsset(GetPackFolder(), item.image!));
            }
            else if (!string.IsNullOrWhiteSpace(item.model))
            {
                string packId = CachePackId;
                lookup = new PackArtLookup();
                string cache = lookup.Find(GetPackFolder(), packId, item.id ?? "", "", WarnCache);
                if (!File.Exists(cache))
                {
                    status = File.Exists(
                        ItemPackLoader.ResolveModelSourcePath(
                            GetPackFolder(),
                            item.model!,
                            requireExists: false))
                        ? "Render the GLB preview to create its distribution cache."
                        : "The source GLB and generated distribution cache are both missing.";
                    return;
                }
                preview = LoadPreviewSprite(cache);
            }
            else
                return;
            furnitureRotationPreviews[0] = preview;
            if (lookup != null)
                LoadDirectionalGlbCachePreviews(item, lookup);
            else
                LoadDirectionalImagePreviews(item);
            RefreshPlacementPreview();
            status = item.useCloneVisuals
                ? "Base-item visual preview loaded."
                : !string.IsNullOrWhiteSpace(item.model)
                    ? "Generated GLB distribution cache loaded."
                    : "Image preview loaded.";
        }
        catch (Exception exception)
        {
            status = "Preview unavailable: " + exception.Message;
        }
    }

    private async void GenerateGlbPreview()
    {
        ItemDefinition? item = CurrentItem;
        if (item == null || string.IsNullOrWhiteSpace(item.model))
        {
            status = "Choose a GLB model first.";
            return;
        }

        if (generatingPreview) return;
        if (invalidNumbers.Count != 0)
        {
            status = "Correct the numeric field before rendering: " + invalidNumbers.First();
            return;
        }
        int generation = ++previewGeneration;
        PackDocument? sourceDocument = document;
        string sourceJson;
        ItemDefinition snapshot;
        string packFolder;
        try
        {
            sourceJson = JsonConvert.SerializeObject(item);
            snapshot = PackJson.Read<ItemDefinition>(sourceJson)!;
            snapshot.icon?.Validate();
            snapshot.furniture?.glbRotations?.Validate();
            packFolder = GetPackFolder();
        }
        catch (Exception exception)
        {
            status = "Cannot prepare GLB preview: " + exception.Message;
            return;
        }
        string packId = document?.Pack.packId ?? "";
        string cachePackId = CachePackId;
        string? documentPath = document?.Path;
        var identity = new PreviewIdentity(sourceDocument, item, packId, documentPath, sourceJson, generation);
        bool IsCurrent() => open && identity.Matches(document, CurrentItem,
            document?.Pack.packId, document?.Path, JsonConvert.SerializeObject(item), previewGeneration);
        void CheckCurrent()
        {
            if (!IsCurrent()) throw new OperationCanceledException("Preview settings or selection changed. Render again when ready.");
        }
        generatingPreview = true;
        status = "Rendering GLB preview…";
        var renderedSprites = new List<Sprite>();
        var pendingCaches = new List<PendingGlb>();
        var lookup = new PackArtLookup();
        bool transferred = false;
        try
        {
            IconDefinition primarySettings =
                snapshot.icon ?? new IconDefinition();
            string modelPath = ItemPackLoader.ResolveModelSourcePath(
                packFolder,
                snapshot.model!);
            if (string.IsNullOrWhiteSpace(packId) ||
                string.IsNullOrWhiteSpace(snapshot.id))
                throw new InvalidDataException(
                    "Save valid pack and item IDs before rendering caches.");
            pendingCaches.Add(ItemPackLoader.CreatePendingGlb(
                packFolder, cachePackId, snapshot.id!, modelPath, primarySettings,
                "custom_item_editor_preview", lookup: lookup));
            Sprite rendered = await GlbThumbnailRenderer.RenderAsync(
                modelPath,
                primarySettings,
                "custom_item_editor_preview");
            renderedSprites.Add(rendered);
            CheckCurrent();
            if (IsGeneratedPrefabPlacement(snapshot) &&
                snapshot.furniture?.turnable == true)
            {
                FurnitureGlbRotationsDefinition rotations =
                    snapshot.furniture.glbRotations ??
                    new FurnitureGlbRotationsDefinition();
                for (int rotationIndex = 1; rotationIndex < 4; rotationIndex++)
                {
                    IconDefinition settings =
                        ItemPackLoader.CreateDirectionalIconSettings(
                            primarySettings,
                            rotations.GetYawOffset(rotationIndex));
                    string rotationName =
                        FurnitureRotationNames[rotationIndex]
                            .ToLowerInvariant();
                    pendingCaches.Add(ItemPackLoader.CreatePendingGlb(
                        packFolder, cachePackId, snapshot.id!, modelPath, settings,
                        "custom_item_editor_preview_" + rotationName,
                        "__furniture_" + rotationName, updatesMainSprite: false,
                        furnitureRotationIndex: rotationIndex, lookup: lookup));
                    Sprite directional =
                        await GlbThumbnailRenderer.RenderAsync(
                            modelPath,
                            settings,
                            "custom_item_editor_preview_" + rotationName);
                    renderedSprites.Add(directional);
                    CheckCurrent();
                }
            }
            CheckCurrent();
            // Publish only after every asynchronous render has completed for
            // the same immutable settings, item and pack identity.
            var source = pendingCaches[0].Source;
            if (source == null || !source.IsCurrent() || pendingCaches.Any(p => p.Source != source))
                throw new IOException("The source model changed during rendering. Render again.");
            var pngs = new List<byte[]>(renderedSprites.Count);
            for (int index = 0; index < renderedSprites.Count; index++)
                pngs.Add(ItemPackLoader.WriteCachedSprite(pendingCaches[index], renderedSprites[index]));
            try
            {
                SharedArtLibrary.Publish(snapshot.artOriginalName ?? SharedArtLibrary.OriginalModelName(modelPath),
                    Path.GetFileName(snapshot.model!), pngs, source.Hex);
            }
            catch (Exception error) { Plugin.Log.LogWarning("Rendered pack cache is ready, but shared art publishing failed: " + error.Message); }
            ClearPreview(invalidateRender: false);
            preview = rendered;
            for (int index = 0; index < renderedSprites.Count; index++)
            {
                Sprite directional = renderedSprites[index];
                furnitureRotationPreviews[index] = directional;
                previewObjects.Add(directional);
                previewObjects.Add(directional.texture);
            }
            transferred = true;
            RefreshPlacementPreview();
            status = renderedSprites.Count == 4
                ? "Rendered and cached Front, Right, Back, and Left GLB previews."
                : "GLB preview rendered and cached for distribution.";
        }
        catch (OperationCanceledException)
        {
            if (generation == previewGeneration && open)
                status = "Settings changed; discarded the old render. Render the preview again.";
        }
        catch (Exception exception)
        {
            if (IsCurrent()) status = "GLB preview failed: " + exception.Message;
            Plugin.Log.LogError(
                "Item editor GLB preview failed: " + exception);
        }
        finally
        {
            if (!transferred)
                foreach (Sprite rendered in renderedSprites)
                {
                    if (rendered == null) continue;
                    Texture2D texture = rendered.texture;
                    Destroy(rendered);
                    if (texture != null) Destroy(texture);
                }
            generatingPreview = false;
        }
    }

    private Sprite LoadPreviewSprite(string path)
    {
        Sprite sprite = ExternalSpriteLoader.Load(path, Path.GetFileName(path));
        previewObjects.Add(sprite);
        previewObjects.Add(sprite.texture);
        return sprite;
    }

    private void LoadDirectionalImagePreviews(ItemDefinition item)
    {
        if (!IsGeneratedPrefabPlacement(item) ||
            item.furniture?.turnable != true)
            return;
        FurnitureRotationSpritesDefinition? configured =
            item.furniture.rotationSprites;
        for (int rotationIndex = 1; rotationIndex < 4; rotationIndex++)
        {
            string? relative = configured?.GetPath(rotationIndex);
            furnitureRotationPreviews[rotationIndex] =
                string.IsNullOrWhiteSpace(relative)
                    ? preview
                    : LoadPreviewSprite(
                        ResolveAsset(GetPackFolder(), relative!));
        }
    }

    private void LoadDirectionalGlbCachePreviews(ItemDefinition item, PackArtLookup lookup)
    {
        if (!IsGeneratedPrefabPlacement(item) ||
            item.furniture?.turnable != true)
            return;
        string folder = GetPackFolder();
        string packId = CachePackId;
        for (int rotationIndex = 1; rotationIndex < 4; rotationIndex++)
        {
            string rotationName =
                FurnitureRotationNames[rotationIndex].ToLowerInvariant();
            string cache = lookup.Find(folder, packId, item.id ?? "", "__furniture_" + rotationName, WarnCache);
            furnitureRotationPreviews[rotationIndex] = File.Exists(cache)
                ? LoadPreviewSprite(cache)
                : preview;
        }
    }

    private void ClearPreview(bool invalidateRender = true)
    {
        if (invalidateRender) previewGeneration++;
        ClearPlacementPreview();
        preview = null;
        for (int index = 0;
             index < furnitureRotationPreviews.Length;
             index++)
            furnitureRotationPreviews[index] = null;
        foreach (UnityEngine.Object value in previewObjects)
            if (value != null)
                Destroy(value);
        previewObjects.Clear();
    }

    private void RefreshPlacementPreview()
    {
        ClearPlacementPreview();
        ItemDefinition? definition = CurrentItem;
        if (definition == null || preview == null)
            return;

        Item? clone = GetCloneTemplate(definition);
        bool clonedPrefab = definition.placement?.Equals(
            nameof(PlacementMode.ClonedPrefab),
            StringComparison.OrdinalIgnoreCase) == true;
        bool generatedPrefab = definition.placement?.Equals(
            nameof(PlacementMode.GeneratedPrefab),
            StringComparison.OrdinalIgnoreCase) == true;
        float placementScale = GetPlacementPreviewScale();
        ItemComponent_Pickupable? pickupable =
            clone?.GetItemComponent<ItemComponent_Pickupable>();

        if (clonedPrefab && pickupable != null)
        {
            placementPreview = pickupable.Sprite;
            placementPreviewNote =
                "ClonedPrefab uses the original prefab appearance.";
            return;
        }

        if (generatedPrefab)
        {
            Sprite generatedSource = preview;
            if (definition.furniture?.turnable == true &&
                furnitureRotationPreviews[furniturePreviewRotation] != null)
                generatedSource =
                    furnitureRotationPreviews[furniturePreviewRotation]!;
            placementPreview = CreatePlacementScalePreview(
                generatedSource,
                placementScale);
            placementPreviewNote =
                "GeneratedPrefab uses the full selected visual through " +
                "Silverpine's furniture placement system. " +
                $"View: {FurnitureRotationNames[furniturePreviewRotation]}; " +
                $"placement scale: {placementScale:0.###}×.";
            return;
        }

        if (definition.useCloneVisuals && Plugin.TryGetInheritedVisualSource(clone, out Item original))
            clone = original;
        if (definition.useCloneVisuals && clone != null && !CustomItemSafety.IsCustom(clone) &&
            SpinningItemManager.Instance != null &&
            SpinningItemManager.Instance.Has3DModel(clone))
        {
            Sprite native = SpinningItemManager.Instance.GetPreview(clone, fortyFiveView: true, orthographic: true);
            if (native != null) placementPreview = CreatePlacementScalePreview(native, placementScale);
            placementPreviewNote = "Inherited native 3D placement view; custom visual offset is relative to its pivot.";
            return;
        }

        if ((!definition.useCloneVisuals && !string.IsNullOrWhiteSpace(definition.model)) ||
            (definition.useCloneVisuals && clone != null && Plugin.GlbVisualSpriteKeys.Contains(clone.spriteName)))
        {
            placementPreview = CreatePlacementScalePreview(preview, placementScale);
            placementPreviewNote = "GLB art uses the same full-size placement visual with or without its source model.";
            return;
        }

        if (clone?.GetItemComponent<ItemComponent_Gold>() != null)
        {
            placementPreview = CreatePlacementScalePreview(
                preview,
                placementScale);
            placementPreviewNote =
                "Gold-component world items use the full selected visual. " +
                $"Placement scale: {placementScale:0.###}×.";
            return;
        }

        if (!preview.texture.isReadable)
        {
            placementPreview = CreatePlacementScalePreview(preview, placementScale);
            placementPreviewNote = "WorldItem keeps this non-readable texture at its original size.";
            return;
        }
        Texture2D placedTexture = FantResize.DownsampleImage(
            preview.texture,
            2.0,
            0.25f);
        placedTexture.filterMode = FilterMode.Point;
        Sprite placedSprite = Sprite.Create(
            placedTexture,
            new Rect(
                0,
                0,
                placedTexture.width,
                placedTexture.height),
            new Vector2(0.5f, 0.5f),
            32f / placementScale);
        placementPreviewObjects.Add(placedSprite);
        placementPreviewObjects.Add(placedTexture);
        placementPreview = placedSprite;
        placementPreviewNote =
            "WorldItem halves the source resolution when placed. " +
            $"Placement scale: {placementScale:0.###}×.";
    }

    private Sprite CreatePlacementScalePreview(Sprite source, float scale)
    {
        Rect rect = source.rect;
        Sprite scaled = Sprite.Create(
            source.texture,
            rect,
            new Vector2(
                source.pivot.x / rect.width,
                source.pivot.y / rect.height),
            source.pixelsPerUnit / scale);
        placementPreviewObjects.Add(scaled);
        return scaled;
    }

    private float GetPlacementPreviewScale()
    {
        ItemDefinition? definition = CurrentItem;
        if (definition == null ||
            definition.placement?.Equals(
                nameof(PlacementMode.ClonedPrefab),
                StringComparison.OrdinalIgnoreCase) == true ||
            float.IsNaN(definition.placementScale) ||
            float.IsInfinity(definition.placementScale))
            return 1f;
        return Mathf.Clamp(definition.placementScale, 0.1f, 10f);
    }

    private void ClearPlacementPreview()
    {
        placementPreview = null;
        placementPreviewNote = "";
        foreach (UnityEngine.Object value in placementPreviewObjects)
            if (value != null)
                Destroy(value);
        placementPreviewObjects.Clear();
    }

    private string CachePackId => document?.Workspace.CacheId(document.Pack.packId ?? "") ?? "";

    private string GetPackFolder()
    {
        if (document == null)
            throw new InvalidOperationException("No pack is selected.");
        return document.Workspace.GetFolder(Plugin.DefinitionDirectory, document.Pack.packId ?? "");
    }

    private static string ResolveAsset(
        string folder,
        string relative,
        bool requireExists = true) => AssetFiles.Resolve(folder, relative, requireExists);

    private static bool HasExtension(
        string path,
        params string[] extensions) =>
        extensions.Any(extension =>
            path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private void Close()
    {
        CancelOffsetDrag();
        if (documents.Any(p => p.HasUnsavedChanges)) { closeConfirmation = true; return; }
        CloseImmediately();
    }

    private bool HandleEscapeRequest()
    {
        if (filePickerOpen)
        {
            if (GenericListUI.Instance != null) GenericListUI.Instance.Close();
            EndFilePickerModal();
        }
        else if (draggedItem != null) CancelOffsetDrag();
        else if (artDeleteConfirmation != null) artDeleteConfirmation = null;
        else if (closeConfirmation) closeConfirmation = false;
        else if (assetLibraryOpen) CloseArtLibrary();
        else Close();
        return true;
    }

    protected override void OnFrameworkSessionClosed()
    {
        open = false;
        StopAllCoroutines();
        CloseArtLibrary();
        indexingArt = false;
        CancelOffsetDrag();
        if (filePickerOpen && GenericListUI.Instance != null) GenericListUI.Instance.Close();
        EndFilePickerModal();
        ClearPreview();
        base.OnFrameworkSessionClosed();
    }

    private void CloseImmediately()
    {
        CancelOffsetDrag();
        closeConfirmation = false;
        CloseArtLibrary();
        StopAllCoroutines();
        indexingArt = false;
        EndFilePickerModal();
        open = false;
        ClearPreview();
        numbers = new EditorNumbers();
        templates.Invalidate();
        document = null;
        documents.Clear();
        gameObject.SetActive(false);
        ReleaseSession();
    }
}
