using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class Environment
    {
        // The game's layer for geometry the character controller collides with but nobody should see, resolved by name so a layer reshuffle cannot hide the wrong things.
        private const string UNAUTHORED_MATERIAL = "Default-Material";

        private static int s_CollideOnlyLayer = -2;
        private static int COLLIDE_ONLY_LAYER
        {
            get
            {
                if (s_CollideOnlyLayer == -2) s_CollideOnlyLayer = LayerMask.NameToLayer("CharacterControllerCollideOnly");
                return s_CollideOnlyLayer;
            }
        }

        // When several instances share the same scene, it is loaded once and copied for
        // each instance from an untouched snapshot. Lives for the load only (DestroyPristineTemplates).
        internal static Dictionary<string, GameObject> s_PristineTemplates = new Dictionary<string, GameObject>();

        // True while a template is being copied. The copy's placeables Awake before it is anyone's
        // MasterInterior; registered, copies sharing guids made the game destroy each other's furniture.
        public static bool IsCopyingCloneTemplate { get; private set; }

        // Is a batched environment fix already scheduled? Stops several coroutines starting.
        private static bool s_BatchEnvironmentPending = false;

        // The region's load batch has run; a building built after it finishes on its own (OnDemandBuild.cs).
        internal static bool IsRegionBatchDone { get; private set; }

        internal static void ForgetRegionBatch() => IsRegionBatchDone = false;
        private const float BATCH_ENVIRONMENT_MAXIMUM_WAIT_SECONDS = 30f;

        internal static IEnumerator TryBatchUpdateEnvironment()
        {
            if (s_BatchEnvironmentPending)
                yield break;

            s_BatchEnvironmentPending = true;

            // Wait for all active instances to finish (30 second cap), asked every frame so the screen opens as soon as the last one is done.
            float giveUpAt = Time.time + BATCH_ENVIRONMENT_MAXIMUM_WAIT_SECONDS;
            while (Time.time < giveUpAt)
            {
                if (Safehouse.AreAllInstancesReady() && !Safehouse.IsAnyCloningActive()) break;
                yield return null;
            }

            // Fix the environment in one go (one flash, not 15).
            SeamlessInteriorInstance anyInstance = null;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.RunCompleted && instance.MasterInterior != null)
                {
                    anyInstance = instance;
                    break;
                }
            }

            if (anyInstance != null)
                UpdateGlobalEnvironment(anyInstance);
            // Nothing built near the player: the outdoor lighting strength is still put back, since a template room may have written its own.
            else
                LightingManager.SetLightingStrengthDefault();

            // Enable the renderers of every instance.
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.RunCompleted && instance.MasterInterior != null)
                {
                    ShowCloneRenderers(instance);

                    // Wherever renderers are enabled unconditionally the colliders must be enabled too (see Interactivity.cs).
                    Interactivity.RestoreInteriorItemColliders(instance);
                }
            }

            // Run the scene-wide cleanups once more at the end of loading, since the game's save restore may have produced new lost-and-found boxes or orphaned placed items.
            Spawning.CleanupLostAndFoundBoxes(true);
            Spawning.CleanupOrphanPlaceables(true);

            s_BatchEnvironmentPending = false;
            IsRegionBatchDone = true;

            // Close the load window: the shared scan snapshots and the name index (tens of
            // thousands of entries) are released here.
            ModServices.SceneScan.SetLoadPhase(false);

            // After the load window, so the scans are fresh and the variant groups are settled.
            RevalidateExteriorShells();
            FixPlaceableManagerSerializeInventoryPatch.PruneCloneEntries("end of load");
            GearLeak.PurgeSavedCopiesOfUnopenedRooms();
            CoverLayers.PrewarmWindowCovers();
            OutsideInPortals.PrewarmBuildingFrostSheet();
            // The first building built in play finds its shell in this: making it then cost 150 ms in one frame.
            if (SeamlessInteriorsMod.IsOnDemandBuildEnabled) ModServices.SceneObjectIndex.BuildAhead();
            // Buildings built later in play copy these instead of loading their scene again.
            if (!SeamlessInteriorsMod.IsOnDemandBuildEnabled) DestroyPristineTemplates();

            // RELEASE THE SCREEN: all instances are ready.
            if (SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                LoadingScreen.ReleaseHeldScreen();
                if (ModLogger.IsVerbose)
                    ModLogger.Info("[SCREEN-RELEASE] All instances ready, opening the screen.");

                CameraFade.FadeIn(0.5f, 0f, null);
                MelonCoroutines.Start(PlayerLocation.FinishPendingArrival());
            }

            // Cleanly restart the wind audio loop after a save/load. By this point the
            // Wwise pipeline and the scene are fully up.
            MelonCoroutines.Start(InteriorWeather.RestoreWindAudioAfterLoad());

            if (ModLogger.IsVerbose)
                ModLogger.Info("[BATCH-ENV] Batch environment fix completed for all instances.");
        }

        // Loads the three interior scene variants (base / SANDBOX / DLC01) and merges
        // them under a single MasterInterior object.
        internal static IEnumerator LoadInteriorScenes(SeamlessInteriorInstance instance)
        {
            string baseName = instance.Config.InteriorSceneBaseName;

            // Was this scene already loaded? (Another instance on the same map with the
            // same InteriorSceneBaseName.)
            GameObject pristine;
            if (s_PristineTemplates.TryGetValue(baseName, out pristine) && pristine != null)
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
            instance.SceneDisabledRenderers = CollectDisabledRenderers(instance.MasterInterior);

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
                s_PristineTemplates[baseName] = snapshot;
                PerfProbe.Step("snapshot-copy", snapshotStart);
            }
        }

        // Copies the untouched snapshot of an already loaded interior into this building.
        private static void CopyPristineTemplate(SeamlessInteriorInstance instance, GameObject pristine, string baseName)
        {
            // Deep copy of the scene as it loaded, so this building rolls its own loot from full lists.
            long copyStart = PerfProbe.Begin();
            IsCopyingCloneTemplate = true;
            try { instance.MasterInterior = UnityEngine.Object.Instantiate(pristine); }
            finally { IsCopyingCloneTemplate = false; }
            instance.MasterInterior.name = $"Master_{instance.Config.ResolvedInstanceId}_Interior";
            instance.MasterInterior.SetActive(false);

            // Untouched since the load, so its renderer states are the ones the scene shipped.
            instance.SceneDisabledRenderers = CollectDisabledRenderers(instance.MasterInterior);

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
            s_PristineTemplates[baseName] = template;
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
            foreach (var snapshot in s_PristineTemplates.Values)
                if (snapshot != null) UnityEngine.Object.Destroy(snapshot);
            s_PristineTemplates.Clear();
            OnDemandBuild.s_TemplatePlaceableGuids.Clear();
        }

        private static List<Renderer> CollectDisabledRenderers(GameObject root)
        {
            var result = new List<Renderer>();
            foreach (var renderer in ModServices.InteriorScan.Renderers(root))
                if (renderer != null && !renderer.enabled) result.Add(renderer);
            return result;
        }

        // Turns the clone's renderers on, except the scene-disabled ones: those keep their current state.
        public static void ShowCloneRenderers(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;

            var keepOff = s_KeepOffScratch;
            keepOff.Clear();
            foreach (var renderer in instance.SceneDisabledRenderers)
                if (renderer != null && !renderer.enabled) keepOff.Add(renderer);

            foreach (var renderer in ModServices.InteriorScan.Renderers(instance.MasterInterior))
                if (renderer != null) renderer.enabled = true;

            for (int index = 0; index < keepOff.Count; index++)
                keepOff[index].enabled = false;
            keepOff.Clear();
        }

        private static readonly List<Renderer> s_KeepOffScratch = new List<Renderer>();

        public static void AutoResolveOverlappingExternalObjects(SeamlessInteriorInstance instance)
        {
            instance.ResolvedExternalHiddenObjects.Clear();

            if (instance.MasterInterior == null) return;

            // A parked room has nothing to hide: the outdoor-object scan is skipped and the list stays empty.
            if (instance.Config != null && instance.Config.IsParked) return;

            // World AABB grown by 1.2x to allow for rotation (same as the old behaviour).
            Bounds preFilter;
            bool hasPreFilter = InteriorQueries.TryGetWorldFilterBounds(instance, out preFilter, 1.2f);

            Transform masterTransform = instance.MasterInterior.transform;
            Transform shellTransform = (instance.ExteriorShell != null) ? instance.ExteriorShell.transform : null;

            var hiddenIds = new HashSet<int>();
            var placeableInside = new Dictionary<int, bool>();
            var allRenderers = ModServices.SceneScan.RenderersActive();

            // What mods built there (an Architect wall rebuilt by its own load) is the building's content, not scenery.
            var modOwned = PlaceContext.ModOwnedRootIds();

            foreach (var renderer in allRenderers)
            {
                if (renderer == null) continue;

                Bounds rendererBounds = renderer.bounds;

                // PRE-FILTER (now first): no intersection with the trigger bounds means it
                // definitely is not inside.
                if (hasPreFilter && !preFilter.Intersects(rendererBounds)) continue;

                if (renderer.gameObject == null) continue;

                Transform rendererTransform = renderer.transform;
                if (rendererTransform.IsChildOf(masterTransform)) continue;
                if (shellTransform != null && rendererTransform.IsChildOf(shellTransform)) continue;
                if (ModServices.PlayerRefs.IsPlayerRoot(rendererTransform.root)) continue;
                if (modOwned.Contains(rendererTransform.root.GetInstanceID())) continue;
                if (renderer.gameObject.scene.name == "DontDestroyOnLoad") continue;

                // Gear can be picked up: once in the backpack the hide list would switch it on at the player's feet.
                if (rendererTransform.GetComponentInParent<GearItem>() != null) continue;

                // A placeable standing inside the building is its content (the player's furniture), not scenery.
                if (IsPlaceableInsideBuilding(instance, rendererTransform, placeableInside)) continue;

                // Skip anything under another instance's MasterInterior or ExteriorShell, or its basement meshes would be hidden as outdoor objects.
                if (BelongsToAnyOtherInstanceHierarchy(instance, rendererTransform)) continue;

                if (!IsRendererInsideInterior(instance, rendererBounds)) continue;

                AddHidden(instance, hiddenIds, renderer.gameObject);

                // The colliders above and below the renderer have to go as well, otherwise
                // the player still bumps into an invisible obstacle.
                foreach (var collider in renderer.GetComponentsInParent<Collider>(true))
                    if (collider != null && !collider.isTrigger) AddHidden(instance, hiddenIds, collider.gameObject);

                foreach (var collider in ModServices.InteriorScan.Colliders(renderer.gameObject))
                    if (collider != null && !collider.isTrigger) AddHidden(instance, hiddenIds, collider.gameObject);
            }

            if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[AUTO-HIDE] {instance.ResolvedExternalHiddenObjects.Count} objects will be hidden for {instance.Config.InteriorSceneBaseName}.");
            }
        }

        // The mod's own portal objects are not outdoor scenery; they are recognised by name prefix and never hidden by the outdoor-object scan.
        internal static bool IsOwnPortalObject(GameObject gameObject)
        {
            if (gameObject == null) return false;
            string name = gameObject.name;
            return name.StartsWith("SI_", System.StringComparison.Ordinal)
                || name.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal);
        }

        // Is the renderer part of a placeable whose origin stands inside this building? Cached per placeable.
        private static bool IsPlaceableInsideBuilding(SeamlessInteriorInstance instance, Transform transform, Dictionary<int, bool> cache)
        {
            var placeable = transform.GetComponentInParent<Il2CppTLD.Placement.Placeable>();
            if (placeable == null) return false;

            int unityId = placeable.GetInstanceID();
            bool inside;
            if (!cache.TryGetValue(unityId, out inside))
            {
                inside = SaveData.IsPositionInsideFull(instance, placeable.transform.position);
                cache[unityId] = inside;
            }
            return inside;
        }

        // Saves hit by the old hide pass hold the player's furniture as Inactive; switch it back on.
        // Only " (PLACED)" objects standing inside an SI building are touched.
        internal static void ReviveHiddenPlacedDecorations(SeamlessInteriorInstance instance)
        {
            var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
            if (dictionary == null) return;

            var revive = new List<GameObject>();
            foreach (var entry in dictionary)
            {
                var placeableInfo = entry.Value;
                if (placeableInfo == null || placeableInfo.m_State != Il2CppTLD.Placement.PlacementState.Inactive) continue;

                var placeable = placeableInfo.m_Handle;
                if (placeable == null || placeable.gameObject == null || placeable.gameObject.activeSelf) continue;
                if (ModServices.PlayerRefs.IsPlayerRoot(placeable.transform.root)) continue;
                if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform)) continue;
                if (placeable.gameObject.name.IndexOf(SaveData.SpawnedNameSuffix(), System.StringComparison.Ordinal) < 0) continue;
                if (!instance.IsPositionInVolume(placeable.transform.position)) continue;

                revive.Add(placeable.gameObject);
            }

            // Switched on after the walk: OnEnable writes back into the registry.
            foreach (var gameObject in revive)
            {
                gameObject.SetActive(true);
                ModLogger.Info($"[PLACED-FIX] {instance.Config.ResolvedInstanceId}: '{gameObject.name}' had been left switched off; switched back on.");
            }
        }

        // Adds an object to the hide list, guarding against duplicates.
        private static void AddHidden(SeamlessInteriorInstance instance, HashSet<int> seen, GameObject gameObject)
        {
            if (gameObject == null) return;
            if (IsOwnPortalObject(gameObject)) return;

            // Never a placeable's own object: switching it off marks it Inactive in the save for good.
            if (gameObject.GetComponent<Il2CppTLD.Placement.Placeable>() != null) return;

            if (!seen.Add(gameObject.GetInstanceID())) return;
            instance.ResolvedExternalHiddenObjects.Add(gameObject);
        }

        // Footprint test only: shell pivots sit on the ground, below a clone lifted over the terrain.
        private static bool ShellStandsInside(SeamlessInteriorInstance instance, Vector3 pivot)
        {
            BoxCollider box = instance.InteriorTrigger;
            if (box == null) return false;
            pivot.y = box.transform.TransformPoint(box.center).y;
            return instance.IsPositionInVolume(pivot);
        }

        private static bool BelongsToAnyOtherInstanceHierarchy(SeamlessInteriorInstance instance, Transform transform)
        {
            foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (other == instance) continue;
                if (other.MasterInterior != null && transform.IsChildOf(other.MasterInterior.transform)) return true;
                // A neighbour's shell stays, unless that building stands inside this clone
                // (TrailerSShape's middle trailer is CampTrailerB_3's shell).
                if (other.ExteriorShell != null && transform.IsChildOf(other.ExteriorShell.transform)
                    && !ShellStandsInside(instance, ShellPosition(other))) return true;
            }
            return false;
        }

        private static bool IsRendererInsideInterior(SeamlessInteriorInstance instance, Bounds rendererBounds)
        {
            if (instance.IsPositionInside(rendererBounds.center)) return true;

            Vector3 minimumCorner = rendererBounds.min;
            Vector3 maximumCorner = rendererBounds.max;

            for (int index = 0; index < 8; index++)
            {
                Vector3 corner = new Vector3(
                    ((index & 1) == 0) ? minimumCorner.x : maximumCorner.x,
                    ((index & 2) == 0) ? minimumCorner.y : maximumCorner.y,
                    ((index & 4) == 0) ? minimumCorner.z : maximumCorner.z);

                if (instance.IsPositionInside(corner)) return true;
            }

            return false;
        }

        private static readonly System.Collections.Generic.HashSet<string> s_DarkModeLightContainers =
            new System.Collections.Generic.HashSet<string>
            {
                "WindowLight",
                "WindowLightGroup",
            };

        private static readonly System.Collections.Generic.HashSet<string> s_LightShaftObjects =
            new System.Collections.Generic.HashSet<string>
            {
                "FX_LightShaft_B",
                "FX_LightShaft_E",
            };

        // Unity numbers copies of a repeated object ("Name (2)"); light shafts are matched by name without the copy number, other lists stay exact.
        private static string WithoutCopyNumber(string name)
        {
            if (string.IsNullOrEmpty(name) || name[name.Length - 1] != ')') return name;
            int open = name.LastIndexOf(" (", System.StringComparison.Ordinal);
            if (open <= 0 || open + 2 >= name.Length - 1) return name;
            for (int index = open + 2; index < name.Length - 1; index++) if (name[index] < '0' || name[index] > '9') return name;
            return name.Substring(0, open);
        }

        private static void StripLightContainer(GameObject container)
        {
            if (container == null) return;

            Transform containerTransform = container.transform;
            for (int index = 0; index < containerTransform.childCount; index++)
            {
                Transform child = containerTransform.GetChild(index);
                if (child != null && child.gameObject != null)
                    child.gameObject.SetActive(false);
            }

            foreach (var light in container.GetComponentsInChildren<Light>(true))
            {
                if (light == null) continue;
                light.cullingMask = 0;              // lights no layer at all - ScrubUpdate does not undo this
                light.shadows = LightShadows.None;
                light.intensity = 0f;
                light.range = 0.01f;
                light.enabled = false;
            }

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[DARK-LIGHT] '{container.name}' emptied (not deleted) - the InteriorLightingManager reference was preserved.");
        }

        private static bool EnableLightingManagerHierarchy(Behaviour manager, Transform masterRoot, SeamlessInteriorInstance record = null)
        {
            if (manager == null || masterRoot == null) return false;

            bool changed = false;

            Transform transform = manager.transform;
            while (transform != null && transform != masterRoot)
            {
                if (!transform.gameObject.activeSelf)
                {
                    transform.gameObject.SetActive(true);
                    record?.DarkActivatedObjects.Add(transform.gameObject);
                    changed = true;
                }
                transform = transform.parent;
            }

            if (!manager.enabled)
            {
                manager.enabled = true;
                record?.DarkEnabledManagers.Add(manager);
                changed = true;
            }

            return changed;
        }

        internal static void ActivateDarkModeLightingManagers(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;

            Transform masterRoot = instance.MasterInterior.transform;
            int activated = 0;

            foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
            {
                if (interiorLightingManager == null || IsLegacyLightingManager(interiorLightingManager)) continue;
                if (EnableLightingManagerHierarchy(interiorLightingManager, masterRoot, instance))
                {
                    activated++;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: InteriorLightingManager '{interiorLightingManager.gameObject.name}' activated.");
                }
            }

            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null) continue;
                if (EnableLightingManagerHierarchy(darkLightingManager, masterRoot, instance))
                {
                    activated++;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: DarkLightingManager '{darkLightingManager.gameObject.name}' activated.");
                }
            }

            if (ModLogger.IsVerbose && activated == 0)
                ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: no disabled lighting manager needed enabling (they were all on already).");

            // Bind the lighting managers to the clone's own ambient object (retried when ownership is taken, since Start may not have run yet).
            BindLightingManagersToOwnAmbient(instance);
        }

        // A legacy InteriorLightingManager sharing its object with a DarkLightingManager stays off
        // in vanilla; switched on it wrote ambient x3 and switched the fill lights off.
        private static bool IsLegacyLightingManager(InteriorLightingManager interiorLightingManager)
        {
            return interiorLightingManager.GetComponent<DarkLightingManager>() != null;
        }

        // DarkLightingManager records light positions at Start, before the clone was moved;
        // its distance fade would cull every light against the interior scene's coordinates.
        private static void RefreshDarkLightPositions(SeamlessInteriorInstance instance)
        {
            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null || !darkLightingManager.m_UseDistanceFade) continue;
                foreach (var list in new[] { darkLightingManager.m_ConstantLightList, darkLightingManager.m_ColouredLightList, darkLightingManager.m_NightLightList, darkLightingManager.m_NonTodLightList })
                {
                    if (list == null) continue;
                    for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
                    {
                        var lightDefinition = list[deepIndex];
                        if (lightDefinition == null || lightDefinition.m_Light == null) continue;
                        lightDefinition.m_Position = lightDefinition.m_Light.transform.position;
                        list[deepIndex] = lightDefinition;
                    }
                }
            }
        }

        public static bool BindLightingManagersToOwnAmbient(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return false;

            try { RefreshDarkLightPositions(instance); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LIGHT-BIND] {instance.Config.ResolvedInstanceId}", exception); }

            Transform masterTransform = instance.MasterInterior.transform;

            // The clone's own ambient source, if there is one.
            TodAmbientLight own = null;
            foreach (var ambientLight in instance.MasterInterior.GetComponentsInChildren<TodAmbientLight>(true))
            {
                if (ambientLight == null) continue;
                own = ambientLight;
                break;
            }

            bool darkMode = SeamlessInteriorsMod.IsDarkAtmosphereMode;

            int managers = 0;      // total managers under the clone
            int running = 0;       // actually receiving Update (active + enabled)
            int reactivated = 0;   // enabled by this call
            int rebound = 0;       // ambient source corrected
            int orphanBindings = 0;// source empty or outside the clone

            foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
            {
                if (interiorLightingManager == null || IsLegacyLightingManager(interiorLightingManager)) continue;
                managers++;

                // PrepareMasterInterior never runs again for persisted clones, so the
                // manager being enabled is guaranteed here.
                if (darkMode && EnableLightingManagerHierarchy(interiorLightingManager, masterTransform, instance)) reactivated++;
                if (interiorLightingManager.isActiveAndEnabled) running++;

                TodAmbientLight current = interiorLightingManager.m_AmbientLight;
                if (current != null && current.transform.IsChildOf(masterTransform)) continue;

                orphanBindings++;
                if (own == null) continue;

                interiorLightingManager.m_AmbientLight = own;
                rebound++;
            }

            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null) continue;
                managers++;

                if (darkMode && EnableLightingManagerHierarchy(darkLightingManager, masterTransform, instance)) reactivated++;
                if (darkLightingManager.isActiveAndEnabled) running++;

                TodAmbientLight current = darkLightingManager.m_AmbientLight;
                if (current != null && current.transform.IsChildOf(masterTransform)) continue;

                orphanBindings++;
                if (own == null) continue;

                darkLightingManager.m_AmbientLight = own;
                rebound++;
            }

            if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[LIGHT-BIND] {instance.Config.ResolvedInstanceId}: managers={managers} (running={running}, reactivated={reactivated}), bound outside the clone={orphanBindings}, rebound={rebound}, clone ambient object={(own != null ? own.gameObject.name : "none")}");
            }

            return own != null;
        }

        private static readonly System.Collections.Generic.HashSet<string> s_DarkModeProtectedFromDestroy =
            new System.Collections.Generic.HashSet<string>
            {
                "InteriorLightingManager_Prefab",
                "DLM_AFHangar_LGT_Prefab",
                "DarkLightingManager_Prefab",
                "Daytime",
                "Daylight",
                "Midday",
                "AmbientLight",
                "Nighttime",
                "NightTime",
            };

        // True when a lighting manager uses this object or anything inside it (lights, particle effects, light shaft gimbles, or objects it names).
        private static bool LightingManagersUse(Transform candidate, ref List<Transform> parts, SeamlessInteriorInstance instance)
        {
            if (parts == null)
            {
                parts = new List<Transform>();
                bool any = false;

                foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
                {
                    if (interiorLightingManager == null) continue;
                    any = true;
                    AddLightingPart(parts, interiorLightingManager.m_LightGroupParent);
                    AddLightingPart(parts, interiorLightingManager.m_LooseLightParent);
                    AddLightingPart(parts, interiorLightingManager.m_LooseLightMiddayParent);
                    AddLightingPart(parts, interiorLightingManager.m_FxParent);
                    AddLightingPart(parts, interiorLightingManager.m_LightShaftParent);
                }

                foreach (var interiorLightingGroup in instance.MasterInterior.GetComponentsInChildren<InteriorLightingGroup>(true))
                {
                    if (interiorLightingGroup == null || interiorLightingGroup.m_Objects == null) continue;
                    for (int innerIndex = 0; innerIndex < interiorLightingGroup.m_Objects.Count; innerIndex++) AddLightingPart(parts, interiorLightingGroup.m_Objects[innerIndex]);
                }

                foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
                {
                    if (darkLightingManager == null) continue;
                    any = true;
                    AddLightingPart(parts, darkLightingManager.m_ConstantLights);
                    AddLightingPart(parts, darkLightingManager.m_ColourizedLights);
                    AddLightingPart(parts, darkLightingManager.m_NightLights);
                    AddLightingPart(parts, darkLightingManager.m_Particles);
                    AddLightingPart(parts, darkLightingManager.m_Lightshafts);
                    if (darkLightingManager.m_FakeSky != null) parts.Add(darkLightingManager.m_FakeSky.transform);
                    if (darkLightingManager.m_GlowObjects != null)
                        for (int innerIndex = 0; innerIndex < darkLightingManager.m_GlowObjects.Count; innerIndex++)
                            if (darkLightingManager.m_GlowObjects[innerIndex] != null) parts.Add(darkLightingManager.m_GlowObjects[innerIndex].transform);
                }

                // No manager in the room: an empty list with nothing in it answers false below,
                // and the marker keeps the component searches from running.
                if (!any) parts.Clear();
                s_RoomHasLightingManager = any;
            }

            if (!s_RoomHasLightingManager) return false;

            for (int index = 0; index < parts.Count; index++)
            {
                Transform part = parts[index];
                if (part == null) continue;
                if (part.IsChildOf(candidate) || candidate.IsChildOf(part)) return true;
            }

            return candidate.GetComponentInChildren<Light>(true) != null
                || candidate.GetComponentInChildren<ParticleSystem>(true) != null
                || candidate.GetComponentInChildren<LightShaftGimble>(true) != null;
        }

        // Set by LightingManagersUse for the room being prepared, alongside its list.
        private static bool s_RoomHasLightingManager;

        private static void AddLightingPart(List<Transform> parts, GameObject gameObject)
        {
            if (gameObject != null) parts.Add(gameObject.transform);
        }

        // Milliseconds per frame the strip below may take when it is spread over frames during play.
        private const float PREPARE_FRAME_BUDGET_MILLISECONDS = 4f;

        // Strips the freshly cloned scene: removes or disables the configured objects, cleans up lights and probes, and brings up the lighting managers in dark mode.
        // Spread over frames during play; the clone stays switched off until it is done, so nothing of it runs in between.
        internal static IEnumerator PrepareMasterInterior(SeamlessInteriorInstance instance, bool spreadOverFrames)
        {
            if (instance.MasterInterior == null) yield break;
            if (spreadOverFrames) ModServices.FrameBudget.Reset();

            bool darkMode = SeamlessInteriorsMod.IsDarkAtmosphereMode;

            // In dark mode InteriorLightingManager and the light effects must be preserved.
            var darkModeProtectedFromDestroy = s_DarkModeProtectedFromDestroy;

            // Name lookups use constant-time sets, and each name is read once because every .name read allocates a string under IL2CPP.
            HashSet<string> destroySet = instance.Config.DestroySet;
            HashSet<string> disableSet = instance.Config.DisableSet;

            // What the room's lighting managers hold, read the first time a listed object is about
            // to be destroyed (see LightingManagersUse); null until then.
            List<Transform> lightingManagerParts = null;
            int keptForLightingManagers = 0;

            long stripStart = PerfProbe.Begin();
            Transform[] masterChildren = instance.MasterInterior.GetComponentsInChildren<Transform>(true);
            foreach (Transform transform in masterChildren)
            {
                // A destroyed parent takes its children with it at the end of the frame, so after a yield they read as null.
                if (spreadOverFrames && ModServices.FrameBudget.Exceeded(PREPARE_FRAME_BUDGET_MILLISECONDS))
                {
                    PerfProbe.Step("strip-objects", stripStart);
                    yield return null;
                    if (instance.MasterInterior == null) yield break;
                    stripStart = PerfProbe.Begin();
                }
                StripCloneObject(transform, destroySet, disableSet, darkModeProtectedFromDestroy, instance, ref lightingManagerParts, ref keptForLightingManagers, darkMode);
            }

            if (keptForLightingManagers > 0)
                ModLogger.Info($"[LIGHT-KEEP] {instance.Config.ResolvedInstanceId}: {keptForLightingManagers} objects on the destroy list were switched off instead, because the room's lighting manager uses them.");

            PerfProbe.Step("strip-objects", stripStart);
            if (spreadOverFrames)
            {
                yield return null;
                if (instance.MasterInterior == null) yield break;
            }
            stripStart = PerfProbe.Begin();

            ScopeCloneProbesAndLights(instance);

            RemoveStrayCamerasAndListeners(instance);

            PerfProbe.Step("strip-lights-cameras", stripStart);
            if (spreadOverFrames)
            {
                yield return null;
                if (instance.MasterInterior == null) yield break;
            }
            stripStart = PerfProbe.Begin();

            HideCloneCollisionHelpers(instance);

            if (spreadOverFrames)
            {
                yield return null;
                if (instance.MasterInterior == null) yield break;
            }

            // Enable the interior lighting managers that arrive disabled in dark mode, after the Destroy/Disable steps so they are not closed again.
            LightingModeSwitch.ApplyLightingMode(instance, darkMode);
        }

        // Removes, switches off or keeps one object of the clone, following the config's lists.
        private static void StripCloneObject(Transform transform, HashSet<string> destroySet, HashSet<string> disableSet, HashSet<string> darkModeProtectedFromDestroy, SeamlessInteriorInstance instance, ref List<Transform> lightingManagerParts, ref int keptForLightingManagers, bool darkMode)
        {
            if (transform == null || transform.gameObject == null) return;

            string transformName = transform.name;

            // Light shafts: no need to list them in a config, they are removed mod-wide.
            if (s_LightShaftObjects.Contains(transformName) || s_LightShaftObjects.Contains(WithoutCopyNumber(transformName)))
            {
                // Light shaft objects are never destroyed, only deactivated: destroying them leaves gimbles calling SetPropertyBlock on destroyed renderers every frame.
                transform.gameObject.SetActive(false);
                return;
            }

            // Exact name match, so "OBJ_TrailerWindow" does not also match its parent "OBJ_TrailerWindow_Prefab".
            bool shouldDestroy = destroySet.Contains(transformName);

            // The dark-mode lighting objects are kept in BOTH modes and switched by
            // LightingModeSwitch.ApplyLightingMode, so F8 can change mode live.
            if ((shouldDestroy || disableSet.Contains(transformName)) && darkModeProtectedFromDestroy.Contains(transformName))
            {
                instance.DarkOnlyObjects.Add(transform.gameObject);
                instance.DarkOnlyWasActive.Add(transform.gameObject.activeSelf);
                return;
            }

            // Light containers such as WindowLight / WindowLightGroup are emptied, never
            // destroyed, in either mode. See StripLightContainer for why.
            if (shouldDestroy && s_DarkModeLightContainers.Contains(transformName))
            {
                StripLightContainer(transform.gameObject);
                shouldDestroy = false;
            }

            if (shouldDestroy)
            {
                // Anything a lighting manager still uses is switched off, never destroyed, in every building, because destroyed entries make the manager throw every frame.
                if (LightingManagersUse(transform, ref lightingManagerParts, instance))
                {
                    transform.gameObject.SetActive(false);
                    keptForLightingManagers++;
                    return;
                }

                UnityEngine.Object.Destroy(transform.gameObject);
                return;
            }

            // Is this object's name in the config's Disable list?
            bool shouldDisable = disableSet.Contains(transformName);

            // Protected objects are not disabled in dark mode either (the FarmHouse basement's DarkLightingManager_Prefab would lose all its lighting).
            if (shouldDisable && darkMode && darkModeProtectedFromDestroy.Contains(transformName))
                shouldDisable = false;

            if (shouldDisable)
            {
                transform.gameObject.SetActive(false);
            }
        }

        // Keeps reflection probes for dark mode only, removes directional lights and caps big point lights.
        private static void ScopeCloneProbesAndLights(SeamlessInteriorInstance instance)
        {
            // Reflection probes are kept in both modes, scoped so they cannot reach the outside;
            // LightingModeSwitch.ApplyLightingMode switches them on only in dark mode. LightProbeGroups stay too.
            foreach (var probe in instance.MasterInterior.GetComponentsInChildren<ReflectionProbe>(true))
            {
                if (probe == null) continue;
                probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Custom;
                probe.boxProjection = true;
                probe.importance = 0;
                instance.DarkOnlyProbes.Add(probe);
            }

            var allLights = instance.MasterInterior.GetComponentsInChildren<Light>(true);
            foreach (var light in allLights)
            {
                if (light == null) continue;

                // 1. The fake sun/moon (Directional) inside interior scenes breaks the whole
                // outdoor map. It must go in BOTH modes - a directional light is global.
                if (light.type == LightType.Directional)
                {
                    UnityEngine.Object.Destroy(light.gameObject);
                    continue;
                }

                // 2. Big point lights spill through the walls: off in outdoor mode, capped at
                // 25 m in dark mode (LightingModeSwitch.ApplyLightingMode).
                if (light.type == LightType.Point && light.range > 15f)
                {
                    if (light.range > 25f) light.range = 25f;
                    instance.BigPointLights.Add(light);
                    instance.BigPointLightWasEnabled.Add(light.enabled);
                }
            }
        }

        // Removes the clone's cameras and audio listeners.
        private static void RemoveStrayCamerasAndListeners(SeamlessInteriorInstance instance)
        {
            // A stray scene camera (HuntingLodgeA's Root/Art/Geo/Camera) takes over the screen. A RenderTextureGrabber's
            var textureCameras = new HashSet<int>();
            foreach (var grabber in instance.MasterInterior.GetComponentsInChildren<RenderTextureGrabber>(true))
                if (grabber != null && grabber.m_Camera != null) textureCameras.Add(grabber.m_Camera.GetInstanceID());
            foreach (var camera in instance.MasterInterior.GetComponentsInChildren<Camera>(true))
                if (camera != null && !textureCameras.Contains(camera.GetInstanceID())) UnityEngine.Object.Destroy(camera);
            foreach (var listener in instance.MasterInterior.GetComponentsInChildren<AudioListener>(true))
                if (listener != null) UnityEngine.Object.Destroy(listener);
        }

        // Un-batches the clone's renderers and hides its collision-only geometry.
        private static void HideCloneCollisionHelpers(SeamlessInteriorInstance instance)
        {
            // Static batching fix and collision-only geometry: hides renderers on the collision-only layer or wearing Unity's Default-Material, which show as white shapes in the outdoor scene.
            int collideOnlyHidden = 0;
            foreach (var meshRenderer in instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (meshRenderer == null) continue;

                if (meshRenderer.gameObject.isStatic)
                {
                    meshRenderer.gameObject.isStatic = false;
                }

                if (!meshRenderer.enabled) continue;

                var material = meshRenderer.sharedMaterial;
                bool unauthored = material == null || material.name.StartsWith(UNAUTHORED_MATERIAL);
                if (unauthored || meshRenderer.gameObject.layer == COLLIDE_ONLY_LAYER)
                {
                    meshRenderer.enabled = false;
                    collideOnlyHidden++;
                }
            }
            if (collideOnlyHidden > 0)
            {
                ModLogger.Info($"[CLONE-HIDE] {instance.Config.ResolvedInstanceId}: {collideOnlyHidden} collision helpers that were never meant to be seen were hidden, which is what an interior scene's own camera does with them.");
            }
        }

        // Places the clone exactly on top of its exterior shell (position, rotation, scale).
        internal static void AlignWithExteriorShell(SeamlessInteriorInstance instance)
        {
            long stepStart = PerfProbe.Begin();
            // There can be several shells with the same name. Find them all and match the
            // one closest to FallbackPosition.
            instance.ExteriorShell = FindClosestShell(instance.Config.ExteriorShellPrefabName, instance.Config.FallbackPosition);

            if (instance.ExteriorShell == null && !string.IsNullOrEmpty(instance.Config.ExteriorShellPrefabName))
            {
                // Fallback: any object whose name contains InteriorSceneBaseName + "Prefab"; none for a sub-interior without a shell.
                var fallbackCandidates = new List<GameObject>();
                ModServices.SceneObjectIndex.CollectByContainsBoth(instance.Config.InteriorSceneBaseName, "Prefab", fallbackCandidates);

                float bestDistance = float.MaxValue;
                foreach (var gameObject in fallbackCandidates)
                {
                    if (gameObject == null || !gameObject.activeInHierarchy) continue;
                    // Never a piece of a clone (its window glow or lighting prefab) or another building's shell.
                    if (IsUnderAnyCloneOrClaimedShell(gameObject.transform)) continue;
                    float distance = Vector3.Distance(gameObject.transform.position, instance.Config.FallbackPosition);
                    if (distance <= SHELL_MATCH_MAXIMUM_DISTANCE && distance < bestDistance)
                    {
                        bestDistance = distance;
                        instance.ExteriorShell = gameObject;
                    }
                }
            }

            stepStart = PerfProbe.Step("align-shell-search", stepStart);

            // Even with a shell found, an exact position from the config wins when requested.
            Vector3 targetPosition;

            if (instance.Config.ForceExactPosition || instance.ExteriorShell == null)
            {
                targetPosition = instance.Config.FallbackPosition;
                targetPosition.y += instance.Config.YOffset;

                if (ModLogger.IsVerbose) ModLogger.Info($"[DEBUG-SHELL] Using the Fallback/Exact position for {instance.Config.InteriorSceneBaseName}: {targetPosition}");
            }
            else
            {
                targetPosition = instance.ExteriorShell.transform.position;
                targetPosition.y += instance.Config.YOffset;

                if (ModLogger.IsVerbose) ModLogger.Info($"[DEBUG-SHELL] {instance.Config.InteriorSceneBaseName} ExteriorShell found. Target: {targetPosition}");
            }

            // Parked buildings stand ParkOffset away from their shell; applied last so a zero offset reproduces the original placement.
            targetPosition += instance.Config.ParkOffset;

            instance.MasterInterior.transform.position = targetPosition;

            if (instance.ExteriorShell != null && !instance.Config.ForceExactPosition)
            {
                instance.MasterInterior.transform.rotation = instance.ExteriorShell.transform.rotation * Quaternion.Euler(instance.Config.RotationOffset);
            }
            else
            {
                instance.MasterInterior.transform.rotation = Quaternion.Euler(instance.Config.RotationOffset);
            }

            // A parked room loads at its own size: the config's ScaleAdjustment only applies to rooms standing inside their building.
            instance.MasterInterior.transform.localScale = instance.Config.IsParked ? Vector3.one : instance.Config.ScaleAdjustment;

            stepStart = PerfProbe.Step("align-place", stepStart);

            // Last, because it reads the room's windows where the lines above have just put them.
            ParkedRoomYaw.TurnParkedRoomToShell(instance);
            PerfProbe.Step("align-turn-room", stepStart);
        }

        // Builds an invisible wall around the interior: keeps the player from walking out
        // through the clone's outer edge, and carves the NavMesh so wildlife stays out.
        internal static void SetupSolidPerimeter(SeamlessInteriorInstance instance, Bounds localBounds)
        {
            if (instance.MasterInterior == null) return;

            GameObject solidPerimeter = new GameObject("SolidPerimeter_Blocker");
            solidPerimeter.transform.SetParent(instance.MasterInterior.transform, false);
            solidPerimeter.transform.localPosition = Vector3.zero;
            solidPerimeter.transform.localRotation = Quaternion.identity;
            solidPerimeter.layer = LayerMask.NameToLayer("NPC");

            float wallThickness = 0.5f;   // wall thickness

            BoxCollider wallFront = solidPerimeter.AddComponent<BoxCollider>();
            wallFront.center = new Vector3(localBounds.center.x, localBounds.center.y, localBounds.max.z + (wallThickness / 2f));
            wallFront.size = new Vector3(localBounds.size.x, localBounds.size.y, wallThickness);

            BoxCollider wallBack = solidPerimeter.AddComponent<BoxCollider>();
            wallBack.center = new Vector3(localBounds.center.x, localBounds.center.y, localBounds.min.z - (wallThickness / 2f));
            wallBack.size = new Vector3(localBounds.size.x, localBounds.size.y, wallThickness);

            // The side walls are lengthened by wT on each end so the corners have no gaps.
            BoxCollider wallRight = solidPerimeter.AddComponent<BoxCollider>();
            wallRight.center = new Vector3(localBounds.max.x + (wallThickness / 2f), localBounds.center.y, localBounds.center.z);
            wallRight.size = new Vector3(wallThickness, localBounds.size.y, localBounds.size.z + (wallThickness * 2));

            BoxCollider wallLeft = solidPerimeter.AddComponent<BoxCollider>();
            wallLeft.center = new Vector3(localBounds.min.x - (wallThickness / 2f), localBounds.center.y, localBounds.center.z);
            wallLeft.size = new Vector3(wallThickness, localBounds.size.y, localBounds.size.z + (wallThickness * 2));

            UnityEngine.AI.NavMeshObstacle navMeshObstacle = solidPerimeter.AddComponent<UnityEngine.AI.NavMeshObstacle>();
            navMeshObstacle.shape = UnityEngine.AI.NavMeshObstacleShape.Box;
            navMeshObstacle.center = localBounds.center;
            navMeshObstacle.size = localBounds.size;
            navMeshObstacle.carving = true;
        }

        // Lightmap-stripped material copies keyed by source InstanceID, so renderers sharing a material share one copy and batching survives.
        private static readonly Dictionary<int, Material> s_StrippedMaterialCache = new Dictionary<int, Material>();

        internal static void PruneStrippedMaterialCache()
        {
            if (s_StrippedMaterialCache.Count == 0) return;

            var dead = new List<int>();
            foreach (var pair in s_StrippedMaterialCache)
                if (pair.Value == null) dead.Add(pair.Key);

            foreach (int unityId in dead) s_StrippedMaterialCache.Remove(unityId);
        }

        private static Material GetLightmapStrippedMaterial(Material source)
        {
            int unityId = source.GetInstanceID();

            Material cached;
            if (s_StrippedMaterialCache.TryGetValue(unityId, out cached) && cached != null)
                return cached;

            Material copy = UnityEngine.Object.Instantiate(source);
            copy.DisableKeyword("LIGHTMAP_ON");
            s_StrippedMaterialCache[unityId] = copy;
            return copy;
        }

        // Removes the interior's baked lighting so it is lit by the outside world instead.
        internal static void StripBakedLightmaps(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            // Every lightmapped renderer is recorded with its baked look and its stripped look; ApplyLightmapMode picks one, and recording happens once per clone.
            if (instance.LightmappedRenderers.Count > 0) { ApplyLightmapMode(instance, SeamlessInteriorsMod.IsDarkAtmosphereMode); return; }

            Renderer[] allRenderersAfter = ModServices.InteriorScan.Renderers(instance.MasterInterior);
            foreach (var renderer in allRenderersAfter)
            {
                if (renderer == null) continue;
                int index = renderer.lightmapIndex;
                if (index < 0 || index >= 65534) continue;

                Material[] materials = renderer.sharedMaterials;
                Material[] stripped = new Material[materials.Length];
                bool swap = false;
                for (int innerIndex = 0; innerIndex < materials.Length; innerIndex++)
                {
                    stripped[innerIndex] = materials[innerIndex];
                    if (materials[innerIndex] != null && materials[innerIndex].IsKeywordEnabled("LIGHTMAP_ON"))
                    {
                        stripped[innerIndex] = GetLightmapStrippedMaterial(materials[innerIndex]);
                        swap = true;
                    }
                }

                instance.LightmappedRenderers.Add(new LightmappedRenderer
                {
                    Renderer = renderer, Index = index, Baked = materials, Stripped = swap ? stripped : null
                });
            }

            ApplyLightmapMode(instance, SeamlessInteriorsMod.IsDarkAtmosphereMode);
        }

        internal static void ApplyLightmapMode(SeamlessInteriorInstance instance, bool dark)
        {
            foreach (var lightmappedRenderer in instance.LightmappedRenderers)
            {
                Renderer renderer = lightmappedRenderer.Renderer;
                if (renderer == null) continue;
                renderer.lightmapIndex = dark ? lightmappedRenderer.Index : -1;
                if (lightmappedRenderer.Stripped == null) continue;

                // Slot by slot, and only where our own material still sits: window/frost code may
                // have put its own material on a slot since, and that one is left alone.
                Material[] current = renderer.sharedMaterials;
                Material[] from = dark ? lightmappedRenderer.Stripped : lightmappedRenderer.Baked;
                Material[] targetMaterials = dark ? lightmappedRenderer.Baked : lightmappedRenderer.Stripped;
                bool changed = false;
                for (int innerIndex = 0; innerIndex < current.Length && innerIndex < from.Length; innerIndex++)
                {
                    if (current[innerIndex] == from[innerIndex] && from[innerIndex] != targetMaterials[innerIndex]) { current[innerIndex] = targetMaterials[innerIndex]; changed = true; }
                }
                if (changed) renderer.sharedMaterials = current;
            }
        }

        // Makes the game recompute its global lighting/environment after the clones have
        // been added, and revives the aurora electrolizers inside them.
        internal static void UpdateGlobalEnvironment(SeamlessInteriorInstance instance)
        {
            // Back up the outdoor lightmaps - ForceOutdoorEnvironment and DynamicGI can
            // corrupt them, which the player sees as a "colour flicker".
            var cachedLightmaps = UnityEngine.LightmapSettings.lightmaps;
            var cachedLightProbes = UnityEngine.LightmapSettings.lightProbes;

            Weather finalWeather = GameManager.GetWeatherComponent();
            if (finalWeather != null) finalWeather.ForceOutdoorEnvironment();
            // It also set the outdoor player capsule; a player inside a building keeps the indoor one.
            IndoorMovement.TickIndoorPlayerCapsule();

            LightingManager.m_LevelLoadComplete = true;
            LightingManager.OnLevelLoadComplete();
            LightingManager.SetLightingStrengthDefault();

            // With the screen open it showed as a blue tint for a frame or two until the game rewrote the ambient probe itself.
            if (SeamlessInteriorsMod.s_ScreenHeldBlack) UnityEngine.DynamicGI.UpdateEnvironment();

            // Restore the lightmaps - the outdoor ones must survive in both modes.
            UnityEngine.LightmapSettings.lightmaps = cachedLightmaps;
            UnityEngine.LightmapSettings.lightProbes = cachedLightProbes;

            if (instance.MasterInterior != null)
            {
                // Aurora electrolizers register from Awake/OnEnable, which a clone kept inactive has not run, so they are prepared and registered by hand.
                var electrolizers = instance.MasterInterior.GetComponentsInChildren<Il2CppTLD.ModularElectrolizer.AuroraModularElectrolizer>(true);
                int failed = 0;
                string firstError = null;
                foreach (var electrolizer in electrolizers)
                {
                    if (electrolizer == null) continue;

                    try
                    {
                        PrepareCloneElectrolizer(electrolizer);
                    }
                    catch (System.Exception exception)
                    {
                        if (failed++ == 0) firstError = electrolizer.gameObject.name + ": " + exception.Message;
                    }
                }

                if (failed > 0)
                    ModLogger.Warning($"[ELECTROLIZER] {instance.Config.ResolvedInstanceId}: {failed} electrolizers could not be prepared and were not registered with the aurora system. First error: {firstError}");
            }
        }

        // AuroraModularElectrolizer.Initialize (private) looked up by name, since a metadata token only names the same method in one game build.
        private static System.IntPtr s_ElectrolizerInitialize = System.IntPtr.Zero;
        private static bool s_ElectrolizerInitializeResolved = false;

        private static void PrepareCloneElectrolizer(Il2CppTLD.ModularElectrolizer.AuroraModularElectrolizer electrolizer)
        {
            // Awake creates the property block the emissives use; on a clone that never ran Awake, Initialize would throw, so the block is created first.
            if (electrolizer.m_EmissivePropertyBlock == null)
                electrolizer.m_EmissivePropertyBlock = new UnityEngine.MaterialPropertyBlock();

            if (!electrolizer.m_IsInitialized)
            {
                if (!s_ElectrolizerInitializeResolved)
                {
                    s_ElectrolizerInitializeResolved = true;
                    s_ElectrolizerInitialize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_method_from_name(
                        Il2CppInterop.Runtime.Il2CppClassPointerStore<Il2CppTLD.ModularElectrolizer.AuroraModularElectrolizer>.NativeClassPtr,
                        "Initialize", 0);
                    if (s_ElectrolizerInitialize == System.IntPtr.Zero)
                        ModLogger.Warning("[ELECTROLIZER] AuroraModularElectrolizer.Initialize was not found; electrolizers in cloned buildings that were never started will not be registered with the aurora system.");
                }

                if (s_ElectrolizerInitialize == System.IntPtr.Zero) return;

                System.IntPtr exceptionPointer = System.IntPtr.Zero;
                unsafe
                {
                    Il2CppInterop.Runtime.IL2CPP.il2cpp_runtime_invoke(s_ElectrolizerInitialize, electrolizer.Pointer, (void**)0, ref exceptionPointer);
                }
                Il2CppInterop.Runtime.Il2CppException.RaiseExceptionIfNecessary(exceptionPointer);
            }

            // Initialize sets this as its last step: still false means it did not finish, and the
            // electrolizer would fail in the aurora update.
            if (!electrolizer.m_IsInitialized) return;

            Il2Cpp.AuroraManager.RegisterAuroraElectrolizer(electrolizer);
            electrolizer.m_HasStopped = false;
        }

        private static List<Bounds> ComputeInteriorSubBounds(GameObject root, float cellSize = 2.0f, float radius = 30f)
        {
            Renderer[] renderers = ModServices.InteriorScan.Renderers(root);
            Transform rootTransform = root.transform;

            // Step 1: collect the local-space centres of the filtered renderers; world bounds and grid cell are computed once and stored.
            var valid = new List<RendererCell>(renderers.Length);
            foreach (var renderer in renderers)
            {
                // Shadow casters and oversized/far-off renderers would blow up the bounds.
                if (renderer == null || renderer.gameObject.name.Contains("Shadow_Caster")) continue;
                Bounds worldBounds = renderer.bounds;
                if (worldBounds.size.x > 40f || worldBounds.size.y > 40f || worldBounds.size.z > 40f) continue;
                Vector3 localCenter = rootTransform.InverseTransformPoint(worldBounds.center);
                if (Mathf.Abs(localCenter.x) > radius || Mathf.Abs(localCenter.y) > radius || Mathf.Abs(localCenter.z) > radius) continue;

                RendererCell rendererCell;
                rendererCell.world = worldBounds;
                rendererCell.GridX = Mathf.FloorToInt(localCenter.x / cellSize);
                rendererCell.GridZ = Mathf.FloorToInt(localCenter.z / cellSize);
                valid.Add(rendererCell);
            }

            if (valid.Count == 0)
                return new List<Bounds> { new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f)) };

            // 2. Find the grid extents.
            int gridMinimumX = int.MaxValue, gridMaximumX = int.MinValue;
            int gridMinimumZ = int.MaxValue, gridMaximumZ = int.MinValue;
            var occupiedCells = new HashSet<long>(); // hashed as gx * 100000 + gz

            for (int index = 0; index < valid.Count; index++)
            {
                int cellX = valid[index].GridX;
                int cellZ = valid[index].GridZ;
                occupiedCells.Add((long)cellX * 100000L + cellZ);
                if (cellX < gridMinimumX) gridMinimumX = cellX;
                if (cellX > gridMaximumX) gridMaximumX = cellX;
                if (cellZ < gridMinimumZ) gridMinimumZ = cellZ;
                if (cellZ > gridMaximumZ) gridMaximumZ = cellZ;
            }

            // 3. Build a 2D bool grid.
            int width = gridMaximumX - gridMinimumX + 1;
            int height = gridMaximumZ - gridMinimumZ + 1;
            bool[,] grid = new bool[width, height];
            bool[,] used = new bool[width, height];

            for (int columnIndex = 0; columnIndex < width; columnIndex++)
            {
                for (int rowIndex = 0; rowIndex < height; rowIndex++)
                {
                    grid[columnIndex, rowIndex] = occupiedCells.Contains((long)(gridMinimumX + columnIndex) * 100000L + (gridMinimumZ + rowIndex));
                }
            }

            List<System.Tuple<int, int, int, int>> rectangles = DecomposeIntoRectangles(width, height, grid, used, gridMinimumX, gridMinimumZ);

            List<Bounds> subBounds = MeasureRectangleBounds(occupiedCells, rectangles, valid, rootTransform);

            // 6. Merge rectangles that are tiny and overlap a large neighbour.
            // (Greedy decomposition can produce needless small fragments.)
            subBounds = MergeSmallBounds(subBounds);

            // Fallback when no region was found at all.
            if (subBounds.Count == 0)
                subBounds.Add(new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f)));

            return subBounds;
        }

        // Splits the occupied grid cells into as few rectangles as a greedy pass finds.
        private static List<System.Tuple<int, int, int, int>> DecomposeIntoRectangles(int width, int height, bool[,] grid, bool[,] used, int gridMinimumX, int gridMinimumZ)
        {
            // 4. Greedy rectangle decomposition: split the occupied cells into maximal rectangles.
            var rectangles = new List<System.Tuple<int, int, int, int>>(); // x0, z0, x1, z1 (inclusive)

            for (int columnIndex = 0; columnIndex < width; columnIndex++)
            {
                for (int rowIndex = 0; rowIndex < height; rowIndex++)
                {
                    if (!grid[columnIndex, rowIndex] || used[columnIndex, rowIndex]) continue;

                    // Extend to the right from this cell.
                    int maximumX = columnIndex;
                    while (maximumX + 1 < width && grid[maximumX + 1, rowIndex] && !used[maximumX + 1, rowIndex])
                        maximumX++;

                    // Then extend downwards, but only while the whole row is free.
                    int maximumZ = rowIndex;
                    bool canExtendZ = true;
                    while (canExtendZ && maximumZ + 1 < height)
                    {
                        for (int extensionColumn = columnIndex; extensionColumn <= maximumX; extensionColumn++)
                        {
                            if (!grid[extensionColumn, maximumZ + 1] || used[extensionColumn, maximumZ + 1])
                            {
                                canExtendZ = false;
                                break;
                            }
                        }
                        if (canExtendZ) maximumZ++;
                    }

                    // Mark the cells as consumed.
                    for (int cellColumn = columnIndex; cellColumn <= maximumX; cellColumn++)
                        for (int cellRow = rowIndex; cellRow <= maximumZ; cellRow++)
                            used[cellColumn, cellRow] = true;

                    rectangles.Add(new System.Tuple<int, int, int, int>(gridMinimumX + columnIndex, gridMinimumZ + rowIndex, gridMinimumX + maximumX, gridMinimumZ + maximumZ));
                }
            }
            return rectangles;
        }

        // Tight local bounds around the renderers of each rectangle, dropping nearly empty ones.
        private static List<Bounds> MeasureRectangleBounds(HashSet<long> occupiedCells, List<System.Tuple<int, int, int, int>> rectangles, List<RendererCell> valid, Transform rootTransform)
        {
            // Step 5: tight bounds per rectangle from a cell-to-rectangle map, walking the renderer list once instead of once per rectangle.
            var cellToRectangle = new Dictionary<long, int>(occupiedCells.Count);
            for (int rectangleIndex = 0; rectangleIndex < rectangles.Count; rectangleIndex++)
            {
                var rectangle = rectangles[rectangleIndex];
                for (int cellColumn = rectangle.Item1; cellColumn <= rectangle.Item3; cellColumn++)
                    for (int cellRow = rectangle.Item2; cellRow <= rectangle.Item4; cellRow++)
                        cellToRectangle[(long)cellColumn * 100000L + cellRow] = rectangleIndex;
            }

            int rectangleCount = rectangles.Count;
            var rectangleMinimumCorners = new Vector3[rectangleCount];
            var rectangleMaximumCorners = new Vector3[rectangleCount];
            var rectangleHits = new int[rectangleCount];

            for (int rectangleIndex = 0; rectangleIndex < rectangleCount; rectangleIndex++)
            {
                rectangleMinimumCorners[rectangleIndex] = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                rectangleMaximumCorners[rectangleIndex] = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            }

            for (int index = 0; index < valid.Count; index++)
            {
                RendererCell rendererCell = valid[index];

                int rectangleIndex;
                if (!cellToRectangle.TryGetValue((long)rendererCell.GridX * 100000L + rendererCell.GridZ, out rectangleIndex)) continue;

                Vector3 cellCenter = rendererCell.world.center;
                Vector3 cellExtents = rendererCell.world.extents;

                // The eight world corners are converted to local space, since the clone can
                // be rotated relative to the world.
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = cellCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? cellExtents.x : -cellExtents.x,
                        ((deepIndex & 2) == 0) ? cellExtents.y : -cellExtents.y,
                        ((deepIndex & 4) == 0) ? cellExtents.z : -cellExtents.z);

                    Vector3 local = rootTransform.InverseTransformPoint(corner);
                    rectangleMinimumCorners[rectangleIndex] = Vector3.Min(rectangleMinimumCorners[rectangleIndex], local);
                    rectangleMaximumCorners[rectangleIndex] = Vector3.Max(rectangleMaximumCorners[rectangleIndex], local);
                }

                rectangleHits[rectangleIndex]++;
            }

            var subBounds = new List<Bounds>();
            for (int rectangleIndex = 0; rectangleIndex < rectangleCount; rectangleIndex++)
            {
                // Skip rectangles with very few renderers (noise filter).
                if (rectangleHits[rectangleIndex] < 3) continue;

                Vector3 size = rectangleMaximumCorners[rectangleIndex] - rectangleMinimumCorners[rectangleIndex];
                if (size.x < 1f || size.z < 1f) continue;

                Bounds regionBounds = new Bounds();
                regionBounds.SetMinMax(rectangleMinimumCorners[rectangleIndex], rectangleMaximumCorners[rectangleIndex]);
                subBounds.Add(regionBounds);
            }
            return subBounds;
        }

        private static List<Bounds> MergeSmallBounds(List<Bounds> bounds, float minimumVolume = 8f)
        {
            if (bounds.Count <= 1) return bounds;

            var merged = new bool[bounds.Count];

            for (int index = 0; index < bounds.Count; index++)
            {
                if (merged[index]) continue;

                Bounds currentBounds = bounds[index];
                float vol = currentBounds.size.x * currentBounds.size.y * currentBounds.size.z;

                if (vol < minimumVolume)
                {
                    // Find the closest remaining neighbour and merge into it.
                    float minimumDistance = float.MaxValue;
                    int closestIndex = -1;

                    for (int innerIndex = 0; innerIndex < bounds.Count; innerIndex++)
                    {
                        if (index == innerIndex || merged[innerIndex]) continue;
                        float distance = Vector3.Distance(currentBounds.center, bounds[innerIndex].center);
                        if (distance < minimumDistance) { minimumDistance = distance; closestIndex = innerIndex; }
                    }

                    if (closestIndex >= 0)
                    {
                        Bounds target = bounds[closestIndex];
                        target.Encapsulate(currentBounds);
                        bounds[closestIndex] = target;
                        merged[index] = true;
                    }
                }
            }

            var result = new List<Bounds>();
            for (int index = 0; index < bounds.Count; index++)
            {
                if (!merged[index]) result.Add(bounds[index]);
            }
            return result;
        }

        // No single interior mesh piece is legitimately bigger than this. A renderer that
        // is - a skybox proxy, a backdrop, a stray effect - would swallow the whole answer.
        private const float PREFAB_BOUNDS_OUTLIER_SIZE = 40f;

        // The clone's own bounding box in local space from mesh bounds, a blunter measure than ComputeInteriorSubBounds, which covers the whole building for weather kill volumes.
        public static bool TryComputePrefabLocalBounds(GameObject root, out Bounds localBounds,
                                                       out int meshesUsed, out int meshesSkipped)
        {
            localBounds = default;
            meshesUsed = 0;
            meshesSkipped = 0;
            if (root == null) return false;

            Transform rootTransform = root.transform;
            Matrix4x4 worldToLocal = rootTransform.worldToLocalMatrix;

            Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maximumCorner = new Vector3(float.MinValue, float.MinValue, float.MinValue);

            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            foreach (var meshFilter in filters)
            {
                if (meshFilter == null) continue;

                // Shadow-only duplicates of real geometry; they add nothing and some are
                // deliberately oversized.
                if (meshFilter.gameObject.name.Contains("Shadow_Caster")) { meshesSkipped++; continue; }

                var mesh = meshFilter.sharedMesh;
                if (mesh == null) { meshesSkipped++; continue; }

                Bounds meshBounds = mesh.bounds;
                Matrix4x4 localToWorld = meshFilter.transform.localToWorldMatrix;

                Vector3 meshCenter = meshBounds.center;
                Vector3 meshExtents = meshBounds.extents;

                // All eight corners, because the piece can sit at any rotation relative to the clone root; world bounds first for the outlier test.
                Vector3 worldMinimum = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 worldMaximum = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = meshCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? meshExtents.x : -meshExtents.x,
                        ((deepIndex & 2) == 0) ? meshExtents.y : -meshExtents.y,
                        ((deepIndex & 4) == 0) ? meshExtents.z : -meshExtents.z);

                    Vector3 world = localToWorld.MultiplyPoint3x4(corner);
                    worldMinimum = Vector3.Min(worldMinimum, world);
                    worldMaximum = Vector3.Max(worldMaximum, world);
                }

                // Reject outliers on their real world size, with scale and rotation applied.
                Vector3 worldSize = worldMaximum - worldMinimum;
                if (worldSize.x > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.y > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.z > PREFAB_BOUNDS_OUTLIER_SIZE)
                {
                    meshesSkipped++;
                    continue;
                }

                // Accumulate from the mesh corners rather than the world box, which would loosen the bounds on every rotated child.
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = meshCenter + new Vector3(
                        ((deepIndex & 1) == 0) ? meshExtents.x : -meshExtents.x,
                        ((deepIndex & 2) == 0) ? meshExtents.y : -meshExtents.y,
                        ((deepIndex & 4) == 0) ? meshExtents.z : -meshExtents.z);

                    Vector3 local = worldToLocal.MultiplyPoint3x4(localToWorld.MultiplyPoint3x4(corner));
                    minimumCorner = Vector3.Min(minimumCorner, local);
                    maximumCorner = Vector3.Max(maximumCorner, local);
                }

                meshesUsed++;
            }

            if (meshesUsed == 0) return false;

            localBounds = new Bounds();
            localBounds.SetMinMax(minimumCorner, maximumCorner);
            return true;
        }

        // The old ComputeLocalInteriorBounds, kept for compatibility.
        // It now returns the combined version of ComputeInteriorSubBounds.
        public static Bounds ComputeLocalInteriorBounds(GameObject root, float radius = 30f)
        {
            var subs = ComputeInteriorSubBounds(root, 2.0f, radius);
            if (subs.Count == 0) return new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f));
            Bounds combined = subs[0];
            for (int index = 1; index < subs.Count; index++)
                combined.Encapsulate(subs[index]);
            return combined;
        }

        // Further than this, the shell is another building's: with a house burned in this save
        // (RandomBurnedHouses), its door used to lead into this clone. Real shells sit within ~4m.
        private const float SHELL_MATCH_MAXIMUM_DISTANCE = 10f;

        // The game switches the RandomBurnedHouses groups 1-3 s after their RandomSpawnObject starts,
        // which can be after AlignWithExteriorShell ran: re-match shells left in a group it turned off.
        private static void RevalidateExteriorShells()
        {
            ModServices.SceneObjectIndex.Invalidate();
            try
            {
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                    RevalidateExteriorShell(instance, "end of load");
            }
            finally
            {
                ModServices.SceneObjectIndex.Invalidate();
            }
        }

        // When the groups switch varies per load, often after the load's own revalidation. A parent check
        // every 2 s catches it; the re-match itself runs once per stale shell.
        private const float SHELL_VARIANT_CHECK_INTERVAL = 2f;
        private static float s_NextShellVariantCheck;

        public static void TickShellVariantGuard()
        {
            float now = Time.realtimeSinceStartup;
            if (now < s_NextShellVariantCheck) return;
            s_NextShellVariantCheck = now + SHELL_VARIANT_CHECK_INTERVAL;
            if (SeamlessInteriorsMod.s_ScreenHeldBlack || ModServices.SceneScan.InLoadPhase) return;

            bool stale = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.RunCompleted && IsShellInDisabledVariant(instance.ExteriorShell)) { stale = true; break; }
            }
            if (!stale) return;

            // A load window for the duration: one renderer scan shared by every hide list rebuilt here.
            ModServices.SceneScan.SetLoadPhase(true);
            try { RevalidateExteriorShells(); }
            finally { ModServices.SceneScan.SetLoadPhase(false); }
        }

        // Is this shell in a variant group the game switched off? (activeSelf false alone is the mod hiding it.)
        private static bool IsShellInDisabledVariant(GameObject shell)
        {
            if (shell == null) return false;
            Transform parent = shell.transform.parent;
            return parent != null && !parent.gameObject.activeInHierarchy;
        }

        internal static bool RevalidateExteriorShell(SeamlessInteriorInstance instance, string reason)
        {
            if (instance == null || !instance.RunCompleted || instance.MasterInterior == null) return false;
            if (string.IsNullOrEmpty(instance.Config.ExteriorShellPrefabName)) return false;

            // Parked clones of other regions have no shell to look for.
            if (VanillaView.RealSceneName(instance.MasterInterior.scene) != instance.Config.ExteriorSceneName) return false;

            // No shell stays no shell: the groups are only ever switched off during a load.
            GameObject old = instance.ExteriorShell;
            if (!IsShellInDisabledVariant(old)) return false;

            instance.ExteriorShell = null;
            GameObject found = FindClosestShell(instance.Config.ExteriorShellPrefabName, instance.Config.FallbackPosition);
            if (found == null)
            {
                // Burned in this save: no shell, as if it had never matched. Undo the mod's hiding of the old one.
                if (!old.activeSelf) old.SetActive(true);
                ModLogger.Info($"[SHELL-MATCH] {instance.Config.ResolvedInstanceId}: the shell was in a switched-off variant group ('{old.transform.parent.name}'), this save has no building there - the shell was let go ({reason}).");
                return true;
            }

            bool inside = PlayerLocation.PlayerInteriorId == instance.Config.ResolvedInstanceId;

            // Give the old one back the state the scene had; the mod may have hidden it.
            if (old != null && !old.activeSelf) old.SetActive(true);
            instance.ExteriorShell = found;
            found.SetActive(!inside);

            // The hide list was built around the wrong shell, so the real one's walls are in it.
            // Its inside test needs the clone's colliders, as in SaveData.IsPositionInsideFull.
            bool wasActive = instance.MasterInterior.activeSelf;
            if (!wasActive) instance.MasterInterior.SetActive(true);
            try
            {
                if (VanillaView.s_Instance != null) AutoResolveOverlappingExternalObjects(instance);
            }
            finally
            {
                if (!wasActive) instance.MasterInterior.SetActive(false);
            }
            Visibility.SyncExternalHiddenObjects();

            ModLogger.Info($"[SHELL-MATCH] {instance.Config.ResolvedInstanceId}: the shell was in a switched-off variant group ('{old.transform.parent.name}'), replaced with the one in '{found.transform.parent.name}' ({reason}).");
            return true;
        }

        // Door-time safety net for a shell that went stale after the load.
        internal static void RevalidateExteriorShellAtDoor(SeamlessInteriorInstance instance)
        {
            if (instance == null || !IsShellInDisabledVariant(instance.ExteriorShell)) return;
            ModServices.SceneObjectIndex.Invalidate();
            try { RevalidateExteriorShell(instance, "entered by the door"); }
            finally { ModServices.SceneObjectIndex.Invalidate(); }
        }

        private static bool IsUnderAnyCloneOrClaimedShell(Transform transform)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.MasterInterior != null && transform.IsChildOf(instance.MasterInterior.transform)) return true;
                if (instance.ExteriorShell != null && transform.IsChildOf(instance.ExteriorShell.transform)) return true;
            }
            return false;
        }

        // Shells that group several buildings under one parent whose pivot stands far off in the region
        // (the mine's three buildings, pivot 1.1 km away): matched by name alone, placed at the room's spot.
        private static readonly HashSet<string> s_ShellGroups = new HashSet<string> { "Mine_Buildings" };

        // Shells whose pivot stands further from the room's spot than SHELL_MATCH_MAX_DISTANCE allows, with
        // their own limit.
        private static readonly Dictionary<string, float> s_ShellMatchFarther = new Dictionary<string, float>
        {
            { "STR_BarnSmallA_Exterior_Prefab", 15f },
        };

        private static bool IsShellGroup(string shellPrefabName)
        {
            return shellPrefabName != null && s_ShellGroups.Contains(shellPrefabName);
        }

        // Where the building stands, for distances: the shell's pivot, or for a group the room's configured spot.
        internal static Vector3 ShellPosition(SeamlessInteriorInstance instance)
        {
            if (instance.Config != null && IsShellGroup(instance.Config.ExteriorShellPrefabName)) return instance.Config.FallbackPosition;
            return instance.ExteriorShell.transform.position;
        }

        // How far the eye is from the building: from the pivot, or for a group from the box round its
        // buildings, so each building's windows are drawn when it is near (the headframe stands 140 m off).
        private static readonly Dictionary<int, Bounds> s_ShellGroupBounds = new Dictionary<int, Bounds>();

        internal static float ShellDistanceFrom(SeamlessInteriorInstance instance, Vector3 eye)
        {
            if (instance.Config == null || !IsShellGroup(instance.Config.ExteriorShellPrefabName))
                return (instance.ExteriorShell.transform.position - eye).magnitude;

            int unityId = instance.ExteriorShell.GetInstanceID();
            Bounds box;
            if (!s_ShellGroupBounds.TryGetValue(unityId, out box))
            {
                bool any = false;
                foreach (var meshRenderer in instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!any) { box = meshRenderer.bounds; any = true; } else box.Encapsulate(meshRenderer.bounds);
                }
                if (!any) box = new Bounds(ShellPosition(instance), Vector3.zero);
                s_ShellGroupBounds[unityId] = box;
            }
            return Mathf.Sqrt(box.SqrDistance(eye));
        }

        private static GameObject FindClosestShell(string shellPrefabName, Vector3 fallbackPosition)
        {
            if (string.IsNullOrEmpty(shellPrefabName)) return null;
            bool group = IsShellGroup(shellPrefabName);
            float limit;
            if (!s_ShellMatchFarther.TryGetValue(shellPrefabName, out limit)) limit = SHELL_MATCH_MAXIMUM_DISTANCE;

            // Collect the shells already claimed by other instances.
            var usedShells = new HashSet<int>();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance.ExteriorShell != null)
                    usedShells.Add(instance.ExteriorShell.GetInstanceID());
            }

            // Exact matches plus prefix matches (there may be a "(Clone)" suffix).
            var candidates = new List<GameObject>();
            ModServices.SceneObjectIndex.CollectByPrefix(shellPrefabName, candidates);

            GameObject best = null;
            float bestDistance = float.MaxValue;

            foreach (var gameObject in candidates)
            {
                if (gameObject == null) continue;
                if (!gameObject.activeInHierarchy) continue; // the name index can predate the variant pick
                if (usedShells.Contains(gameObject.GetInstanceID())) continue; // already in use

                float distance = group ? 0f : Vector3.Distance(gameObject.transform.position, fallbackPosition);
                if (distance <= limit && distance < bestDistance)
                {
                    bestDistance = distance;
                    best = gameObject;
                }
            }

            if (ModLogger.IsVerbose && best != null)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}' -> '{best.name}' pos={best.transform.position} dist={bestDistance:F1} (fallback={fallbackPosition})");
            else if (ModLogger.IsVerbose)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}': no active shell within {SHELL_MATCH_MAXIMUM_DISTANCE}m (fallback={fallbackPosition}) - this save may have no building there, or it burned down.");

            return best;
        }
    }
}
