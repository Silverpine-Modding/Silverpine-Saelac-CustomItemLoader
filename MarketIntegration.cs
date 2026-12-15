#nullable enable

using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace SilverpineMods.CustomItemLoader;

/// <summary>
/// Reconciles custom market choices after Silverpine creates or restores the
/// save-specific market list. Running after Market.Start also makes changed
/// pack settings apply to existing saves.
/// </summary>
[HarmonyPatch(typeof(Market), "Start")]
internal static class CustomItemMarketStartPatch
{
    [HarmonyPostfix]
    private static void Postfix(Market __instance)
    {
        if (__instance.marketItems == null)
            return;

        IReadOnlyList<CustomItemInfo> customItems =
            CustomItemApi.GetRegisteredItems();
        CustomMarketStockRecovery.ReturnExcludedStock(__instance, warnIfFull: true);
        var omitted = CustomMarketStockRecovery.ExcludedNames(customItems);
        int excluded = __instance.marketItems.RemoveAll(entry => entry != null && omitted.Contains(entry.itemName));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MarketItem entry in __instance.marketItems)
            if (entry != null) existing.Add(entry.itemName);
        int included = 0;
        foreach (CustomItemInfo customItem in customItems)
        {
            if (omitted.Contains(customItem.DisplayName) || !existing.Add(customItem.DisplayName))
                continue;

            Item item = customItem.Template;
            __instance.marketItems.Add(new MarketItem(
                item.name,
                item.value * 0.25f,
                item.value * 2f,
                item.value * 0.5f));
            included++;
        }

        if (included > 0 || excluded > 0)
            Plugin.Log.LogInfo(
                $"Reconciled custom market entries: added {included}, " +
                $"removed {excluded}.");
    }

    private static bool IsAutomaticallyIncluded(Item item) =>
        item.spriteName.ContainsAnyWordIgnoreCase("herb", "ore") ||
        item.name == "Turnip";

    internal static bool ShouldInclude(CustomItemInfo item) => item.MarketBehavior switch
    {
        CustomItemMarketBehavior.Include => true,
        CustomItemMarketBehavior.Exclude => false,
        _ => IsAutomaticallyIncluded(item.Template)
    };

}

[HarmonyPatch(typeof(Market), "SellStock")]
internal static class CustomMarketStockRecovery
{
    private static readonly FieldInfo Stock = AccessTools.Field(typeof(Market), "marketInventory");
    private static readonly FieldInfo Crate = AccessTools.Field(typeof(Market), "worldInventory");
    private static IReadOnlyList<CustomItemInfo>? indexedItems;
    private static readonly HashSet<string> omitted = new(StringComparer.OrdinalIgnoreCase);

    internal static HashSet<string> ExcludedNames(IReadOnlyList<CustomItemInfo> items)
    {
        if (ReferenceEquals(items, indexedItems)) return omitted;
        omitted.Clear();
        foreach (CustomItemInfo item in items)
            if (!CustomItemMarketStartPatch.ShouldInclude(item)) omitted.Add(item.DisplayName);
        indexedItems = items;
        return omitted;
    }

    private static void Prefix(Market __instance) => ReturnExcludedStock(__instance, warnIfFull: false);

    internal static void ReturnExcludedStock(Market market, bool warnIfFull)
    {
        var excluded = ExcludedNames(CustomItemApi.GetRegisteredItems());
        if (excluded.Count == 0) return;
        if (Stock.GetValue(market) is not Inventory source ||
            Crate.GetValue(market) is not WorldInventory world || world.inventory == null) return;
        int remaining = MarketStockRecovery.ReturnToCrate(source, world.inventory, excluded);
        if (remaining > 0 && warnIfFull)
            Plugin.Log.LogWarning($"{remaining} excluded custom market item(s) are waiting for room in the market crate. They are preserved and will be returned on the next sale check with available space.");
    }
}
