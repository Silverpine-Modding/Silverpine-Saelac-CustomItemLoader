#nullable enable

using GLTFast;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace SilverpineMods.CustomItemLoader;

internal static class CustomGlbInventorySpin
{
    private static readonly Dictionary<string, CustomGlbSpinDefinition>
        Definitions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly MethodInfo NativeCleanUp =
        AccessTools.Method(typeof(SpinningItemManager), "CleanUp");

    private static CustomGlbSpinDisplay? activeDisplay;

    internal static void Register(
        string spriteKey,
        string modelPath,
        IconDefinition settings)
    {
        Definitions[spriteKey] =
            new CustomGlbSpinDefinition(modelPath, settings);
    }

    internal static bool HasModel(Item? item) =>
        item != null &&
        !string.IsNullOrWhiteSpace(item.spriteName) &&
        Definitions.TryGetValue(item.spriteName, out var definition) && !definition.Failed;

    internal static void RelocateModels(string oldFolder, string newFolder)
    {
        string prefix = oldFolder + Path.DirectorySeparatorChar;
        foreach (var definition in Definitions.Values)
            if (definition.ModelPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                definition.ModelPath = Path.Combine(newFolder, definition.ModelPath.Substring(prefix.Length));
    }

    internal static bool TryGetRenderTexture(
        SpinningItemManager manager,
        Item item,
        Vector2Int resolution,
        bool allowCached,
        out RenderTexture renderTexture)
    {
        renderTexture = null!;
        var source = new InventoryPreviewSource(item);
        CustomGlbSpinDefinition? definition = null;
        if (source.Key.Length != 0 &&
            !Definitions.TryGetValue(source.Key, out definition) &&
            !Plugin.CustomSprites.ContainsKey(source.Key))
        {
            Stop();
            return false;
        }

        if (allowCached &&
            activeDisplay != null &&
            activeDisplay.Matches(source, resolution))
        {
            renderTexture = activeDisplay.RenderTexture;
            return true;
        }

        Stop();
        try
        {
            // The native SpinCoroutine retains both its target argument and
            // SpinningItemManager.spinningItemGameObject. Stop it before
            // CleanUp destroys those objects or its next frame dereferences
            // Unity's destroyed-object null.
            manager.StopAllCoroutines();
            NativeCleanUp.Invoke(manager, null);
        }
        catch (Exception exception)
        {
            Plugin.Log.LogWarning(
                "Could not clear Silverpine's previous spinning item: " +
                exception.GetBaseException().Message);
        }

        try
        {
            activeDisplay = manager.gameObject.AddComponent<CustomGlbSpinDisplay>();
            renderTexture = activeDisplay.Configure(source, definition, resolution);
        }
        catch (Exception error)
        {
            Stop();
            Plugin.Log.LogWarning("Could not prepare the custom inventory display: " + error.Message);
            // Native mesh lookup cannot resolve a custom or empty key.
            renderTexture = null!;
        }
        return true;
    }

    internal static void Stop()
    {
        if (activeDisplay == null)
            return;
        UnityEngine.Object.DestroyImmediate(activeDisplay);
        activeDisplay = null;
    }

    internal static void NotifyDestroyed(CustomGlbSpinDisplay display)
    {
        if (ReferenceEquals(activeDisplay, display))
            activeDisplay = null;
    }
}

internal sealed class CustomGlbSpinDefinition
{
    internal CustomGlbSpinDefinition(
        string modelPath,
        IconDefinition settings)
    {
        ModelPath = modelPath;
        Settings = settings;
    }

    internal string ModelPath { get; set; }
    internal bool Failed { get; set; }
    internal IconDefinition Settings { get; }
}

internal sealed class CustomGlbSpinDisplay : MonoBehaviour
{
    private const int PreviewLayer = 31;
    private const int PreviewLayerMask = 1 << PreviewLayer;
    private static readonly Vector3 Stage = new(425f, 425f, 425f);

    private readonly List<UnityEngine.Object> temporary = new();
    private InventoryPreviewSource source;
    private Vector2Int resolution;
    private RenderTexture? renderTexture;
    private Camera? renderCamera;
    private GameObject? spinRoot;
    private GltfImport? import;
    private int generation;
    private bool ready;
    private float lastRender;
    private Sprite? displayedSprite;

    internal RenderTexture RenderTexture => renderTexture!;

