using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // The game's layer for geometry the character controller collides with but nobody is
        // meant to see. Resolved BY NAME rather than hardcoded to 26, so a layer reshuffle in a
        // game update cannot silently start hiding something else; NameToLayer gives -1 if it
        // ever disappears, which matches no object. See the collision-only pass in ApplyEnvironment.
        // Unity's placeholder material, worn by a MeshRenderer that was never given one.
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
        private static Dictionary<string, GameObject> s_PristineTemplates = new Dictionary<string, GameObject>();

        // True while a template is being copied. The copy's placeables Awake before it is anyone's
        // MasterInterior; registered, copies sharing guids made the game destroy each other's furniture.
        public static bool IsCopyingCloneTemplate { get; private set; }

        // Is a batched environment fix already scheduled? Stops several coroutines starting.
        private static bool s_BatchEnvironmentPending = false;
        private IEnumerator TryBatchUpdateEnvironment()
        {
            if (s_BatchEnvironmentPending)
                yield break;

            s_BatchEnvironmentPending = true;

            // Wait for all active instances to finish (30 second cap).
            float timeout = 30f;
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                if (AreAllInstancesReady() && !IsAnyCloningActive()) break;
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
            }

            // Fix the environment in one go (one flash, not 15).
            SeamlessInteriorInstance anyInstance = null;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance.RunCompleted && instance.MasterInterior != null)
                {
                    anyInstance = instance;
                    break;
                }
            }

            if (anyInstance != null)
                UpdateGlobalEnvironment(anyInstance);

            // Enable the renderers of every instance.
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance.RunCompleted && instance.MasterInterior != null)
                {
                    ShowCloneRenderers(instance);

                    // Wherever renderers are enabled unconditionally the colliders have to
                    // be enabled too, otherwise items are visible but non-interactive
                    // (see SeamlessInteriorsMod.Interactivity.cs).
                    RestoreInteriorItemColliders(instance);
                }
            }

            // Force the scene-wide cleanups once more at the END of loading: the game's own
            // save restore may have produced new "InaccessibleGear" boxes / orphaned
            // (PLACED) items while loading.
            CleanupLostAndFoundBoxes(true);
            CleanupOrphanPlaceables(true);

            s_BatchEnvironmentPending = false;

            // Close the load window: the shared scan snapshots and the name index (tens of
            // thousands of entries) are released here.
            SceneScan.SetLoadPhase(false);

            // After the load window, so the scans are fresh and the variant groups are settled.
            RevalidateExteriorShells();
            FixPlaceableManagerSerializeInventoryPatch.PruneCloneEntries("end of load");
            PurgeSavedCopiesOfUnopenedRooms();
            PrewarmWindowCovers();
            DestroyPristineTemplates();

            // RELEASE THE SCREEN: all instances are ready.
            if (s_ScreenHeldBlack)
            {
                s_ScreenHeldBlack = false;
                HideLoadingOverlay();
                if (s_DebugBounds)
                    ModLogger.Info("[SCREEN-RELEASE] All instances ready, opening the screen.");

                CameraFade.FadeIn(0.5f, 0f, null);
                MelonCoroutines.Start(FinishPendingArrival());
            }

            // Cleanly restart the wind audio loop after a save/load. By this point the
            // Wwise pipeline and the scene are fully up.
            MelonCoroutines.Start(RestoreWindAudioAfterLoad());

            if (s_DebugBounds)
                ModLogger.Info("[BATCH-ENV] Batch environment fix completed for all instances.");
        }

        // Loads the three interior scene variants (base / SANDBOX / DLC01) and merges
        // them under a single MasterInterior object.
        private IEnumerator LoadInteriorScenes(SeamlessInteriorInstance instance)
        {
            string baseName = instance.Config.InteriorSceneBaseName;

            // Was this scene already loaded? (Another instance on the same map with the
            // same InteriorSceneBaseName.)
            GameObject pristine;
            if (s_PristineTemplates.TryGetValue(baseName, out pristine) && pristine != null)
            {
                // Deep copy of the scene as it loaded, so this building rolls its own loot from full lists.
                IsCopyingCloneTemplate = true;
                try { instance.MasterInterior = UnityEngine.Object.Instantiate(pristine); }
                finally { IsCopyingCloneTemplate = false; }
                instance.MasterInterior.name = $"Master_{instance.Config.ResolvedInstanceId}_Interior";
                instance.MasterInterior.SetActive(false);

                // Untouched since the load, so its renderer states are the ones the scene shipped.
                instance.SceneDisabledRenderers = CollectDisabledRenderers(instance.MasterInterior);

                var exteriorScene = RealSceneByName(instance.Config.ExteriorSceneName);
                if (exteriorScene.isLoaded)
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene);

                if (s_DebugBounds)
                    ModLogger.Info($"[CLONE] {instance.Config.ResolvedInstanceId}: template '{baseName}' copied (Instantiate).");

                yield break;
            }

            // --- FIX 1: BACK UP THE OUTDOOR SCENE'S INTACT LIGHTMAPS ---
            // Loading an interior scene overwrites the global LightmapSettings.
            var cachedLightmaps = UnityEngine.LightmapSettings.lightmaps;
            var cachedLightProbes = UnityEngine.LightmapSettings.lightProbes;
            // ---------------------------------------------------------------

            // All three scenes are requested AT ONCE, then awaited together.
            //
            // PERFORMANCE: they used to be loaded in sequence, each awaited frame by frame
            // on its own. Because of the load lock (s_SceneLoadLock) that waiting
            // SERIALIZES across buildings: on Mystery Lake 11 different interior scenes x 3
            // = 33 consecutive loads, each with at least a frame of delay at its start.
            // Opening the requests together lets Addressables overlap all three.
            // A mod that subscribed to scene events late is shielded before these loads.
            RefreshSceneEventShield();
            var mainSceneOperation =UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName, UnityEngine.SceneManagement.LoadSceneMode.Additive);
            var sandboxSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_SANDBOX", UnityEngine.SceneManagement.LoadSceneMode.Additive);
            var downloadableContentSceneOperation = UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(baseName + "_DLC01", UnityEngine.SceneManagement.LoadSceneMode.Additive);

            while (!mainSceneOperation.IsDone || !sandboxSceneOperation.IsDone || !downloadableContentSceneOperation.IsDone) yield return null;

            var mainScene = mainSceneOperation.Result.Scene;
            var sandboxScene = sandboxSceneOperation.Result.Scene;
            var downloadableContentScene = downloadableContentSceneOperation.Result.Scene;

            // The interior's baked probes, read before anything is moved (dark mode lights items with them).
            try { CaptureInteriorProbes(baseName, mainScene); }
            catch (System.Exception exception) { ModLogger.Warning($"[INTERIOR-PROBES] {baseName}: {exception.Message}"); }

            // BOTH MODES merge the interior lightmaps into the outdoor array, keeping the outdoor
            // ones intact; outdoor mode only stops the renderers using them, so F8 can switch live.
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

            instance.MasterInterior = new GameObject($"Master_{instance.Config.ResolvedInstanceId}_Interior");
            instance.MasterInterior.SetActive(false);

            var exteriorScene2 = RealSceneByName(instance.Config.ExteriorSceneName);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene2);

            // Reparent the roots of all three scenes under MasterInterior; the now empty
            // scenes are left behind.
            List<UnityEngine.SceneManagement.Scene> loadedScenes = new List<UnityEngine.SceneManagement.Scene>() { mainScene, sandboxScene, downloadableContentScene };

            foreach (var loadedScene in loadedScenes)
            {
                if (!loadedScene.isLoaded) continue;
                GameObject[] sceneRoots = RealRootObjects(loadedScene);
                ModExceptions.ApplySafehouseCustomizationPlus(loadedScene, sceneRoots);
                foreach (GameObject rootGameObject in sceneRoots)
                {
                    if (rootGameObject == instance.MasterInterior) continue;
                    rootGameObject.transform.SetParent(instance.MasterInterior.transform, false);
                }
            }

            // Nothing has touched the renderers yet, so this is the state the scene shipped.
            instance.SceneDisabledRenderers = CollectDisabledRenderers(instance.MasterInterior);

            // The merged lightmaps are already set in both modes - do not touch them.
            // ------------------------------------------------------------------------------------

            // Pin the active scene back to the outdoor one.
            if (exteriorScene2.isLoaded)
            {
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(exteriorScene2);
            }

            // The other buildings of this scene copy a snapshot taken now, before this clone's loot roll,
            // spawn chance, destroy lists and content touch it. Inactive, so nothing in it wakes up; parked
            // in the emptied interior scene, which other mods are shown as empty.
            if (IsSceneSharedInRegion(instance.Config))
            {
                GameObject snapshot = UnityEngine.Object.Instantiate(instance.MasterInterior);
                snapshot.name = $"SI_PristineTemplate_{baseName}";
                if (mainScene.isLoaded)
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(snapshot, mainScene);
                s_PristineTemplates[baseName] = snapshot;
            }
        }

        private static bool IsSceneSharedInRegion(InteriorConfig config)
        {
            int count = 0;
            foreach (var other in SupportedInteriors)
            {
                if (other.ExteriorSceneName == config.ExteriorSceneName &&
                    other.InteriorSceneBaseName == config.InteriorSceneBaseName && ++count > 1) return true;
            }
            return false;
        }

        // Every building of the region has copied what it needs by the end of the load. A later rebuild
        // without a snapshot loads the scene again.
        private static void DestroyPristineTemplates()
        {
            foreach (var snapshot in s_PristineTemplates.Values)
                if (snapshot != null) UnityEngine.Object.Destroy(snapshot);
            s_PristineTemplates.Clear();
        }

        private static List<Renderer> CollectDisabledRenderers(GameObject root)
        {
            var result = new List<Renderer>();
            foreach (var renderer in InteriorScan.Renderers(root))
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

            foreach (var renderer in InteriorScan.Renderers(instance.MasterInterior))
                if (renderer != null) renderer.enabled = true;

            for (int index = 0; index < keepOff.Count; index++)
                keepOff[index].enabled = false;
            keepOff.Clear();
        }

        private static readonly List<Renderer> s_KeepOffScratch = new List<Renderer>();

        public void AutoResolveOverlappingExternalObjects(SeamlessInteriorInstance instance)
        {
            instance.ResolvedExternalHiddenObjects.Clear();

            if (instance.MasterInterior == null) return;

            // A PARKED ROOM HAS NOTHING TO HIDE. This list exists because a co-located interior
            // shares its space with the outdoors: rocks, trees and props near the building end up
            // inside the room. A parked room stands ParkOffset up in open air, and the only
            // renderers that can ever be found there are this mod's own portal objects, which is
            // the bug of 2026-09-18 (see IsOwnPortalObject). So the scan, a pass over every active
            // renderer in the scene, is skipped, and the list stays empty. Park every building and
            // this whole system has no work left; that is a conversation for the author.
            if (instance.Config != null && instance.Config.IsParked) return;

            // World AABB grown by 1.2x to allow for rotation (same as the old behaviour).
            Bounds preFilter;
            bool hasPreFilter = TryGetWorldFilterBounds(instance, out preFilter, 1.2f);

            Transform masterTransform = instance.MasterInterior.transform;
            Transform shellTransform = (instance.ExteriorShell != null) ? instance.ExteriorShell.transform : null;

            var hiddenIds = new HashSet<int>();
            var placeableInside = new Dictionary<int, bool>();
            var allRenderers = SceneScan.RenderersActive();

            // What mods built there (an Architect wall rebuilt by its own load) is the building's content, not scenery.
            var modOwned = SeamlessInteriorsMod.ModOwnedRootIds();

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
                if (PlayerRefs.IsPlayerRoot(rendererTransform.root)) continue;
                if (modOwned.Contains(rendererTransform.root.GetInstanceID())) continue;
                if (renderer.gameObject.scene.name == "DontDestroyOnLoad") continue;

                // Gear can be picked up: once in the backpack the hide list would switch it on at the player's feet.
                if (rendererTransform.GetComponentInParent<GearItem>() != null) continue;

                // A placeable standing inside the building is its content (the player's furniture), not scenery.
                if (IsPlaceableInsideBuilding(instance, rendererTransform, placeableInside)) continue;

                // CRITICAL: skip anything that is a child of another instance's
                // MasterInterior or ExteriorShell. Otherwise the basement meshes
                // (STR_FarmHouseABasementWalls_Prefab etc.) fall inside the FarmHouse
                // bounds and get hidden as "outdoor objects".
                if (BelongsToAnyOtherInstanceHierarchy(instance, rendererTransform)) continue;

                if (!IsRendererInsideInterior(instance, rendererBounds)) continue;

                AddHidden(instance, hiddenIds, renderer.gameObject);

                // The colliders above and below the renderer have to go as well, otherwise
                // the player still bumps into an invisible obstacle.
                foreach (var collider in renderer.GetComponentsInParent<Collider>(true))
                    if (collider != null && !collider.isTrigger) AddHidden(instance, hiddenIds, collider.gameObject);

                foreach (var collider in InteriorScan.Colliders(renderer.gameObject))
                    if (collider != null && !collider.isTrigger) AddHidden(instance, hiddenIds, collider.gameObject);
            }

            if (SeamlessInteriorsMod.s_DebugBounds)
            {
                ModLogger.Info($"[AUTO-HIDE] {instance.ResolvedExternalHiddenObjects.Count} objects will be hidden for {instance.Config.InteriorSceneBaseName}.");
            }
        }

        // THE MOD'S OWN PORTAL OBJECTS ARE NOT OUTDOOR SCENERY.
        //
        // This list is for outside-world objects poking into a room: whatever has a renderer
        // inside the interior's space and belongs to no clone. A window-portal quad is a root
        // object with a renderer standing in a window opening, which is exactly that description,
        // so whenever this scan ran while the quads existed they were listed and then switched off
        // for as long as the room was active. That is a load with the player already inside.
        //
        // Found 2026-09-18 after an hour of looking in the wrong place. The windows showed the raw
        // world from the parked height; all eight quads read activeSelf=False with their cameras,
        // targets and materials healthy. A Harmony prefix on GameObject.SetActive, installed from
        // the console and filtered on the quad's name, named the caller on its first hit:
        // Run -> InitializeVisibilityAndWatchdog -> ApplyInitialSyncState ->
        // SyncExternalHiddenObjects. An earlier search of this mod for who deactivates root
        // objects had come up empty because it looked for the text "SetActive(false)", and that
        // function passes a variable. Search for the call, not for one spelling of it.
        //
        // Every object this mod creates for the portals is named with one of these two prefixes.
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

            int id = placeable.GetInstanceID();
            bool inside;
            if (!cache.TryGetValue(id, out inside))
            {
                inside = IsPositionInsideFull(instance, placeable.transform.position);
                cache[id] = inside;
            }
            return inside;
        }

        // Saves hit by the old hide pass hold the player's furniture as Inactive; switch it back on.
        // Only " (PLACED)" objects standing inside an SI building are touched.
        private static void ReviveHiddenPlacedDecorations(SeamlessInteriorInstance instance)
        {
            var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
            if (dictionary == null) return;

            var revive = new List<GameObject>();
            foreach (var entry in dictionary)
            {
                var info = entry.Value;
                if (info == null || info.m_State != Il2CppTLD.Placement.PlacementState.Inactive) continue;

                var placeable = info.m_Handle;
                if (placeable == null || placeable.gameObject == null || placeable.gameObject.activeSelf) continue;
                if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) continue;
                if (IsUnderAnyMasterInterior(placeable.transform)) continue;
                if (placeable.gameObject.name.IndexOf(SpawnedNameSuffix(), System.StringComparison.Ordinal) < 0) continue;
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
            foreach (var other in ActiveInteriors.Values)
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

        // "FX_LightShaft_B (2)" is FX_LightShaft_B: Unity numbers the copies of an object placed more than once.
        // The light shafts are matched by exact name, which missed the numbered ones. Thompson's Store has two,
        // by its front windows, left switched on in a room whose other five shafts are off; drawn by a window
        // camera they turn to face the player and not that camera (owner, 2026-10-09: "a weird broken sun beam
        // effect on the front outside-in view. It moves unnaturally as I move"). Only the light shafts are
        // matched this way: the destroy and disable lists stay exact, as their comment below explains.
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

            if (s_DebugBounds)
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

        private static void ActivateDarkModeLightingManagers(SeamlessInteriorInstance instance)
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
                    if (s_DebugBounds)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: InteriorLightingManager '{interiorLightingManager.gameObject.name}' activated.");
                }
            }

            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null) continue;
                if (EnableLightingManagerHierarchy(darkLightingManager, masterRoot, instance))
                {
                    activated++;
                    if (s_DebugBounds)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: DarkLightingManager '{darkLightingManager.gameObject.name}' activated.");
                }
            }

            if (s_DebugBounds && activated == 0)
                ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: no disabled lighting manager needed enabling (they were all on already).");

            // The managers must be bound to the clone's own ambient object - see
            // BindLightingManagersToOwnAmbient. (It is retried when ownership is taken:
            // DarkLightingManager.Start() may not have run yet at this point.)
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
            catch (System.Exception exception) { ModLogger.Warning($"[LIGHT-BIND] {instance.Config.ResolvedInstanceId}: {exception.Message}"); }

            Transform masterTransform = instance.MasterInterior.transform;

            // The clone's own ambient source, if there is one.
            TodAmbientLight own = null;
            foreach (var ambientLight in instance.MasterInterior.GetComponentsInChildren<TodAmbientLight>(true))
            {
                if (ambientLight == null) continue;
                own = ambientLight;
                break;
            }

            bool darkMode = IsDarkAtmosphereMode;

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

            if (s_DebugBounds)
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

        // Does one of the room's lighting managers use this object, or anything inside it? True when
        // the object holds a light, a particle effect or a light shaft gimble (the managers list
        // those from their parents when they start), or when it is, holds, or sits inside something
        // a manager names outright. A room with no manager has nothing to protect: always false.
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

        // Strips the freshly cloned scene: removes/disables the objects listed in the
        // config, cleans up lights and probes that would leak into the outside world, and
        // in dark mode brings the interior lighting managers up.
        private void PrepareMasterInterior(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            bool darkMode = IsDarkAtmosphereMode;

            // In dark mode InteriorLightingManager and the light effects must be preserved.
            var darkModeProtectedFromDestroy = s_DarkModeProtectedFromDestroy;

            // Name lookups go through constant-time sets (see InteriorConfig.DestroySet).
            // Also, t.name is read ONLY ONCE: under IL2CPP every .name read allocates a new
            // managed string and this loop runs over thousands of objects.
            HashSet<string> destroySet = instance.Config.DestroySet;
            HashSet<string> disableSet = instance.Config.DisableSet;

            // What the room's lighting managers hold, read the first time a listed object is about
            // to be destroyed (see LightingManagersUse); null until then.
            List<Transform> lightingManagerParts = null;
            int keptForLightingManagers = 0;

            Transform[] masterChildren = instance.MasterInterior.GetComponentsInChildren<Transform>(true);
            foreach (Transform transform in masterChildren)
            {
                if (transform == null || transform.gameObject == null) continue;

                string transformName = transform.name;

                // Light shafts: no need to list them in a config, they are removed mod-wide.
                if (s_LightShaftObjects.Contains(transformName) || s_LightShaftObjects.Contains(WithoutCopyNumber(transformName)))
                {
                    // NEVER Destroy, in either mode. These objects are held by
                    // LightShaftGimble.m_LightShaftRenderer (an array of Renderer) and by
                    // InteriorLightingManager's m_LightShaftParent / m_LightShaftGimbleList.
                    // Destroying them leaves the gimble on the parent calling
                    // SetPropertyBlock on a destroyed Renderer from Update, once per frame
                    // per gimble, for the lifetime of the scene. SetActive(false) looks the
                    // same and keeps every reference intact.
                    //
                    // Dark mode already did this. Outdoor lighting, the DEFAULT mode, still
                    // destroyed them: measured on TLD 2.55 at 161,774 NullReferenceExceptions
                    // and a 40 MB Player.log within a few minutes of play, 8 per frame while
                    // stood in one building, every one with a full stack trace.
                    transform.gameObject.SetActive(false);
                    continue;
                }

                // Is this object's name in the config's Destroy list?
                // FIX: exact match. With Contains(), searching for "OBJ_TrailerWindow" also
                // matched "OBJ_TrailerWindow_Prefab" (the parent) and closed the parent.
                bool shouldDestroy = destroySet.Contains(transformName);

                // The dark-mode lighting objects are kept in BOTH modes and switched by
                // ApplyLightingMode, so F8 can change mode live.
                if ((shouldDestroy || disableSet.Contains(transformName)) && darkModeProtectedFromDestroy.Contains(transformName))
                {
                    instance.DarkOnlyObjects.Add(transform.gameObject);
                    instance.DarkOnlyWasActive.Add(transform.gameObject.activeSelf);
                    continue;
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
                    // WHAT A LIGHTING MANAGER STILL USES IS SWITCHED OFF, NEVER DESTROYED, in any
                    // building and without a row saying so. Same reason as the light shafts above:
                    // the room's managers keep lists of these lights, and a manager that runs with a
                    // destroyed entry throws a null reference every frame. 46 rows destroy their
                    // room's <Scene>_Lighting_Prefab and keep its manager, which dark mode switches
                    // on: Thompson House 1 and 4 threw about 115 a second between them (2026-10-09,
                    // 8 and 13 group lights and 44 and 13 loose lights destroyed, read live). An
                    // inactive object looks the same as a destroyed one and keeps every reference.
                    if (LightingManagersUse(transform, ref lightingManagerParts, instance))
                    {
                        transform.gameObject.SetActive(false);
                        keptForLightingManagers++;
                        continue;
                    }

                    UnityEngine.Object.Destroy(transform.gameObject);
                    continue;
                }

                // Is this object's name in the config's Disable list?
                bool shouldDisable = disableSet.Contains(transformName);

                // Protected objects are not disabled in dark mode either.
                // (The FarmHouseABasement config puts DarkLightingManager_Prefab in its
                // Disable list, which killed all of the basement's interior lighting in
                // dark mode.)
                if (shouldDisable && darkMode && darkModeProtectedFromDestroy.Contains(transformName))
                    shouldDisable = false;

                if (shouldDisable)
                {
                    transform.gameObject.SetActive(false);
                }
            }

            if (keptForLightingManagers > 0)
                ModLogger.Info($"[LIGHT-KEEP] {instance.Config.ResolvedInstanceId}: {keptForLightingManagers} objects on the destroy list were switched off instead, because the room's lighting manager uses them.");

            // --- SHADER AND REFLECTION FIXES ---

            // Reflection probes are kept in both modes, scoped so they cannot reach the outside;
            // ApplyLightingMode switches them on only in dark mode. LightProbeGroups stay too.
            foreach (var probe in instance.MasterInterior.GetComponentsInChildren<ReflectionProbe>(true))
            {
                if (probe == null) continue;
                probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Custom;
                probe.boxProjection = true;
                probe.importance = 0;
                instance.DarkOnlyProbes.Add(probe);
            }

            // --- CLEAN UP LIGHT BLEEDING ---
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
                // 25 m in dark mode (ApplyLightingMode).
                if (light.type == LightType.Point && light.range > 15f)
                {
                    if (light.range > 25f) light.range = 25f;
                    instance.BigPointLights.Add(light);
                    instance.BigPointLightWasEnabled.Add(light.enabled);
                }
            }
            // ---------------------------------------------------

            // A stray scene camera (HuntingLodgeA's Root/Art/Geo/Camera) takes over the screen. A RenderTextureGrabber's
            // camera draws into a texture and stays: without it the trader radio's "Trade" and "End Call" are blank.
            var textureCameras = new HashSet<int>();
            foreach (var grabber in instance.MasterInterior.GetComponentsInChildren<RenderTextureGrabber>(true))
                if (grabber != null && grabber.m_Camera != null) textureCameras.Add(grabber.m_Camera.GetInstanceID());
            foreach (var camera in instance.MasterInterior.GetComponentsInChildren<Camera>(true))
                if (camera != null && !textureCameras.Contains(camera.GetInstanceID())) UnityEngine.Object.Destroy(camera);
            foreach (var listener in instance.MasterInterior.GetComponentsInChildren<AudioListener>(true))
                if (listener != null) UnityEngine.Object.Destroy(listener);

            // --- STATIC BATCHING FIX, AND THE COLLISION-ONLY GEOMETRY ---
            // The clone is moved after loading, and static renderers cannot move.
            //
            // HIDE THE COLLISION HELPERS THAT HAVE NO MATERIAL. An interior scene's own camera
            // never draws them, so nobody ever had to switch their renderers off; a parked room is
            // in the OUTDOOR scene, whose camera does draw them, and they appear as flat white
            // shapes over the real geometry.
            //
            // Measured 2026-09-22 in the Airfield hangar, owner: "The steps have a white inclined
            // plane over top of the steps mesh." THE LAYER IS NOT THE SIGNATURE: six objects named
            // "STAIR COLLIDER" were on CharacterControllerCollideOnly, but hiding those left the
            // white plane exactly where it was, because the one he could see was called "Collider"
            // and sat on layer 8, Ground. Eight of those plus a "Col_tail" were the visible ones.
            //
            // What all fifteen share is Unity's Default-Material, the placeholder a MeshRenderer
            // gets when no material was ever assigned. A shipped art asset never wears it, so it
            // is a safe signature and a meaningful one: it means nobody intended this to be seen.
            // The collision-only layer is kept as a second test because it is equally safe by
            // definition. Owner, after both were hidden live: "Stairs look good now".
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
            // ---------------------------------

            // Enable the interior lighting managers that arrive disabled in dark mode.
            // Must run AFTER the Destroy/Disable steps: otherwise the loop above could
            // close the object we just enabled.
            ApplyLightingMode(instance, darkMode);
        }

        // Places the clone exactly on top of its exterior shell (position, rotation, scale).
        private void AlignWithExteriorShell(SeamlessInteriorInstance instance)
        {
            // There can be several shells with the same name. Find them all and match the
            // one closest to FallbackPosition.
            instance.ExteriorShell = FindClosestShell(instance.Config.ExteriorShellPrefabName, instance.Config.FallbackPosition);

            if (instance.ExteriorShell == null && !string.IsNullOrEmpty(instance.Config.ExteriorShellPrefabName))
            {
                // Fallback: any object whose name contains InteriorSceneBaseName + "Prefab".
                // NOTE: no fallback when ExteriorShellPrefabName is empty (a sub-interior) -
                // it has no shell.
                // (The search again uses the name index built once per scene.)
                var fallbackCandidates = new List<GameObject>();
                SceneObjectIndex.CollectByContainsBoth(instance.Config.InteriorSceneBaseName, "Prefab", fallbackCandidates);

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

            // Even with a shell found, an exact position from the config wins when requested.
            Vector3 targetPosition;

            if (instance.Config.ForceExactPosition || instance.ExteriorShell == null)
            {
                targetPosition = instance.Config.FallbackPosition;
                targetPosition.y += instance.Config.YOffset;

                if (s_DebugBounds) ModLogger.Info($"[DEBUG-SHELL] Using the Fallback/Exact position for {instance.Config.InteriorSceneBaseName}: {targetPosition}");
            }
            else
            {
                targetPosition = instance.ExteriorShell.transform.position;
                targetPosition.y += instance.Config.YOffset;

                if (s_DebugBounds) ModLogger.Info($"[DEBUG-SHELL] {instance.Config.InteriorSceneBaseName} ExteriorShell found. Target: {targetPosition}");
            }

            // Parked buildings stand away from their shell rather than on it. Applied last
            // so everything above (shell lookup, YOffset, ForceExactPosition) is unchanged,
            // and so a zero offset reproduces the original placement exactly.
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

            // A PARKED ROOM LOADS AT ITS OWN SIZE. The author's ScaleAdjustment stretches six rooms to
            // fill their buildings (Grey Mother's house and the farmhouse 1.15 across and deep, the
            // Camp Office 1.05 x 0.98 x 1.05, the hangar, the gas station, the farmhouse basement),
            // because their room stands INSIDE the building. A parked room has no building round it
            // to fill, and the stretch shows: owner, 2026-09-20, in Grey Mother's house, "the
            // proportions of this are stretched ... All of the interior prefabs should load in with
            // original dimensions", "that scale adjustment should be one for every building." The
            // config's numbers are left as the author wrote them and still apply to a room that is
            // not parked. Everything the mod saves about a room is in the room's own coordinates, so
            // a save made with the stretch loads onto the same spots without it; the hand-typed
            // entry points were tuned WITH it and are carried by ParkedInteriorPoint.
            instance.MasterInterior.transform.localScale = instance.Config.IsParked ? Vector3.one : instance.Config.ScaleAdjustment;

            // Last, because it reads the room's windows where the lines above have just put them.
            TurnParkedRoomToShell(instance);
        }

        // Builds an invisible wall around the interior: keeps the player from walking out
        // through the clone's outer edge, and carves the NavMesh so wildlife stays out.
        private void SetupSolidPerimeter(SeamlessInteriorInstance instance, Bounds localBounds)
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

        // Lightmap-stripped material copies: source material InstanceID -> copy.
        //
        // WHY IT MATTERS: the old code Instantiated the material SEPARATELY for every
        // renderer. With 300 renderers sharing the same wall material that produced 300
        // unique materials - 300 copies during loading, and batching broken for the rest of
        // the session (a separate draw call per renderer). Across 15 buildings that meant
        // thousands of pointless materials.
        //
        // Sharing the copy is the right behaviour here: all we do is switch off a shader
        // keyword, so every copy made from the same source is identical anyway.
        private static readonly Dictionary<int, Material> s_StrippedMaterialCache = new Dictionary<int, Material>();

        private static void PruneStrippedMaterialCache()
        {
            if (s_StrippedMaterialCache.Count == 0) return;

            var dead = new List<int>();
            foreach (var pair in s_StrippedMaterialCache)
                if (pair.Value == null) dead.Add(pair.Key);

            foreach (int id in dead) s_StrippedMaterialCache.Remove(id);
        }

        private static Material GetLightmapStrippedMaterial(Material source)
        {
            int id = source.GetInstanceID();

            Material cached;
            if (s_StrippedMaterialCache.TryGetValue(id, out cached) && cached != null)
                return cached;

            Material copy = UnityEngine.Object.Instantiate(source);
            copy.DisableKeyword("LIGHTMAP_ON");
            s_StrippedMaterialCache[id] = copy;
            return copy;
        }

        // Removes the interior's baked lighting so it is lit by the outside world instead.
        private void StripBakedLightmaps(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            // Every lightmapped renderer is recorded with both looks: baked (dark mode) and
            // stripped (outdoor mode, lit by the outside world). ApplyLightmapMode picks one.
            // Recorded once per clone: a second pass would find the stripped state and lose the baked one.
            if (instance.LightmappedRenderers.Count > 0) { ApplyLightmapMode(instance, IsDarkAtmosphereMode); return; }

            Renderer[] allRenderersAfter = InteriorScan.Renderers(instance.MasterInterior);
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

            ApplyLightmapMode(instance, IsDarkAtmosphereMode);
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
                Material[] to = dark ? lightmappedRenderer.Baked : lightmappedRenderer.Stripped;
                bool changed = false;
                for (int innerIndex = 0; innerIndex < current.Length && innerIndex < from.Length; innerIndex++)
                {
                    if (current[innerIndex] == from[innerIndex] && from[innerIndex] != to[innerIndex]) { current[innerIndex] = to[innerIndex]; changed = true; }
                }
                if (changed) renderer.sharedMaterials = current;
            }
        }

        // Makes the game recompute its global lighting/environment after the clones have
        // been added, and revives the aurora electrolizers inside them.
        private void UpdateGlobalEnvironment(SeamlessInteriorInstance instance)
        {
            // Back up the outdoor lightmaps - ForceOutdoorEnvironment and DynamicGI can
            // corrupt them, which the player sees as a "colour flicker".
            var cachedLightmaps = UnityEngine.LightmapSettings.lightmaps;
            var cachedLightProbes = UnityEngine.LightmapSettings.lightProbes;

            Weather finalWeather = GameManager.GetWeatherComponent();
            if (finalWeather != null) finalWeather.ForceOutdoorEnvironment();
            // It also set the outdoor player capsule; a player inside a building keeps the indoor one.
            TickIndoorPlayerCapsule();

            LightingManager.m_LevelLoadComplete = true;
            LightingManager.OnLevelLoadComplete();
            LightingManager.SetLightingStrengthDefault();

            UnityEngine.DynamicGI.UpdateEnvironment();

            // Restore the lightmaps - the outdoor ones must survive in both modes.
            UnityEngine.LightmapSettings.lightmaps = cachedLightmaps;
            UnityEngine.LightmapSettings.lightProbes = cachedLightProbes;

            if (instance.MasterInterior != null)
            {
                // Aurora electrolizers normally set themselves up and register from Awake/OnEnable,
                // which a clone kept inactive since it was copied has not run. They are prepared
                // and registered by hand here.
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

        // AuroraModularElectrolizer.Initialize (private), looked up by name. It used to be invoked
        // through a metadata token copied from one build of the game; a token only names the same
        // method in that build.
        private static System.IntPtr s_ElectrolizerInitialize = System.IntPtr.Zero;
        private static bool s_ElectrolizerInitializeResolved = false;

        private static void PrepareCloneElectrolizer(Il2CppTLD.ModularElectrolizer.AuroraModularElectrolizer electrolizer)
        {
            // Awake creates the property block the emissives are drawn with, and Initialize already
            // draws them (through StopAll). On a clone that never ran Awake, Initialize threw there,
            // before marking the electrolizer initialised; it was registered anyway and then threw
            // inside AuroraManager on every frame of an aurora.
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

        public static List<Bounds> ComputeInteriorSubBounds(GameObject root, float cellSize = 2.0f, float radius = 30f)
        {
            Renderer[] renderers = InteriorScan.Renderers(root);
            Transform rootTransform = root.transform;

            // 1. Collect the local-space centres of all renderers (filtered).
            //
            // PERFORMANCE: the renderer's WORLD bounds and its grid cell are computed ONCE
            // here and stored. The old code recomputed them for every rectangle in the loop
            // below (r.bounds is an IL2CPP call).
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

            // 5. For each rectangle, compute tight bounds from the renderers it contains.
            //
            // PERFORMANCE: the whole renderer list used to be rescanned for every rectangle
            // - O(rectangles x renderers). A cell -> rectangle map is built first, then the
            // renderer list is walked ONCE and each renderer written straight into its own
            // rectangle: O(renderers + cells).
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

            // 6. Merge rectangles that are tiny and overlap a large neighbour.
            // (Greedy decomposition can produce needless small fragments.)
            subBounds = MergeSmallBounds(subBounds);

            // Fallback when no region was found at all.
            if (subBounds.Count == 0)
                subBounds.Add(new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f)));

            return subBounds;
        }

        private struct RendererCell
        {
            public Bounds world;
            public int GridX;
            public int GridZ;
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

        // The clone's own bounding box in its local space: literally the dimensions of the
        // prefab we brought into the world, for callers that need the real extent rather
        // than a room-shaped approximation of it.
        //
        // WHY THIS EXISTS SEPARATELY FROM ComputeInteriorSubBounds: that function is built
        // to hug an L-shaped or multi-part floor plan, and it pays for that with three
        // filters that can each throw away real extent - a +/-30m clamp on the renderer's
        // local centre, a "fewer than 3 renderers" rectangle drop, and a "thinner than 1m"
        // rectangle drop. The long end of a big building decomposes into exactly the thin,
        // sparse rectangles those last two discard, so the combined bounds come back short.
        // That is tolerable for a floor-plan approximation and not tolerable for a weather
        // kill volume, which has to cover the whole building or snow falls through the part
        // it missed. Sub-bounds keeps its behaviour; this is a second, blunter measurement.
        //
        // MESHES, NOT RENDERER BOUNDS: Renderer.bounds on an INACTIVE object reports a box
        // at the world origin, and clones spend most of their life inactive - reading them
        // in that state is what once inflated a probe box to a kilometre. Taking the mesh's
        // own local bounds through the renderer's transform gives the same answer and does
        // not care whether anything is currently active.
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

                // All eight corners, because the piece can sit at any rotation relative to
                // the clone root. World first, so the outlier test below can be made against
                // the piece's true axis-aligned world size.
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

                // Reject the outlier on its real world size, with scale and rotation already
                // applied - a small mesh scaled up is caught, and a long one rotated so its
                // length is spread across all three axes cannot slip under the threshold.
                Vector3 worldSize = worldMaximum - worldMinimum;
                if (worldSize.x > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.y > PREFAB_BOUNDS_OUTLIER_SIZE ||
                    worldSize.z > PREFAB_BOUNDS_OUTLIER_SIZE)
                {
                    meshesSkipped++;
                    continue;
                }

                // Accumulate from the MESH corners, not from the world AABB just built: that
                // AABB is already a loose envelope around a rotated piece, and enveloping it
                // a second time in the root's space would lose more on every rotated child.
                // It exists only to make the outlier test above exact. Recomputing the eight
                // corners is cheaper than the scratch array that would avoid it.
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
            SceneObjectIndex.Invalidate();
            try
            {
                foreach (var instance in ActiveInteriors.Values)
                    RevalidateExteriorShell(instance, "end of load");
            }
            finally
            {
                SceneObjectIndex.Invalidate();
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
            if (s_ScreenHeldBlack || SceneScan.InLoadPhase) return;

            bool stale = false;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance.RunCompleted && IsShellInDisabledVariant(instance.ExteriorShell)) { stale = true; break; }
            }
            if (!stale) return;

            // A load window for the duration: one renderer scan shared by every hide list rebuilt here.
            SceneScan.SetLoadPhase(true);
            try { RevalidateExteriorShells(); }
            finally { SceneScan.SetLoadPhase(false); }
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
            if (RealSceneName(instance.MasterInterior.scene) != instance.Config.ExteriorSceneName) return false;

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

            bool inside = PlayerInteriorId == instance.Config.ResolvedInstanceId;

            // Give the old one back the state the scene had; the mod may have hidden it.
            if (old != null && !old.activeSelf) old.SetActive(true);
            instance.ExteriorShell = found;
            found.SetActive(!inside);

            // The hide list was built around the wrong shell, so the real one's walls are in it.
            // Its inside test needs the clone's colliders, as in IsPositionInsideFull.
            bool wasActive = instance.MasterInterior.activeSelf;
            if (!wasActive) instance.MasterInterior.SetActive(true);
            try
            {
                if (s_Instance != null) s_Instance.AutoResolveOverlappingExternalObjects(instance);
            }
            finally
            {
                if (!wasActive) instance.MasterInterior.SetActive(false);
            }
            SyncExternalHiddenObjects();

            ModLogger.Info($"[SHELL-MATCH] {instance.Config.ResolvedInstanceId}: the shell was in a switched-off variant group ('{old.transform.parent.name}'), replaced with the one in '{found.transform.parent.name}' ({reason}).");
            return true;
        }

        // Door-time safety net for a shell that went stale after the load.
        internal static void RevalidateExteriorShellAtDoor(SeamlessInteriorInstance instance)
        {
            if (instance == null || !IsShellInDisabledVariant(instance.ExteriorShell)) return;
            SceneObjectIndex.Invalidate();
            try { RevalidateExteriorShell(instance, "entered by the door"); }
            finally { SceneObjectIndex.Invalidate(); }
        }

        private static bool IsUnderAnyCloneOrClaimedShell(Transform transform)
        {
            foreach (var instance in ActiveInteriors.Values)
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
        // their own limit (Pleasant Valley's small barn: 11.9 m, so it was never bound, 2026-10-11).
        private static readonly Dictionary<string, float> s_ShellMatchFarther = new Dictionary<string, float>
        {
            { "STR_BarnSmallA_Exterior_Prefab", 15f },
        };

        internal static bool IsShellGroup(string shellPrefabName)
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

            int id = instance.ExteriorShell.GetInstanceID();
            Bounds box;
            if (!s_ShellGroupBounds.TryGetValue(id, out box))
            {
                bool any = false;
                foreach (var meshRenderer in instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!any) { box = meshRenderer.bounds; any = true; } else box.Encapsulate(meshRenderer.bounds);
                }
                if (!any) box = new Bounds(ShellPosition(instance), Vector3.zero);
                s_ShellGroupBounds[id] = box;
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
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance.ExteriorShell != null)
                    usedShells.Add(instance.ExteriorShell.GetInstanceID());
            }

            // Exact matches plus prefix matches (there may be a "(Clone)" suffix).
            var candidates = new List<GameObject>();
            SceneObjectIndex.CollectByPrefix(shellPrefabName, candidates);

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

            if (s_DebugBounds && best != null)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}' -> '{best.name}' pos={best.transform.position} dist={bestDistance:F1} (fallback={fallbackPosition})");
            else if (s_DebugBounds)
                ModLogger.Info($"[SHELL-MATCH] '{shellPrefabName}': no active shell within {SHELL_MATCH_MAXIMUM_DISTANCE}m (fallback={fallbackPosition}) - this save may have no building there, or it burned down.");

            return best;
        }
    }
}
