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
            ShellMatching.RevalidateExteriorShells();
            FixPlaceableManagerSerializeInventoryPatch.PruneCloneEntries("end of load");
            GearLeak.PurgeSavedCopiesOfUnopenedRooms();
            CoverLayers.PrewarmWindowCovers();
            OutsideInFrost.PrewarmBuildingFrostSheet();
            // The first building built in play finds its shell in this: making it then cost 150 ms in one frame.
            if (SeamlessInteriorsMod.IsOnDemandBuildEnabled) ModServices.SceneObjectIndex.BuildAhead();
            // Buildings built later in play copy these instead of loading their scene again.
            if (!SeamlessInteriorsMod.IsOnDemandBuildEnabled) InteriorTemplates.DestroyPristineTemplates();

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

        internal static List<Renderer> CollectDisabledRenderers(GameObject root)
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
                if (placeable.gameObject.name.IndexOf(RoomPlaceableSave.SpawnedNameSuffix(), System.StringComparison.Ordinal) < 0) continue;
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
                    && !ShellStandsInside(instance, ShellMatching.ShellPosition(other))) return true;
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

        internal static bool EnableLightingManagerHierarchy(Behaviour manager, Transform masterRoot, SeamlessInteriorInstance record = null)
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

        // Set by LightingManagersUse for the room being prepared, alongside its list.
        internal static bool s_RoomHasLightingManager;

        internal static void AddLightingPart(List<Transform> parts, GameObject gameObject)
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
            var darkModeProtectedFromDestroy = InteriorCloneLighting.s_DarkModeProtectedFromDestroy;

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
                if (InteriorCloneLighting.LightingManagersUse(transform, ref lightingManagerParts, instance))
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
            instance.ExteriorShell = ShellMatching.FindClosestShell(instance.Config.ExteriorShellPrefabName, instance.Config.FallbackPosition);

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
                    if (ShellMatching.IsUnderAnyCloneOrClaimedShell(gameObject.transform)) continue;
                    float distance = Vector3.Distance(gameObject.transform.position, instance.Config.FallbackPosition);
                    if (distance <= ShellMatching.SHELL_MATCH_MAXIMUM_DISTANCE && distance < bestDistance)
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

        internal static List<Bounds> ComputeInteriorSubBounds(GameObject root, float cellSize = 2.0f, float radius = 30f)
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

            List<System.Tuple<int, int, int, int>> rectangles = ShellMatching.DecomposeIntoRectangles(width, height, grid, used, gridMinimumX, gridMinimumZ);

            List<Bounds> subBounds = ShellMatching.MeasureRectangleBounds(occupiedCells, rectangles, valid, rootTransform);

            // 6. Merge rectangles that are tiny and overlap a large neighbour.
            // (Greedy decomposition can produce needless small fragments.)
            subBounds = ShellMatching.MergeSmallBounds(subBounds);

            // Fallback when no region was found at all.
            if (subBounds.Count == 0)
                subBounds.Add(new Bounds(new Vector3(0, 2f, 0), new Vector3(25f, 18f, 25f)));

            return subBounds;
        }
    }
}
