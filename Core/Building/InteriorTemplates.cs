using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Loads each interior scene once and copies it for every building that uses it.
    internal static class InteriorTemplates
    {
        // True while a template is being copied. The copy's placeables Awake before it is anyone's
        // MasterInterior; registered, copies sharing guids made the game destroy each other's furniture.
        public static bool IsCopyingCloneTemplate { get; private set; }

        // Loads the three interior scene variants (base / SANDBOX / DLC01) and merges
        // them under a single MasterInterior object.
        internal static IEnumerator LoadInteriorScenes(SeamlessInteriorInstance instance)
        {
            string baseName = instance.Config.InteriorSceneBaseName;

            // Was this scene already loaded? (Another instance on the same map with the
            // same InteriorSceneBaseName.)
            GameObject pristine;
            if (Environment.s_PristineTemplates.TryGetValue(baseName, out pristine) && pristine != null)
            {
                CopyPristineTemplate(instance, pristine, baseName);

                yield break;
            }

            // --- FIX 1: BACK UP THE OUTDOOR SCENE'S INTACT LIGHTMAPS ---
            // Loading an interior scene overwrites the global LightmapSettings.
            var cachedLightmaps = UnityEngine.LightmapSettings.lightmaps;
            var cachedLightProbes = UnityEngine.LightmapSettings.lightProbes;

            // During play the load is given a low background priority, so Unity spreads the scene's integration over many short frames.
            bool duringPlay = !SeamlessInteriorsMod.s_ScreenHeldBlack && !OnDemandBuild.IsDoorBuildHoldingScreen;
            UnityEngine.ThreadPriority priorityBefore = UnityEngine.Application.backgroundLoadingPriority;
            if (duringPlay) UnityEngine.Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.Low;

            // All three scenes are requested at once and awaited together, so Addressables overlaps the loads instead of serializing them behind the load lock.
            VanillaView.RefreshSceneEventShield();
            // During play they come one after another, so each scene's activation lands in a frame of its own.
            var mainSceneOperation =UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName, UnityEngine.SceneManagement.LoadSceneMode.Additive);
            if (duringPlay) while (!mainSceneOperation.IsDone) yield return null;
            var sandboxSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_SANDBOX", UnityEngine.SceneManagement.LoadSceneMode.Additive);
            if (duringPlay) while (!sandboxSceneOperation.IsDone) yield return null;
            var downloadableContentSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_DLC01", UnityEngine.SceneManagement.LoadSceneMode.Additive);

            while (!mainSceneOperation.IsDone || !sandboxSceneOperation.IsDone || !downloadableContentSceneOperation.IsDone) yield return null;
            if (duringPlay) UnityEngine.Application.backgroundLoadingPriority = priorityBefore;

            var mainScene = mainSceneOperation.Result.Scene;
            var sandboxScene = sandboxSceneOperation.Result.Scene;
            var downloadableContentScene = downloadableContentSceneOperation.Result.Scene;

            long arrivedStart = PerfProbe.Begin();

            // The interior's baked probes, read before anything is moved (dark mode lights items with them).
            try { InteriorProbes.CaptureInteriorProbes(baseName, mainScene); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[INTERIOR-PROBES] {baseName}", exception); }

            MergeInteriorLightmaps(cachedLightmaps, cachedLightProbes);

            instance.MasterInterior = new GameObject($"Master_{instance.Config.ResolvedInstanceId}_Interior");
            instance.MasterInterior.SetActive(false);

            var exteriorScene2 = SceneRootView.RealSceneByName(instance.Config.ExteriorSceneName);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene2);

            // Reparent the roots of all three scenes under MasterInterior; the now empty scenes are left behind.
            MoveSceneRootsUnder(instance.MasterInterior, mainScene, sandboxScene, downloadableContentScene);

            // Nothing has touched the renderers yet, so this is the state the scene shipped.
            instance.SceneDisabledRenderers = Environment.CollectDisabledRenderers(instance.MasterInterior);

            // The merged lightmaps are already set in both modes - do not touch them.

            // Pin the active scene back to the outdoor one.
            if (exteriorScene2.isLoaded)
            {
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(exteriorScene2);
            }
            PerfProbe.Step("scene-arrived", arrivedStart);

            // Other buildings of this scene copy a snapshot taken now, before this clone's loot roll and destroy lists touch it; kept inactive and parked in the emptied scene.
            if (IsSceneSharedInRegion(instance.Config))
            {
                // During play the copy gets a frame of its own instead of the one the scene arrived in.
                if (duringPlay) yield return null;
                if (instance.MasterInterior == null) yield break;
                long snapshotStart = PerfProbe.Begin();
                GameObject snapshot = UnityEngine.Object.Instantiate(instance.MasterInterior);
                snapshot.name = $"SI_PristineTemplate_{baseName}";
                if (mainScene.isLoaded)
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(snapshot, mainScene);
                Environment.s_PristineTemplates[baseName] = snapshot;
                PerfProbe.Step("snapshot-copy", snapshotStart);
            }
        }

        // Copies the untouched snapshot of an already loaded interior into this building.
        private static void CopyPristineTemplate(SeamlessInteriorInstance instance, GameObject pristine, string baseName)
        {
            // Deep copy of the scene as it loaded, so this building rolls its own loot from full lists.
            long copyStart = PerfProbe.Begin();
            InteriorTemplates.IsCopyingCloneTemplate = true;
            try { instance.MasterInterior = UnityEngine.Object.Instantiate(pristine); }
            finally { InteriorTemplates.IsCopyingCloneTemplate = false; }
            instance.MasterInterior.name = $"Master_{instance.Config.ResolvedInstanceId}_Interior";
            instance.MasterInterior.SetActive(false);

            // Untouched since the load, so its renderer states are the ones the scene shipped.
            instance.SceneDisabledRenderers = Environment.CollectDisabledRenderers(instance.MasterInterior);

            var exteriorScene = SceneRootView.RealSceneByName(instance.Config.ExteriorSceneName);
            if (exteriorScene.isLoaded)
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[CLONE] {instance.Config.ResolvedInstanceId}: template '{baseName}' copied (Instantiate).");
            PerfProbe.Step("copy-template", copyStart);
        }

        // BOTH MODES merge the interior lightmaps into the outdoor array, keeping the outdoor
        // ones intact; outdoor mode only stops the renderers using them, so F8 can switch live.
        private static void MergeInteriorLightmaps(LightmapData[] cachedLightmaps, LightProbes cachedLightProbes)
        {
            var interiorLightmaps = UnityEngine.LightmapSettings.lightmaps;

            if (cachedLightmaps != null && interiorLightmaps != null && interiorLightmaps.Length > cachedLightmaps.Length)
            {
                // The interior scene load added new lightmaps - merge them in.
                var merged = new LightmapData[interiorLightmaps.Length];
                for (int index = 0; index < interiorLightmaps.Length; index++)
                {
                    if (index < cachedLightmaps.Length)
                        merged[index] = cachedLightmaps[index]; // keep the outdoor lightmaps
                    else
                        merged[index] = interiorLightmaps[index]; // append the interior ones
                }
                UnityEngine.LightmapSettings.lightmaps = merged;
            }
            else
            {
                // No new lightmaps: just restore the outdoor ones.
                UnityEngine.LightmapSettings.lightmaps = cachedLightmaps;
            }
            UnityEngine.LightmapSettings.lightProbes = cachedLightProbes;
        }

        private static void MoveSceneRootsUnder(GameObject parent, params UnityEngine.SceneManagement.Scene[] loadedScenes)
        {
            foreach (var loadedScene in loadedScenes)
            {
                if (!loadedScene.isLoaded) continue;
                GameObject[] sceneRoots = SceneRootView.RealRootObjects(loadedScene);
                ModExceptions.ApplySafehouseCustomizationPlus(loadedScene, sceneRoots);
                foreach (GameObject rootGameObject in sceneRoots)
                {
                    if (rootGameObject == parent) continue;
                    rootGameObject.transform.SetParent(parent.transform, false);
                }
            }
        }

        // A house type's scenes loaded only to keep their untouched copy, which later buildings of the type copy (OnDemandBuild.cs).
        internal static IEnumerator LoadPristineTemplate(string baseName, string regionSceneName)
        {
            var cachedLightmaps = UnityEngine.LightmapSettings.lightmaps;
            var cachedLightProbes = UnityEngine.LightmapSettings.lightProbes;

            VanillaView.RefreshSceneEventShield();
            var mainSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName, UnityEngine.SceneManagement.LoadSceneMode.Additive);
            var sandboxSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_SANDBOX", UnityEngine.SceneManagement.LoadSceneMode.Additive);
            var downloadableContentSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_DLC01", UnityEngine.SceneManagement.LoadSceneMode.Additive);
            while (!mainSceneOperation.IsDone || !sandboxSceneOperation.IsDone || !downloadableContentSceneOperation.IsDone) yield return null;

            var mainScene = mainSceneOperation.Result.Scene;
            try { InteriorProbes.CaptureInteriorProbes(baseName, mainScene); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[INTERIOR-PROBES] {baseName}", exception); }
            MergeInteriorLightmaps(cachedLightmaps, cachedLightProbes);

            var template = new GameObject($"SI_PristineTemplate_{baseName}");
            template.SetActive(false);
            if (mainScene.isLoaded) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(template, mainScene);
            MoveSceneRootsUnder(template, mainScene, sandboxSceneOperation.Result.Scene, downloadableContentSceneOperation.Result.Scene);

            var exteriorScene = SceneRootView.RealSceneByName(regionSceneName);
            if (exteriorScene.isLoaded) UnityEngine.SceneManagement.SceneManager.SetActiveScene(exteriorScene);
            Environment.s_PristineTemplates[baseName] = template;
            TakeTemplateOffGameLists(template, baseName);
        }

        // The template's objects woke up as the scene loaded and registered with the game, so its gear and furniture
        // would go into the game's save; they are taken off those lists (destroying them took the region's lightmaps with them).
        private static void TakeTemplateOffGameLists(GameObject template, string baseName)
        {
            int gearRemoved = 0, placeablesRemoved = 0;
            try
            {
                var gearList = Il2Cpp.GearManager.m_Gear;
                if (gearList != null)
                    foreach (var gear in template.GetComponentsInChildren<Il2Cpp.GearItem>(true))
                        if (gear != null && gearList.Remove(gear)) gearRemoved++;

                var placeables = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (placeables != null)
                {
                    var keys = new List<string>();
                    foreach (var entry in placeables)
                    {
                        var handle = entry.Value != null ? entry.Value.m_Handle : null;
                        if (handle == null || handle.gameObject == null) continue;
                        if (handle.transform.root.gameObject == template) keys.Add(entry.Key);
                    }
                    foreach (string key in keys) placeables.Remove(key);
                    placeablesRemoved = keys.Count;
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[TEMPLATE] {baseName}: the template could not be taken off the game's lists", exception);
            }
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[TEMPLATE] {baseName}: {gearRemoved} gear items and {placeablesRemoved} placeables taken off the game's lists.");
        }

        private static bool IsSceneSharedInRegion(InteriorConfig config)
        {
            int count = 0;
            foreach (var other in InteriorCatalog.SupportedInteriors)
            {
                if (other.ExteriorSceneName == config.ExteriorSceneName &&
                    other.InteriorSceneBaseName == config.InteriorSceneBaseName && ++count > 1) return true;
            }
            return false;
        }

        // Every building of the region has copied what it needs by the end of the load. A later rebuild
        // without a snapshot loads the scene again.
        internal static void DestroyPristineTemplates()
        {
            foreach (var snapshot in Environment.s_PristineTemplates.Values)
                if (snapshot != null) UnityEngine.Object.Destroy(snapshot);
            Environment.s_PristineTemplates.Clear();
            OnDemandBuild.s_TemplatePlaceableGuids.Clear();
        }
    }
}
