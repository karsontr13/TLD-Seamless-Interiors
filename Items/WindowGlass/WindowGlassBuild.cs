// Unity editor script: builds the Addressables bundle of the window glass item from Items/WindowGlass/export.
//   Unity.exe -batchmode -quit -projectPath D:\UnityProjeler\TLD_SIWindowGlass -executeMethod WindowGlassBuild.PrepareJsonCatalog
//   Unity.exe -batchmode -quit -projectPath D:\UnityProjeler\TLD_SIWindowGlass -executeMethod WindowGlassBuild.Build
// Not part of the mod's own build: it is copied into the Unity project's Assets/Editor.
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

public static class WindowGlassBuild
{
    const string ItemFolder = @"C:\Users\murat\OneDrive\Masaüstü\TLD MOD DENEMELERİ\SeamlessInteriors\SeamlessInteriors\Items\WindowGlass";
    const string AssetFolder = "Assets/SIWindowGlass";
    const string GroupName = "siwindowglass_assets";
    const string CatalogName = "siwindowglass";

    public static void Build()
    {
        var assets = new List<string>();
        Directory.CreateDirectory(AssetFolder);
        foreach (var file in Directory.GetFiles(Path.Combine(ItemFolder, "export")))
            File.Copy(file, AssetFolder + "/" + Path.GetFileName(file), true);
        AssetDatabase.Refresh();

        // The glass texture is the mod's clean window glass; the mod lays the same texture on again at run time.
        string texturePath = AssetFolder + "/glass.png";
        var textureImporter = (TextureImporter)AssetImporter.GetAtPath(texturePath);
        textureImporter.alphaIsTransparency = true;
        textureImporter.wrapMode = TextureWrapMode.Clamp;
        textureImporter.SaveAndReimport();
        var glass = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse")) { name = "SIWindowGlass_Glass" };
        glass.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        AssetDatabase.CreateAsset(glass, AssetFolder + "/SIWindowGlass_Glass.mat");

        var importer = (ModelImporter)AssetImporter.GetAtPath(AssetFolder + "/WindowGlass.fbx");
        importer.materialImportMode = ModelImporterMaterialImportMode.None;
        importer.importAnimation = false;
        importer.animationType = ModelImporterAnimationType.None;
        importer.isReadable = true;
        importer.SaveAndReimport();
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(AssetFolder + "/WindowGlass.fbx");
        var filter = source.GetComponentInChildren<MeshFilter>();

        var root = new GameObject("GEAR_SI_WindowGlass");
        root.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
        root.AddComponent<MeshRenderer>().sharedMaterial = glass;
        var box = root.AddComponent<BoxCollider>();
        box.center = filter.sharedMesh.bounds.center;
        box.size = filter.sharedMesh.bounds.size;
        string prefabPath = AssetFolder + "/GEAR_SI_WindowGlass.prefab";
        PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
        Object.DestroyImmediate(root);
        assets.Add(prefabPath);
        Debug.Log("SIWINDOWGLASS prefab " + filter.sharedMesh.bounds.size + " rotation " + filter.transform.localRotation.eulerAngles);

        foreach (var kind in new[] { "ico_GearItem__", "ico_CraftItem__" })
        {
            string iconPath = AssetFolder + "/" + kind + "SI_WindowGlass.png";
            File.Copy(Path.Combine(ItemFolder, "export", "icon_WindowGlass.png"), iconPath, true);
            AssetDatabase.ImportAsset(iconPath);
            var iconImporter = (TextureImporter)AssetImporter.GetAtPath(iconPath);
            iconImporter.textureType = TextureImporterType.Default;
            iconImporter.alphaIsTransparency = true;
            iconImporter.mipmapEnabled = false;
            iconImporter.npotScale = TextureImporterNPOTScale.None;
            iconImporter.wrapMode = TextureWrapMode.Clamp;
            iconImporter.SaveAndReimport();
            assets.Add(iconPath);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        BuildAddressables(assets);
    }

    // Run once before Build: Addressables 2.x writes a binary catalog unless ENABLE_JSON_CATALOG is defined, and ModComponent reads the JSON one.
    public static void PrepareJsonCatalog()
    {
        AddressableAssetSettingsDefaultObject.GetSettings(true).EnableJsonCatalog = true;
        var target = UnityEditor.Build.NamedBuildTarget.Standalone;
        PlayerSettings.GetScriptingDefineSymbols(target, out string[] symbols);
        if (System.Array.IndexOf(symbols, "ENABLE_JSON_CATALOG") < 0)
            PlayerSettings.SetScriptingDefineSymbols(target, new List<string>(symbols) { "ENABLE_JSON_CATALOG" }.ToArray());
        AssetDatabase.SaveAssets();
    }

    static void BuildAddressables(List<string> assets)
    {
        var settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
        // Only this item's group is built from this project.
        foreach (var existing in new List<AddressableAssetGroup>(settings.groups))
            if (existing != null && !existing.Default) settings.RemoveGroup(existing);
        var group = settings.CreateGroup(GroupName, false, false, false, null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
        var schema = group.GetSchema<BundledAssetGroupSchema>();
        schema.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteBuildPath);
        schema.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);
        schema.BundleMode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
        schema.BundleNaming = BundledAssetGroupSchema.BundleNamingStyle.NoHash;
        schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
        schema.IncludeInBuild = true;
        foreach (var path in assets)
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), group, false, false).address = Path.GetFileNameWithoutExtension(path);
        settings.profileSettings.SetValue(settings.activeProfileId, AddressableAssetSettings.kRemoteLoadPath, "AssetBundles/addressables/" + CatalogName);
        settings.BuildRemoteCatalog = true;
        settings.RemoteCatalogBuildPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteBuildPath);
        settings.RemoteCatalogLoadPath.SetVariableByName(settings, AddressableAssetSettings.kRemoteLoadPath);
        settings.OverridePlayerVersion = CatalogName;
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();
        AddressableAssetSettings.CleanPlayerContent();
        AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
        Debug.Log(string.IsNullOrEmpty(result.Error) ? "SIWINDOWGLASS built " + assets.Count + " assets" : "SIWINDOWGLASS ERROR " + result.Error);
        if (!string.IsNullOrEmpty(result.Error)) EditorApplication.Exit(1);
    }
}
