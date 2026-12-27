using Mono.Cecil;
using Newtonsoft.Json;
using Silverpine.ModdingTools;
using SilverpineMods.CustomItemLoader;

internal static class AuditChecks
{
    internal static void BenchmarkLegacyLookup(string root, Action<bool, string> check)
    {
        // Synthetic, unambiguous legacy names. No game saves or user packs.
        var folder = Directory.CreateDirectory(Path.Combine(root, "lookup-benchmark")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(folder, ".cache")).FullName;
        string json = Path.Combine(folder, "items.json");
        string[] items = Enumerable.Range(0, 100).Select(i => "chair" + i).ToArray();
        string[] views = { "", "__furniture_right", "__furniture_back", "__furniture_left" };
        File.WriteAllText(json, JsonConvert.SerializeObject(new { packId = "demo",
            items = items.Select(id => new { id, model = "demo.glb", furniture = new { turnable = true } }) }));
        foreach (string item in items)
        foreach (string view in views)
            File.WriteAllText(Path.Combine(cache, "demo__" + item + view + ".png"), "test");

        // Reference query mirrors the old per-PNG ownership scan on this
        // fixture (all characters legal, one JSON document, no aliases).
        string Scan(string item, string view)
        {
            string current = AssetFiles.CachePath(folder, "demo", item, view);
            string name = "demo__" + item + view;
            string legacy = Path.Combine(cache, name + ".png");
            if (File.Exists(current) || !File.Exists(legacy)) return current;
            foreach (string path in Directory.GetFiles(folder, "*.json"))
            {
                var pack = JsonConvert.DeserializeObject<ItemPackDefinition>(File.ReadAllText(path))!;
                string owner = PackCacheIdentity.Resolve(folder, pack.packId!);
                foreach (var row in pack.items!)
                foreach (var suffix in views)
                    if (string.Equals(name, owner + "__" + row!.id + suffix, StringComparison.OrdinalIgnoreCase) &&
                        AssetFiles.ResolvedCachePath(folder, owner, row.id!, suffix) != current) return current;
            }
            return legacy;
        }

        string[] Measure(string label, Func<string,string,string> find)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var results = (from item in items from view in views select find(item, view)).ToArray();
            clock.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Console.WriteLine($"BENCH {label}: {results.Length} paths, {clock.Elapsed.TotalMilliseconds:F1} ms, {allocated:N0} allocated bytes");
            return results;
        }
        string Indexed(PackArtLookup batch, string item, string view) =>
            batch.Find(folder, "demo", item, view, message => throw new Exception(message));
        Scan(items[0], views[0]);
        Indexed(new PackArtLookup(), items[0], views[0]);
        var reference = Measure("per-view scan", Scan);
        var lookup = new PackArtLookup();
        var actual = Measure("batch index", (item, view) => Indexed(lookup, item, view));
        check(reference.SequenceEqual(actual) && actual.All(File.Exists), "all benchmark paths match the reference ownership scan");
    }

    internal static void Files(string root, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "audit")).FullName;
        const string mixed = """{"packId":"Mixed","items":[{"id":"one","value":2},{"id":"bad","value":"oops"},{"id":"three","value":3}]}""";
        var warnings = new List<string>();
        var recovered = PackJson.ReadForRegistration(mixed, warnings.Add);
        check(recovered?.items?.Count == 2 && recovered.items[1]?.id == "three" &&
            warnings.Count == 1 && warnings[0].Contains("[1] 'bad'"), "one bad row does not discard valid siblings");
        bool strict = false;
        try { PackJson.Read<ItemPackDefinition>(mixed); } catch (JsonException) { strict = true; }
        check(strict, "editor does not open and overwrite partially recovered packs");
        var metadata = PackJson.Read<ItemPackDefinition>("{'stamp':'2025-01-01T02:03:04+08:00','$id':'client'}");
        check(metadata?.extensionData?["stamp"].Type == Newtonsoft.Json.Linq.JTokenType.String &&
            (string?)metadata.extensionData["$id"] == "client", "date-like and metadata extension fields survive editing");

        string legacyFolder = Directory.CreateDirectory(Path.Combine(folder, "legacy")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(legacyFolder, ".cache")).FullName;
        string legacy = Path.Combine(cache, "p__chair__furniture_right.png");
        string document = Path.Combine(legacyFolder, "pack.json");
        File.WriteAllText(legacy, "image");
        File.WriteAllText(document, "{'packId':'p','items':[{'id':'chair','model':'one.glb','furniture':{'turnable':true}}]}");
        var lookup = new PackArtLookup();
        string Find(PackArtLookup batch) => batch.Find(legacyFolder, "p", "chair", "__furniture_right", warnings.Add);
        check(Find(lookup) == legacy, "unambiguous legacy view resolves");
        File.WriteAllText(document, "{'packId':'p','items':[{'id':'chair__furniture_right','model':'two.glb'}]}");
        check(Find(lookup) == legacy && Find(new PackArtLookup()) != legacy, "legacy claims are reused within one scan and refreshed on the next");
        string modern = AssetFiles.CachePath(legacyFolder, "p", "chair", "__furniture_right");
        File.WriteAllText(modern, "new");
        check(Find(lookup) == modern, "a newly generated v2 view wins over the legacy index");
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
        check(PackFileStore.FindPacks(folder, _ => { }).SequenceEqual(new[] { a, document, z }),
            "editor and loader share deterministic JSON discovery, excluding backups");

        string model = Path.Combine(folder, "test.glb");
        File.WriteAllText(model, "abc");
        check(AssetFiles.Resolve(folder, "./test.glb") == model &&
            AssetFiles.Resolve(folder, "missing.glb", false) == Path.Combine(folder, "missing.glb"),
            "the common asset resolver supports relative references and absent cache-only models");
        foreach (string invalidPath in new[] { "../elsewhere.png", model, "file.png:stream", "" })
        {
            bool blocked = false;
            try { AssetFiles.Resolve(folder, invalidPath, false); } catch (InvalidDataException) { blocked = true; }
            check(blocked, "invalid asset path refused: " + Path.GetFileName(invalidPath));
        }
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
        var draft = new EditorNumbers();
        var edited = new ItemDefinition { id = "boots" };
        var drafts = new Dictionary<ItemDefinition, EditorNumbers> { [edited] = draft, [new()] = new() };
        draft.Text["item.value"] = "-";
        draft.Text["light.radius"] = "1e";
        draft.Invalid.UnionWith(draft.Text.Keys);
        draft.Forget("light.");
        check(draft.Text.Count == 1 && draft.Text["item.value"] == "-" &&
            EditorNumbers.ErrorIn(drafts) == "'boots': item.value", "invalid inputs on another item still block saving after a light toggle");
        drafts.Remove(edited);
        check(EditorNumbers.ErrorIn(drafts) == null, "removing a draft with invalid inputs unblocks the pack");
        check(VisualRules.FurnitureView(true, -1) == 3 && VisualRules.FurnitureView(true, -6) == 2 &&
            VisualRules.FurnitureView(true, 5) == 1 && VisualRules.FurnitureView(false, 3) == 0,
            "generated cursor uses native rotation wrapping and fixed furniture always shows front");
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
        refused = false;
        try { CustomAttributeModifierApi.RegisterExtensionField("MAXHEALTH", "Collision", "", -1, 1); }
        catch (ArgumentException) { refused = true; }
        check(refused && ReferenceEquals(old, CustomAttributeModifierApi.GetExtensionFields()),
            "add-ons cannot overwrite built-in attribute keys with different casing");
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
        var included = new MarketItem("KEPT", 2, 8, 4);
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
        check(included.itemName == "Kept" && included.maxPrice == 8, "market crate accepts the current spelling without changing valid prices");
        items.Add(new() { Template = new Item { name = "Free" }, MarketBehavior = CustomItemMarketBehavior.Include });
        reconcile.Invoke(null, new object[] { market });
        var free = market.marketItems.Single(m => m.itemName == "Free");
        check(free.maxPrice == 1 && free.price == 1, "zero-value listings use the game's one-gold sale floor");
        free.maxPrice = free.price = 0;
        reconcile.Invoke(null, new object[] { market });
        check(float.IsFinite(free.price / free.maxPrice), "an existing zero-price listing has a finite sale chance");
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
        check(count >= 28, "checked all " + count + " declared Harmony patch classes");
    }
}