    internal RenderTexture Configure(
        InventoryPreviewSource source,
        CustomGlbSpinDefinition? definition,
        Vector2Int requestedResolution)
    {
        this.source = source;
        resolution = new Vector2Int(
            Mathf.Clamp(requestedResolution.x, 32, 1024),
            Mathf.Clamp(requestedResolution.y, 32, 1024));

        renderTexture = new RenderTexture(
            resolution.x,
            resolution.y,
            24,
            RenderTextureFormat.ARGB32)
        {
            filterMode = FilterMode.Point,
            name = "CustomItemInventorySpin_" + source.Key
        };
        if (!renderTexture.Create())
            throw new InvalidOperationException("Could not allocate the custom inventory render target.");
        // InventoryUI always enables its RawImage, even for sprite-only items.
        if (definition == null || definition.Failed)
        {
            ShowStaticSprite();
            return renderTexture;
        }

        GameObject cameraObject =
            new("CustomItemInventorySpinCamera");
        temporary.Add(cameraObject);
        cameraObject.transform.position = Stage + new Vector3(0f, 0f, 2f);
        cameraObject.transform.eulerAngles = new Vector3(0f, 180f, 0f);
        renderCamera = cameraObject.AddComponent<Camera>();
        renderCamera.enabled = false;
        renderCamera.orthographic = true;
        renderCamera.orthographicSize = 0.65f;
        renderCamera.cullingMask = PreviewLayerMask;
        renderCamera.clearFlags = CameraClearFlags.SolidColor;
        renderCamera.backgroundColor = Color.clear;
        renderCamera.targetTexture = renderTexture;

        AddLight(Stage + new Vector3(2f, 2f, 2f), 1.4f);
        AddLight(Stage + new Vector3(-2f, 1f, 2f), 0.8f);
        AddLight(Stage + new Vector3(0f, -2f, 1f), 0.35f);
        ShowStaticSprite();

        int token = ++generation;
        LoadAsync(definition, token);
        return renderTexture;
    }

    internal bool Matches(InventoryPreviewSource requestedSource, Vector2Int requestedResolution) =>
        source.Matches(requestedSource) &&
        resolution.x == Mathf.Clamp(requestedResolution.x, 32, 1024) &&
        resolution.y == Mathf.Clamp(requestedResolution.y, 32, 1024) &&
        renderTexture != null && renderTexture.IsCreated();

    private async void LoadAsync(
        CustomGlbSpinDefinition definition,
        int token)
    {
        // The display may be destroyed before glTFast finishes adding children.
        GameObject? stagingRoot = null;
        GltfImport? loadedImport = null;
        try
        {
            loadedImport = new GltfImport();
            if (!await loadedImport.Load(definition.ModelPath))
                throw new InvalidOperationException(
                    "glTFast could not load the custom inventory GLB.");
            if (this == null || token != generation)
                return;

            stagingRoot = new GameObject("CustomItemInventorySpinRoot");
            stagingRoot.SetActive(false);
            GameObject orientation =
                new("CustomItemInventorySpinOrientation");
            orientation.transform.SetParent(stagingRoot.transform, false);
            GameObject scene =
                new("CustomItemInventorySpinScene");
            scene.transform.SetParent(orientation.transform, false);
            if (!await loadedImport.InstantiateMainSceneAsync(scene.transform))
                throw new InvalidOperationException(
                    "glTFast could not instantiate the custom inventory GLB.");
            if (this == null || token != generation)
                return;

            stagingRoot.SetActive(true);
            Renderer[] renderers =
                scene.GetComponentsInChildren<Renderer>(includeInactive: true);
            if (renderers.Length == 0)
                throw new InvalidOperationException(
                    "The custom inventory GLB contains no renderers.");
            foreach (Renderer renderer in renderers)
                renderer.enabled = true;
            GlbThumbnailRenderer.RemapMaterials(
                loadedImport,
                renderers,
                temporary);

            Bounds bounds = renderers[0].bounds;
            for (int index = 1; index < renderers.Length; index++)
                bounds.Encapsulate(renderers[index].bounds);
            float largest = Mathf.Max(
                bounds.size.x,
                bounds.size.y,
                bounds.size.z);
            if (largest <= 0.0001f)
                throw new InvalidOperationException(
                    "The custom inventory GLB has zero-size bounds.");

            scene.transform.localPosition = -bounds.center;
            orientation.transform.localEulerAngles =
                definition.Settings.Rotation;
            orientation.transform.localScale = Vector3.one *
                (Mathf.Clamp(
                    definition.Settings.zoom,
                    0.1f,
                    10f) / largest);
            stagingRoot.transform.position = Stage;
            SetLayerRecursively(stagingRoot, PreviewLayer);
            renderCamera!.Render();
            spinRoot = stagingRoot;
            stagingRoot = null;
            import = loadedImport;
            loadedImport = null;
            lastRender = Time.unscaledTime;
            ready = true;
        }
        catch (Exception exception)
        {
            if (this == null || token != generation)
                return;
            ready = false;
            definition.Failed = true;
            Plugin.Log.LogError(
                $"Could not create inventory 3D spin for '{source.Key}': " +
                exception);
            // The inventory already holds this target. Keep it useful until closed.
            ShowStaticSprite();
        }
        finally
        {
            if (stagingRoot != null) DestroyImmediate(stagingRoot);
            loadedImport?.Dispose();
        }
    }

