using Mono.Cecil;
using Newtonsoft.Json;
using Silverpine.ModdingTools;
using SilverpineMods.CustomItemLoader;

internal static class AuditChecks
{
    internal static void Files(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "audit")).FullName;
        var queue = new DeferredPacks();
        queue.Add("mod.b", "old");
        queue.Add("mod.a", "old");
        queue.Add(" MOD.A ", "old");
        queue.Add("mod.a", "another");
        queue.Relocate("old", "renamed");
        check(queue.Take("Mod.A").SequenceEqual(new[] { "another", "renamed" }) &&
            queue.Take("mod.a").Length == 0 && queue.Take("mod.b").SequenceEqual(new[] { "renamed" }),
            "late slots retry independently, once per document, after a rename");
        string a = Path.Combine(folder, "a.json"), z = Path.Combine(folder, "z.JSON");
        File.WriteAllText(z, "{}");
        File.WriteAllText(a, "{}");
        File.WriteAllText(a + ".bak", "{}");
        check(PackFileStore.FindPacks(folder, _ => { }).SequenceEqual(new[] { a, z }),
            "editor and loader share deterministic JSON discovery, excluding backups");

        string model = Path.Combine(folder, "test.glb");
        File.WriteAllText(model, "abc");
        var batch = new ModelHashes();
        var hash = batch.Get(model);
        check(hash.Base64 == "ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=" &&
            hash.Hex == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" &&
            Enumerable.Range(0, 4).All(_ => ReferenceEquals(hash, batch.Get(model))),
            "one model digest serves four views with unchanged CIL and ModTools encodings");
        File.WriteAllText(model, "different model");
        check(!hash.IsCurrent() && batch.Get(model).Base64 != hash.Base64,
            "a changed model invalidates the pending preview digest");
        string source = Path.Combine(folder, "a.png"), dest = Path.Combine(folder, "b.png");
        string key = Path.ChangeExtension(dest, ".key");
        File.WriteAllText(source, "a");
        File.WriteAllText(Path.ChangeExtension(source, ".key"), "render");
        File.WriteAllText(key, "other");
        bool refused = false;
        try { AssetFiles.CopyCache(source, dest); } catch (IOException) { refused = true; }
        check(refused && !File.Exists(dest) && File.ReadAllText(key) == "other",
            "a conflicting orphan key cannot acquire an unrelated image");
        File.WriteAllText(key, "render");
        AssetFiles.CopyCache(source, dest);
        check(File.ReadAllText(dest) == "a", "interrupted key-first cache copy can finish");
        string imageOnly = Path.Combine(folder, "image-only.png");
        File.Copy(source, imageOnly);
        AssetFiles.CopyCache(source, imageOnly);
        check(File.ReadAllText(Path.ChangeExtension(imageOnly, ".key")) == "render",
            "interrupted image-first cache copy can finish");

        string map = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, ".cache")).FullName, "pack-identities.map");
        File.WriteAllText(map, JsonConvert.SerializeObject(Enumerable.Range(0, 4000)
            .ToDictionary(i => "id" + i, i => "id" + (i + 1))));
        check(PackCacheIdentity.Resolve(folder, "ID0") == "id4000", "long cache alias chains resolve without recursion");
        foreach (var text in new[] { "{'a':'b','a':'c'}", "{'a':'b','A':'c'}", "{'a':42}", "{'a':'b','b':'A'}" })
        {
            File.WriteAllText(map, text);
            bool invalid = false;
            try { PackCacheIdentity.Resolve(folder, "a"); } catch (InvalidDataException) { invalid = true; }
            check(invalid, "ambiguous, non-string or cyclic alias refused: " + text);
        }
    }

    internal static void Equipment(Action<bool, string> check)
    {
        var previousItems = ItemLibrary.Items;
        var first = new Item { name = "Original" };
        ItemLibrary.Items = new() { null!, first, new Item { name = "ORIGINAL" } };
        var catalog = new ItemCatalog();
        check(catalog.Find("original") == first && catalog.Find("pending") == null,
            "catalog skips null templates and preserves first-match lookup");
        var pending = new Item { name = "pending" };
        ItemLibrary.Items.Add(pending);
        check(catalog.Find("PENDING") == pending, "late template additions are visible within the same pack scan");
        ItemLibrary.Items = previousItems;
        check(catalog.Find("pending") == null, "replacing the library invalidates the catalog");
        var baseSlots = CustomEquipmentSlotRegistry.GetSlots();
        var slot = CustomEquipmentSlotRegistry.RegisterSlot("audit.slot", "Extra", 1040);
        var updatedSlots = CustomEquipmentSlotRegistry.GetSlots();
        check(baseSlots.Count == 8 && updatedSlots.Count == 9 && ReferenceEquals(updatedSlots, CustomEquipmentSlotRegistry.GetSlots()) &&
            CustomEquipmentSlotRegistry.TryGetSlot(" Audit.Slot ", out var lookup) && ReferenceEquals(lookup, slot),
            "late registration replaces only the current read-only slot snapshot");
        var original = Player.Instance;
        ModSaveData.Definition.Reset();
        Player.Instance = new Player();
        var slots = Player.Instance.equippedItems;
        var native = new Item { spriteName = "other:hat", Slot = EquipmentSlotType.NotEquipable };
        slots[EquipmentSlotType.Head] = native;
        var left = new Item { spriteName = "custom:a:left", Slot = EquipmentSlotType.Neck };
        var right = new Item { spriteName = "custom:a:right", Slot = EquipmentSlotType.Ring };
        slots[EquipmentSlotType.Ring] = left;
        slots[EquipmentSlotType.Neck] = right;
        ModSaveData.NotifyLoaded(); ActionQueue.Instance.Flush();
        check(slots.Count == 3 && slots[EquipmentSlotType.Head] == native &&
            slots[EquipmentSlotType.Ring] == right && slots[EquipmentSlotType.Neck] == left,
            "custom slots can swap without moving or unequipping another mod's item");
        bool refused = false;
        try { ModSaveData.Definition.Restore("[{ 'SpriteKey':'custom:a:test', 'Armor':[{'Values':{'Normal':2}}] }]"); }
        catch (InvalidDataException) { refused = true; }
        check(refused, "incomplete saved armor cannot reach native damage-type indexing");
        ModSaveData.Definition.Restore("[{ 'SpriteKey':'custom:a:missing', 'Slot':2 }]");
        slots[EquipmentSlotType.Chest] = null!;
        ModSaveData.NotifyLoaded(); ActionQueue.Instance.Flush();
        check(!slots.ContainsKey(EquipmentSlotType.Chest) && slots[EquipmentSlotType.Head] == native,
            "missing saved custom items cannot leave a null occupant blocking the next equip");

        var old = CustomAttributeModifierApi.GetExtensionFields();
        CustomAttributeModifierApi.RegisterExtensionField("audit.rate", "Test rate", "", -10, 10);
        var fields = CustomAttributeModifierApi.GetExtensionFields();
        check(fields.Count == old.Count + 1 && ReferenceEquals(fields, CustomAttributeModifierApi.GetExtensionFields()),
            "modifier registration invalidates the catalog once and preserves older snapshots");
        var definition = JsonConvert.DeserializeObject<AttributeModifiersDefinition>("{'Audit.RATE':2}")!;
        definition.Validate();
        var duplicates = JsonConvert.DeserializeObject<AttributeModifiersDefinition>("{'audit.rate':1,'Audit.RATE':2}")!;
        refused = false;
        try { duplicates.Validate(); } catch (InvalidDataException) { refused = true; }
        check(refused && duplicates.extensionValues?.Count == 2, "case collisions are isolated to the bad item without discarding its original fields");
        var clone = definition.Copy();
        definition.SetExtensionValue("audit.rate", 3);
        check(definition.extensionValues!.Count == 1 && clone.GetExtensionValue("AUDIT.RATE") == 2 &&
            definition.GetExtensionValue("AUDIT.RATE") == 3, "mixed-case add-on IDs stay unique and frozen snapshots remain independent");
        right.Components.Add(new ItemComponent_Clothing { item = right });
        Plugin.AttributeModifiers[right.spriteName] = definition;
        right.OnEquipped();
        definition.SetExtensionValue("audit.rate", 4);
        check(CustomAttributeModifierApi.GetEquippedModifierTotal("Audit.Rate") == 3 &&
            CustomAttributeModifierApi.GetEquippedModifierTotal("missing") == 0,
            "equipped extension totals use the captured value, not later pack edits");
        right.OnUnequipped();
        Plugin.AttributeModifiers.Remove(right.spriteName);
        ModSaveData.Definition.Reset();
        Player.Instance = original;
    }

    internal static void Markets(Action<bool, string> check)
    {
        var market = new Market();
        var native = new MarketItem("Turnip", 1, 4, 2);
        var included = new MarketItem("Kept", 2, 8, 4);
        market.marketItems.AddRange(new[] { native, included, new MarketItem("Excluded", 1, 4, 2) });
        market.Stock.items.Add(new Item { name = "Excluded" });
        var items = CustomItemApi.TestItems;
        items.Clear();
        items.Add(new() { Template = new Item { name = "Excluded" }, MarketBehavior = CustomItemMarketBehavior.Exclude });
        items.Add(new() { Template = new Item { name = "Kept" }, MarketBehavior = CustomItemMarketBehavior.Include });
        items.Add(new() { Template = new Item { name = "New", value = 12 }, MarketBehavior = CustomItemMarketBehavior.Include });
        var reconcile = HarmonyLib.AccessTools.Method(typeof(CustomItemMarketStartPatch), "Postfix");
        reconcile.Invoke(null, new object[] { market });
        reconcile.Invoke(null, new object[] { market });
        check(market.marketItems.Count == 3 && market.marketItems[0] == native && market.marketItems[1] == included &&
            market.marketItems[2].itemName == "New" && market.marketItems[2].maxPrice == 24,
            "market reconciliation is idempotent and preserves existing listings and saved prices");
        check(market.Crate.items.Single().name == "Excluded" && market.Stock.items.Count == 0,
            "reconciliation returns excluded goods before removing the listing");
        var current = items.ToArray();
        var exclusions = CustomMarketStockRecovery.ExcludedNames(current);
        check(exclusions.SetEquals(new[] { "Excluded" }) &&
            ReferenceEquals(exclusions, CustomMarketStockRecovery.ExcludedNames(current)),
            "sale checks reuse exclusions for an unchanged registry");
        items.Add(new() { Template = new Item { name = "Late" }, MarketBehavior = CustomItemMarketBehavior.Exclude });
        check(CustomMarketStockRecovery.ExcludedNames(items.ToArray()).Contains("Late"),
            "late additions invalidate the market exclusion cache");
        items.Clear();
    }

    internal static void Hooks(AssemblyDefinition game, AssemblyDefinition plugin, Action<bool, string> check)
    {
        int count = 0;
        foreach (var patch in plugin.MainModule.Types)
        foreach (var attribute in patch.CustomAttributes.Where(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch"))
        {
            string type = ((TypeReference)attribute.ConstructorArguments[0].Value).FullName;
            string name = (string)attribute.ConstructorArguments[1].Value;
            var target = game.MainModule.GetType(type).Methods.Single(m => m.Name == name);
            var hooks = patch.Methods.Where(m => m.Name is "Prefix" or "Postfix" or "Finalizer").ToList();
            check(hooks.Count != 0 && hooks.All(m => m.IsStatic && m.Parameters.All(p =>
            {
                string actual = p.ParameterType is ByReferenceType byRef ? byRef.ElementType.FullName : p.ParameterType.FullName;
                string expected = p.Name switch
                {
                    "__instance" => type,
                    "__result" => target.ReturnType.FullName,
                    "__exception" => "System.Exception",
                    _ => target.Parameters.Single(t => t.Name == p.Name).ParameterType.FullName
                };
                return actual == expected;
            })), "installed game matches " + patch.Name + " target and injected parameters");
            count++;
        }
        check(count >= 23, "checked all " + count + " declared Harmony patch classes");
    }
}
