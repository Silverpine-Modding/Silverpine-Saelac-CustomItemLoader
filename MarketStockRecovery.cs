using System.Collections.Generic;

namespace SilverpineMods.CustomItemLoader;

internal static class MarketStockRecovery
{
    internal static int ReturnToCrate(Inventory source, Inventory crate, ISet<string> excluded, bool countRemaining = true)
    {
        // Native transfers check capacity and retain items that cannot move.
        // Never drop or destroy unsold stock just because its listing is gone.
        if (source.GetItemCount() == 0) return 0;
        source.MoveAllItemsTo(crate, item => item != null && excluded.Contains(item.name));
        if (!countRemaining || source.GetItemCount() == 0) return 0;
        return source.GetItemsWithPredicate(item => item != null && excluded.Contains(item.name)).Count;
    }
}
