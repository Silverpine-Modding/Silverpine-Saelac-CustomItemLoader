#nullable enable
using System.IO;
namespace SilverpineMods.CustomItemLoader;
/// <summary>CIL-specific rendered-model cache migration for add-ons; not the shared art library.</summary>
public static class GlbCacheApi
{
    /// <summary>Reads both legacy and current CIL cache names without changing the cache.</summary>
    public static string GetReadableGlbCachePath(string folder, string packId, string itemId, string suffix) =>
        ItemPackLoader.FindReadableGlbCachePath(folder, packId, itemId, suffix);

    /// <summary>Preserves an old stage cache under a new immutable identity; leaves originals intact.</summary>
    public static void CopyGlbCache(string folder, string packId, string itemId, string oldSuffix, string newSuffix)
    {
        string source = GetReadableGlbCachePath(folder, packId, itemId, oldSuffix);
        if (!File.Exists(source)) return;
        CustomItemApi.ValidateGlbCacheIdentity(folder, packId, itemId);
        string destination = ItemPackLoader.GetGlbCachePath(
            Path.GetFullPath(folder), packId.Trim(), itemId.Trim(), newSuffix ?? "");
        AssetFiles.CopyCache(source, destination);
    }
}
