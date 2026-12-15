#nullable enable
using HarmonyLib;

namespace SilverpineMods.CustomItemLoader;

internal static class BasicAttributeModifierRuntime
{
    internal static void Apply(Item item, int direction)
    {
        Player? player = Player.Instance;
        if (player == null ||
            string.IsNullOrWhiteSpace(item.spriteName) ||
            EquippedItemState.Get(item) is not { } snapshot)
            return;

        AttributeModifiersDefinition values = snapshot.Basic;
        if (values.maxHealth != 0) player.damagable.MaxHP += direction * values.maxHealth;
        if (values.maxEnergy != 0) player.energy.ChangeMax(direction * values.maxEnergy);
        if (values.normalArmor != 0) player.damagable.armorValues[DamageType.Normal] += direction * values.normalArmor;
        if (values.fireArmor != 0) player.damagable.armorValues[DamageType.Fire] += direction * values.fireArmor;
        if (values.frostArmor != 0) player.damagable.armorValues[DamageType.Frost] += direction * values.frostArmor;
        if (values.carryCapacity == 0) return;
        player.worldInventory.inventory.maxBulk += direction * values.carryCapacity;
        player.worldInventory.inventory.UpdateEncumbered();
        if (InventoryUI.Instance != null) InventoryUI.Instance.UpdateBulkBar();
    }
}

[HarmonyPatch(typeof(Item), nameof(Item.OnEquipped))]
internal static class CustomItemAttributeEquippedPatch
{
    private static void Prefix(Item __instance) => EquippedItemState.BeginEquip(__instance);
    private static void Postfix(Item __instance) => BasicAttributeModifierRuntime.Apply(__instance, 1);
}

[HarmonyPatch(typeof(Item), nameof(Item.OnUnequipped))]
internal static class CustomItemAttributeUnequippedPatch
{
    private static void Postfix(Item __instance)
    {
        BasicAttributeModifierRuntime.Apply(__instance, -1);
        EquippedItemState.EndUnequip(__instance);
    }
}