    private void ShowStaticSprite()
    {
        if (renderTexture == null) return;
        RenderTexture? previous = RenderTexture.active;
        try
        {
            // Preserve aspect ratio and transparent margins in the square slot.
            RenderTexture.active = renderTexture;
            GL.Clear(true, true, Color.clear);
            Sprite? sprite = displayedSprite = source.Sprite;
            if (sprite == null || sprite.texture == null) return;
            GL.PushMatrix();
            try
            {
                GL.LoadPixelMatrix(0f, resolution.x, resolution.y, 0f);
                Rect rect = sprite.rect;
                float scale = Mathf.Min(resolution.x / rect.width, resolution.y / rect.height);
                float width = scale * rect.width, height = scale * rect.height;
                var target = new Rect((resolution.x - width) / 2, (resolution.y - height) / 2, width, height);
                var texture = sprite.texture;
                var uv = new Rect(rect.x / texture.width, rect.y / texture.height,
                    rect.width / texture.width, rect.height / texture.height);
                Graphics.DrawTexture(target, texture, uv, 0, 0, 0, 0);
            }
            finally { GL.PopMatrix(); }
        }
        catch (Exception error) { Plugin.Log.LogWarning("Static inventory preview unavailable: " + error.Message); }
        finally { RenderTexture.active = previous; }
    }

    private void Update()
    {
        if (InventoryUI.Instance == null || !InventoryUI.Instance.open)
        {
            Destroy(this);
            return;
        }
        if (!ready)
        {
            if (!ReferenceEquals(displayedSprite, source.Sprite)) ShowStaticSprite();
            return;
        }
        float now = Time.unscaledTime;
        float elapsed = now - lastRender;
        if (elapsed < 0.05f || spinRoot == null || renderCamera == null) return;
        lastRender = now;
        spinRoot.transform.Rotate(0f, 40f * elapsed, 0f, Space.World);
        renderCamera.Render();
    }

    private void AddLight(Vector3 position, float intensity)
    {
        GameObject lightObject =
            new("CustomItemInventorySpinLight");
        temporary.Add(lightObject);
        lightObject.transform.position = position;
        Light light = lightObject.AddComponent<Light>();
        light.type = LightType.Point;
        light.range = 20f;
        light.intensity = intensity;
        light.cullingMask = PreviewLayerMask;
    }

    private static void SetLayerRecursively(GameObject value, int layer)
    {
        value.layer = layer;
        foreach (Transform child in value.transform)
            SetLayerRecursively(child.gameObject, layer);
    }

    private void OnDestroy()
    {
        generation++;
        ready = false;
        if (spinRoot != null)
            DestroyImmediate(spinRoot);
        foreach (UnityEngine.Object value in temporary)
            if (value != null)
                DestroyImmediate(value);
        temporary.Clear();
        if (renderTexture != null)
        {
            renderTexture.Release();
            DestroyImmediate(renderTexture);
        }
        renderTexture = null;
        renderCamera = null;
        import?.Dispose();
        import = null;
        CustomGlbInventorySpin.NotifyDestroyed(this);
    }
}

[HarmonyPatch(
    typeof(SpinningItemManager),
    nameof(SpinningItemManager.Has3DModel))]
internal static class CustomGlbHas3DModelPatch
{
    private static bool Prefix(
        SpinningItemManager __instance,
        Item item,
        ref bool __result)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.spriteName))
        {
            __result = false;
            return false;
        }
        if (Plugin.TryGetInheritedVisualSource(item, out Item source))
        {
            __result = __instance.Has3DModel(source);
            return false;
        }
        if (!Plugin.CustomSprites.ContainsKey(item.spriteName))
            return true;
        __result = CustomGlbInventorySpin.HasModel(item);
        return false;
    }
}

[HarmonyPatch(
    typeof(SpinningItemManager),
    nameof(SpinningItemManager.GetRenderTexture))]
internal static class CustomGlbInventoryRenderPatch
{
    private static bool Prefix(
        SpinningItemManager __instance,
        Item item,
        Vector2Int resolution,
        bool startCoroutines,
        bool fortyFiveView,
        float startRotation,
        bool orthographic,
        bool sideLight,
        bool allowCachedRenderTexture,
        ref RenderTexture __result)
    {
        if (item == null)
        {
            if (startCoroutines) CustomGlbInventorySpin.Stop();
            __result = null!;
            return false;
        }
        // Native GetPreview reads back its own camera. It is not a selection.
        if (!startCoroutines) return true;
        if (Plugin.TryGetInheritedVisualSource(item, out Item source) &&
            (CustomItemSafety.IsCustom(source) || __instance.Has3DModel(source)))
        {
            __result = __instance.GetRenderTexture(
                source,
                resolution,
                startCoroutines,
                fortyFiveView,
                startRotation,
                orthographic,
                sideLight,
                allowCachedRenderTexture);
            return false;
        }
        if (!CustomGlbInventorySpin.TryGetRenderTexture(
                __instance,
                item,
                resolution,
                allowCachedRenderTexture,
                out RenderTexture texture))
            return true;
        __result = texture;
        return false;
    }
}
