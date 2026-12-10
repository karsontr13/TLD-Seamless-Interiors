using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // What happens to the buildings when a region loads or unloads.
    internal static class RegionLifecycle
    {
        // Drops everything remembered about a save once the main menu is up.
        internal static void ForgetSaveStateAtMainMenu(string sceneName)
        {
            // No save is loaded at the main menu, so anything the mod remembers about a save is dropped here (see SaveIdentity.ForgetSaveIdentity).
            if (!string.IsNullOrEmpty(sceneName)
                && sceneName.StartsWith("MainMenu", System.StringComparison.Ordinal))
            {
                SaveIdentity.ForgetSaveIdentity("returned to the main menu");

                // The last loaded save's fire records must not light the stoves of a new game.
                FireManagerStealerPatch.s_StolenFireData = "";

                // Which windows are frosted is remembered per building, not per save, so it goes
                // the same way. Every route to a different save passes through here.
                WindowFrostState.ForgetAllWindowStates();

                // The main menu is where deleted saves first show up as data without an owner; the sweep is tried here and again by the ticker in OnUpdate if the save list is still loading (see SaveDeletion.cs).
                SaveDeletion.SweepDeletedSaveData("main menu", true);
            }
        }

        // Resets the scan caches and cleanup state when a real new scene came up.
        internal static void ResetCachesForNewScene(string sceneName, bool isSupportedExteriorScene)
        {
            // Reset the caches only on a real region change or while the load window is closed, since this callback also fires for the mod's own additive interior scenes.
            if (isSupportedExteriorScene || !ModServices.SceneScan.InLoadPhase)
            {
                // An interior scene pulled in to build a room is no new region: the scan caches, the name index and the whole-world cleanups stay.
                bool cloneTemplateScene = !isSupportedExteriorScene && InteriorQueries.IsInteriorLoadedAsCloneTemplate(sceneName);
                if (!cloneTemplateScene) ModServices.SceneScan.InvalidateAll();
                ModServices.PlayerRefs.Reset();
                if (!cloneTemplateScene) Spawning.ResetSceneWideCleanupState();
            }
        }

        // Clears the inside state left by another save when this is a new game, and says whether it is.
        internal static bool ClearInsideStateOnNewGame(string sceneName, bool isSupportedExteriorScene)
        {
            // New-game check: clear the "player is inside" data left over from the previous save, only in a real region scene and while no restore is in progress.
            bool restoreInProgress = false;
            try
            {
                restoreInProgress = SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress();
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[NEW-GAME] Reading whether a restore is in progress failed", exception); }

            var timeOfDay = GameManager.GetTimeOfDayComponent();
            bool looksLikeNewGame = isSupportedExteriorScene && !restoreInProgress
                                    && timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f;

            if (!looksLikeNewGame && ModLogger.IsVerbose && timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f)
            {
                ModLogger.Info($"[NEW GAME] Cleanup SKIPPED (scene={sceneName}, supported={isSupportedExteriorScene}, restore={restoreInProgress}).");
            }

            if (looksLikeNewGame)
            {
                // The saved local position has to go too; clearing only insideKey would
                // leave the old clone-scene point in PlayerPrefs and teleport the player there.
                SaveData.ClearSavedPlayerInsideState();
                if (ModLogger.IsVerbose)
                    ModLogger.Info("[NEW GAME] PlayerInside data left over from a previous save was cleared.");
            }
            return looksLikeNewGame;
        }

        // The building the player is to appear inside in this scene, or an empty text.
        internal static string FindBuildingPlayerAppearsIn(string sceneName, bool isSupportedExteriorScene, bool looksLikeNewGame)
        {
            // Find out which clone scene the player saved in (for the early activation).
            string savedInsideId = SaveData.GetSavedPlayerInsideInstanceId();

            // A mod loaded this scene while the player was inside a building. Like a vanilla door,
            // it puts the player somewhere itself, so the saved state must not pull them back in.
            if (VanillaView.TakeModSceneLoad(sceneName) && !string.IsNullOrEmpty(savedInsideId))
            {
                ModLogger.Info($"[MOD-TRANSITION] The saved 'player is inside {savedInsideId}' state was not used: the mod that loaded the scene decides where the player goes.");
                SaveData.ClearSavedPlayerInsideState();
                savedInsideId = "";
            }

            // Coming back from a scene SI does not clone (the concentrator's mine): the player
            // arrives inside the building, as if they had saved there.
            if (isSupportedExteriorScene && !string.IsNullOrEmpty(PlayerLocation.PendingArrivalInstance))
            {
                if (InsideFlag.SceneOwnsInstanceId(sceneName, PlayerLocation.PendingArrivalInstance)) savedInsideId = PlayerLocation.PendingArrivalInstance;
                else PlayerLocation.ForgetPendingArrival();
            }

            // Stale entry from another save: if no building in this region answers to the saved id, it cannot describe where the player stands now; tested only in a real region scene.
            if (isSupportedExteriorScene && !string.IsNullOrEmpty(savedInsideId)
                && !InsideFlag.SceneOwnsInstanceId(sceneName, savedInsideId))
            {
                ModLogger.Info($"[STALE-SAVE] The saved 'player inside' entry ({savedInsideId}) does not belong to this region ({sceneName}) - left over from another save, cleared.");
                SaveData.ClearSavedPlayerInsideState();
                savedInsideId = "";
            }

            // The save file outranks the record: a save that put the player in a parked room
            // means "inside that building", whatever the record says (see SaveData.cs).
            if (isSupportedExteriorScene && !looksLikeNewGame)
                savedInsideId = SaveData.RepairInsideRecordFromSavePosition(sceneName, savedInsideId);
            return savedInsideId;
        }

        // Blacks the screen out until the scene's buildings are ready, with a time limit.
        internal static void HoldScreenForBuildings(int expectedInstanceCount)
        {
            // At least one instance to load: hold the screen black until the mod is done.
            if (expectedInstanceCount > 0)
            {
                // Open the load window: for its duration the expensive scene scans are shared by all buildings.
                ModServices.SceneScan.SetLoadPhase(true);

                SeamlessInteriorsMod.s_ScreenHeldBlack = true;
                CameraFade.FadeOut(0f, 0f, null);
                LoadingScreen.ShowLoadingOverlay();
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[SCREEN-HOLD] Screen blacked out, {expectedInstanceCount} instances will load.");

                // Safety: force the screen open if the mod is not done within 60 seconds.
                MelonCoroutines.Start(ScreenHoldFailsafe());
            }
        }

        // Builds or reattaches the player's building first and queues the others of this scene.
        internal static void StartInteriorsOfScene(string sceneName, string savedInsideId)
        {
            // Separate the priority instance (the one the player is inside) from the rest.
            SeamlessInteriorInstance priorityInstance = null;
            var deferredConfigs = new List<InteriorConfig>();

            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (sceneName != config.ExteriorSceneName) continue;

                string key = config.ResolvedInstanceId;
                if (!ModServices.InteriorRegistry.ActiveInteriors.ContainsKey(key))
                    ModServices.InteriorRegistry.ActiveInteriors.Add(key, new SeamlessInteriorInstance(config));

                var instance = ModServices.InteriorRegistry.ActiveInteriors[key];
                bool playerSavedInside = !string.IsNullOrEmpty(savedInsideId) && savedInsideId == key;

                if (playerSavedInside)
                {
                    // This instance has priority - start it immediately.
                    if (instance.InteriorPersisted && instance.MasterInterior != null)
                    {
                        instance.MasterInterior.SetActive(true);
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[EARLY-ACTIVATE] Persist flow: {key} activated early (the player saved inside).");
                        MelonCoroutines.Start(ReattachPersistedInterior(instance, true));
                    }
                    else if (!instance.RunCompleted)
                    {
                        priorityInstance = instance;
                        instance.BuildQueued = true;
                        MelonCoroutines.Start(FadeScreenForInteriorLoad(instance));
                        MelonCoroutines.Start(WaitForPlayerThenRun(instance, true));
                    }
                }
                else
                {
                    // This instance is deferred.
                    deferredConfigs.Add(config);
                    if (!instance.RunCompleted && !instance.InteriorPersisted) instance.BuildQueued = true;

                    // Persist flows are never deferred.
                    if (instance.InteriorPersisted && instance.MasterInterior != null)
                    {
                        MelonCoroutines.Start(ReattachPersistedInterior(instance, false));
                        deferredConfigs.Remove(config);
                    }
                }
            }

            // Start the non-priority instances with a delay.
            if (deferredConfigs.Count > 0)
            {
                MelonCoroutines.Start(StartDeferredInstances(deferredConfigs, priorityInstance));
            }
        }

        private const float PRIORITY_INSTANCE_MAXIMUM_WAIT_SECONDS = 30f;

        private const float PLAYER_PLACEMENT_MAXIMUM_WAIT_SECONDS = 10f;

        private static IEnumerator StartDeferredInstances(List<InteriorConfig> configs, SeamlessInteriorInstance priorityInstance)
        {
            // Wait for the priority instance to finish, if there is one; asked every frame, since every half second of polling kept the loading screen up longer.
            if (priorityInstance != null)
            {
                float giveUpAt = Time.time + PRIORITY_INSTANCE_MAXIMUM_WAIT_SECONDS;
                while (!priorityInstance.RunCompleted && Time.time < giveUpAt)
                    yield return null;
            }

            // Nearest first: scene loads take turns, and the loading screen waits only for the buildings near the player.
            float placementGiveUpAt = Time.time + PLAYER_PLACEMENT_MAXIMUM_WAIT_SECONDS;
            Vector3 playerPosition;
            while (!TryGetPlacedPlayerPosition(out playerPosition) && Time.time < placementGiveUpAt)
                yield return null;
            bool playerPlaced = TryGetPlacedPlayerPosition(out playerPosition);
            int leftForLater = 0, started = 0;
            if (playerPlaced)
                configs.Sort((first, second) => NoGarbageMath.SquaredLength(NoGarbageMath.Sub(first.FallbackPosition, playerPosition))
                    .CompareTo(NoGarbageMath.SquaredLength(NoGarbageMath.Sub(second.FallbackPosition, playerPosition))));

            foreach (var config in configs)
            {
                string key = config.ResolvedInstanceId;
                if (!ModServices.InteriorRegistry.ActiveInteriors.ContainsKey(key)) continue;
                var instance = ModServices.InteriorRegistry.ActiveInteriors[key];
                if (!instance.RunCompleted && !instance.InteriorPersisted)
                {
                    // A far building is left for the distance check during play (OnDemandBuild.cs).
                    if (SeamlessInteriorsMod.IsOnDemandBuildEnabled && playerPlaced && instance.DistanceFrom(playerPosition) > OnDemandBuild.OnDemandBuildRange)
                    {
                        instance.BuildQueued = false;
                        leftForLater++;
                        continue;
                    }
                    MelonCoroutines.Start(WaitForPlayerThenRun(instance, false));
                    started++;
                }
            }

            // The house types left for later are loaded now, behind the loading screen.
            if (SeamlessInteriorsMod.IsOnDemandBuildEnabled && playerPlaced && leftForLater > 0 && configs.Count > 0)
                MelonCoroutines.Start(OnDemandBuild.PrewarmRegionTemplates(configs[0].ExteriorSceneName));

            // Nothing near the player to build: no Run will finish to close the load, so it is closed here.
            if (started == 0 && priorityInstance == null)
                MelonCoroutines.Start(Environment.TryBatchUpdateEnvironment());

            if (leftForLater > 0)
                ModLogger.Info($"[ON-DEMAND] {leftForLater} buildings farther than {OnDemandBuild.OnDemandBuildRange:F0} m are built when the player comes near them.");
        }

        internal static bool TryGetPlacedPlayerPosition(out Vector3 position)
        {
            position = Vector3.zero;
            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return false;
            position = playerTransform.position;
            return NoGarbageMath.SquaredLength(position) > 1f;
        }

        internal static bool IsBuiltForPlay(SeamlessInteriorInstance instance)
        {
            return instance.RunCompleted && !instance.IsCloningRoutineActive && !instance.InteriorPersisted;
        }

        // The buildings within the window dressing range: the ones the player can see into or reach in the first seconds of play.
        private const float EARLY_RELEASE_NEARBY_RANGE = OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE;

        private const float EARLY_RELEASE_MAXIMUM_WAIT_SECONDS = 60f;

        // Opens the loading screen once the player's own building and the nearby ones are built; the far ones finish behind it and the batch fix still runs when they are done.
        internal static IEnumerator ReleaseScreenWhenNearbyBuilt(string regionSceneName, string savedInsideId)
        {
            float startedAt = Time.realtimeSinceStartup;
            float giveUpAt = Time.time + EARLY_RELEASE_MAXIMUM_WAIT_SECONDS;
            SeamlessInteriorInstance environmentSource = null;
            int stillBuilding = 0;
            while (SeamlessInteriorsMod.s_ScreenHeldBlack && Time.time < giveUpAt)
            {
                if (NearbyBuildingsBuilt(regionSceneName, savedInsideId, out environmentSource, out stillBuilding)) break;
                yield return null;
            }

            // Every building done: the batch environment fix opens the screen as before.
            if (!SeamlessInteriorsMod.s_ScreenHeldBlack || environmentSource == null || stillBuilding == 0) yield break;

            // A couple more frames, so the renderers come up.
            yield return null;
            yield return null;
            if (!SeamlessInteriorsMod.s_ScreenHeldBlack) yield break;

            Environment.UpdateGlobalEnvironment(environmentSource);
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != regionSceneName) continue;
                if (!IsBuiltForPlay(instance) || instance.MasterInterior == null) continue;
                Environment.ShowCloneRenderers(instance);
                Interactivity.RestoreInteriorItemColliders(instance);
            }
            OutsideInFrost.PrewarmBuildingFrostSheet();

            LoadingScreen.ReleaseHeldScreen();
            CameraFade.FadeIn(0.5f, 0f, null);
            MelonCoroutines.Start(PlayerLocation.FinishPendingArrival());
            ModLogger.Info($"[SCREEN-RELEASE] Early: the player's building and those within {EARLY_RELEASE_NEARBY_RANGE:F0} m are built, opening the screen; {stillBuilding} far buildings finish behind it (waited {(Time.realtimeSinceStartup - startedAt) * 1000f:F0} ms).");
        }

        // True when the saved-inside building and every building near the player are built and at least one of them can lend the environment fix.
        private static bool NearbyBuildingsBuilt(string regionSceneName, string savedInsideId, out SeamlessInteriorInstance environmentSource, out int stillBuilding)
        {
            environmentSource = null;
            stillBuilding = 0;
            Vector3 playerPosition;
            if (!TryGetPlacedPlayerPosition(out playerPosition)) return false;

            float nearestBuilt = float.MaxValue;
            float nearbySquared = EARLY_RELEASE_NEARBY_RANGE * EARLY_RELEASE_NEARBY_RANGE;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != regionSceneName) continue;
                bool savedInside = instance.Config.ResolvedInstanceId == savedInsideId;
                float squaredDistance = NoGarbageMath.SquaredLength(NoGarbageMath.Sub(instance.Config.FallbackPosition, playerPosition));
                if (IsBuiltForPlay(instance))
                {
                    if (savedInside) { environmentSource = instance; nearestBuilt = -1f; }
                    else if (squaredDistance < nearestBuilt) { environmentSource = instance; nearestBuilt = squaredDistance; }
                    continue;
                }
                // A building left for later (OnDemandBuild.cs) is not waited for; the templates prepared for it are.
                if (OnDemandBuild.s_TemplatePrewarmPending) return false;
                if (!savedInside && !instance.BuildQueued && !instance.IsCloningRoutineActive) continue;
                if (savedInside || squaredDistance <= nearbySquared) return false;
                stillBuilding++;
            }
            return environmentSource != null;
        }

        // Closes what OnSceneWasInitialized opened for the persist flow; one release is enough however many buildings the region reattached.
        private static bool s_PersistReleasePending = false;

        private static IEnumerator ReleaseLoadingScreenAfterPersist(string regionSceneName)
        {
            if (s_PersistReleasePending) yield break;
            s_PersistReleasePending = true;

            // Wait for every building in this region: some clones come from the persist cache, others are rebuilt by Run().
            float timeout = 30f;
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                bool allDone = true;
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance.Config.ExteriorSceneName != regionSceneName) continue;

                    if (instance.IsCloningRoutineActive || instance.InteriorPersisted || instance.BuildQueued)
                    {
                        allDone = false;
                        break;
                    }
                }
                if (allDone) break;

                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
            }

            s_PersistReleasePending = false;

            // A Run() in flight owns the release: it calls Environment.TryBatchUpdateEnvironment when
            // it finishes, and that does the full job including the environment fix.
            if (Safehouse.IsAnyCloningActive()) yield break;

            ModServices.SceneScan.SetLoadPhase(false);

            if (SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                OutsideInFrost.PrewarmBuildingFrostSheet();
                LoadingScreen.ReleaseHeldScreen();
                CameraFade.FadeIn(0.5f, 0f, null);
                MelonCoroutines.Start(PlayerLocation.FinishPendingArrival());

                if (ModLogger.IsVerbose)
                    ModLogger.Info("[SCREEN-RELEASE] Persist flow: clones reattached, opening the screen.");
            }
        }

        private static IEnumerator ScreenHoldFailsafe()
        {
            float maximumWait = 60f;
            float waited = 0f;
            while (SeamlessInteriorsMod.s_ScreenHeldBlack && waited < maximumWait)
            {
                yield return new WaitForSeconds(1f);
                waited += 1f;
            }

            if (SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                ModLogger.Warning("[SCREEN-FAILSAFE] 60 seconds elapsed, force-opening the screen!");
                LoadingScreen.ReleaseHeldScreen();
                CameraFade.FadeIn(0.5f, 0f, null);
            }

            // An early-opened screen leaves far buildings building: their scans keep sharing the load window until they are done.
            while (Safehouse.IsAnyCloningActive() && waited < maximumWait)
            {
                yield return new WaitForSeconds(1f);
                waited += 1f;
            }

            // The load window has to be closed here too: if Environment.TryBatchUpdateEnvironment never
            // completes, stale scan results must not be used for the rest of the session.
            ModServices.SceneScan.SetLoadPhase(false);
        }

        // Drops the cached scene references that the unload makes stale.
        internal static void InvalidateCachesOnUnload(bool unloadedSupportedExterior)
        {
            if (unloadedSupportedExterior || !ModServices.SceneScan.InLoadPhase)
            {
                ModServices.SceneScan.InvalidateAll();
                ModServices.PlayerRefs.Reset();
                InteriorCloneLighting.PruneStrippedMaterialCache();
            }
            else
            {
                ModServices.SceneScan.InvalidateVolatile();
            }
        }

        // Forgets what belonged to the region being torn down.
        internal static void ForgetUnloadedRegionState(bool unloadedSupportedExterior)
        {
            // A queued gear restore describes the region being torn down and is dropped so it is not replayed into the next one.
            if (unloadedSupportedExterior)
                PreventGearManagerDuplicationPatch.DiscardDeferred();

            // Builds asked for in the region being torn down, and its one-time load batch, go with it (OnDemandBuild.cs).
            if (unloadedSupportedExterior)
            {
                OnDemandBuild.ResetPriorityBuild();
                Environment.ForgetRegionBatch();
                ModServices.FrozenTime.ResetClosedInteriorClock();
            }

            // The game's "junk cleared" flag goes back to the region's own value before the
            // next scene's restore reads it. (see Junk.cs)
            if (unloadedSupportedExterior)
                Junk.EndJunkFlagView();

            // The chimneys and shell renderers the exterior fire effects were driving go with the
            // region. (see ExteriorFireEffects.cs)
            if (unloadedSupportedExterior)
                ExteriorFireEffects.ForgetExteriorFireEffects();

            // The shells measured for window dressing go with the region.
            if (unloadedSupportedExterior)
                OutsideInRecess.ForgetShellWorldMeshes();

            // The region records read for pre-mod save lookups go with the region.
            if (unloadedSupportedExterior)
                LegacyImport.ForgetLegacyRegionSaves();
        }

        // Moves a finished clone out of the scene so it survives the unload.
        internal static void KeepFinishedInteriorAlive(SeamlessInteriorInstance instance)
        {
            // PERSIST: keep the finished clone alive across the scene change so
            // it does not have to be rebuilt from scratch on the way back.
            UnityEngine.Object.DontDestroyOnLoad(instance.MasterInterior);
            instance.MasterInterior.SetActive(false);
            instance.InteriorPersisted = true;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PERSIST] {instance.Config.InteriorSceneBaseName} moved to DontDestroyOnLoad.");

            // Scene-bound references are dead; only the clone itself survives.
            instance.ExteriorShell = null;
            instance.ExteriorEffects = null;
            instance.WatchdogStarted = false;

            // Those objects belonged to the region being torn down, so the next show pass must look again instead of trusting dead references.
            instance.HiddenOutsiders.Clear();
            instance.OutsidersRecorded = false;

            // Retire the running watchdog by bumping WatchdogGeneration, so it does not keep ticking in the next scene next to a second one.
            instance.WatchdogGeneration++;

            if (instance.CustomKillers != null) instance.CustomKillers.Clear();
            instance.BuildQueued = false;
        }

        // Resets a building whose unfinished clone is destroyed with the scene.
        internal static void ForgetDestroyedInterior(SeamlessInteriorInstance instance)
        {
            instance.RunCompleted = false;
            instance.ExteriorShell = null;
            instance.ExteriorEffects = null;
            instance.MasterInterior = null;
            instance.InteriorTrigger = null;
            instance.SceneDisabledRenderers.Clear();
            instance.WatchdogStarted = false;
            instance.WatchdogGeneration++;
            instance.InteriorPersisted = false;

            // The clone is gone and its contents with it, so the next Run() has to fill it again (the persist path deliberately does not reset this).
            instance.ContentHydrated = false;
            instance.HydrationInProgress = false;
            instance.FiresRestored = false;
            instance.BuildQueued = false;
            instance.SpawnedPlaceableGuids.Clear();
            instance.LegacyRemovedGuids.Clear();
            instance.SpawnedShouldBeActive.Clear();
            instance.ClearOrphans();
            instance.ClearLightingModeParts();
            instance.LegacyImport = LegacyImportState.Unknown;
            instance.LegacySource = LegacySourceKind.None;
            instance.LegacySourceId = null;
            instance.LegacyRawBlob = null;

            // The clone was destroyed, so the references to the hidden junk objects are dead and the new clone takes its state from the save file.
            instance.JunkCleared = false;
            instance.JunkClearedObjects.Clear();

            // See the persist path above: the objects this list names went with the
            // old scene.
            instance.HiddenOutsiders.Clear();
            instance.OutsidersRecorded = false;

            if (instance.CustomKillers != null) instance.CustomKillers.Clear();
        }

        // Cloning needs a valid player position, so it waits for the player to be placed
        // in the world before Run() starts.
        private static IEnumerator WaitForPlayerThenRun(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            // Shorter wait when the player is inside - start loading straight away.
            float timeout = playerSavedInside ? 2f : 10f;
            float elapsed = 0f;

            while (elapsed < timeout)
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null && playerTransform.position.sqrMagnitude > 1f) break;

                yield return null;
                elapsed += 0.5f;
            }

            // A parked clone is not where the game put the player; hold them at the shell (real ground) until the early activation in Run moves them inside.
            if (playerSavedInside && instance.Config.IsParked)
            {
                var playerManager = GameManager.GetPlayerManagerComponent();
                Transform playerTransform = GameManager.GetPlayerTransform();

                if (playerManager != null && playerTransform != null)
                {
                    playerManager.TeleportPlayer(instance.Config.FallbackPosition, playerTransform.rotation);
                    ModLogger.Info($"[PARK] {instance.Config.ResolvedInstanceId}: player held at the shell until the parked clone is built.");
                }
            }

            // A door or another mod may have asked for this building first (OnDemandBuild.cs).
            if (instance.RunCompleted || instance.IsCloningRoutineActive)
            {
                if (instance.RunCompleted) instance.BuildQueued = false;
                yield break;
            }

            MelonCoroutines.Start(InteriorBuilder.Run(instance, playerSavedInside));
        }

        private static IEnumerator FadeScreenForInteriorLoad(SeamlessInteriorInstance instance)
        {
            // Black out immediately; FadeOut after BurnInBlack is harmless, they stack.
            Il2Cpp.CameraFade.FadeOut(0f, 0f, null);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: screen blacked out, loading the clone scene...");

            // Wait for Run() to complete.
            float maximumWait = 30f;
            float waited = 0f;
            while (!instance.RunCompleted && waited < maximumWait)
            {
                yield return new WaitForSeconds(0.2f);
                waited += 0.2f;
            }

            // A couple more frames, so the renderers come up.
            yield return null;
            yield return null;

            // Fade the screen back in - BUT only if s_ScreenHeldBlack is false.
            // If it is still true, Environment.TryBatchUpdateEnvironment will do it.
            if (!SeamlessInteriorsMod.s_ScreenHeldBlack)
            {
                Il2Cpp.CameraFade.FadeIn(0.5f, 0f, null);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: clone scene ready, opening the screen.");
            }
            else if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[FADE] {instance.Config.ResolvedInstanceId}: clone scene ready but other instances are still pending, the screen was not opened.");
            }
        }

        // Brings a clone that survived the scene change (see PERSIST above) back into the
        // new region scene, instead of rebuilding it from scratch.
        private static IEnumerator ReattachPersistedInterior(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            // Keep the wait very short when the player is inside.
            float timeout = playerSavedInside ? 2f : 10f;
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null && playerTransform.position.sqrMagnitude > 1f) break;
                yield return null;
                elapsed += 0.5f;
            }

            var exteriorScene = SceneRootView.RealSceneByName(instance.Config.ExteriorSceneName);
            if (exteriorScene.isLoaded && instance.MasterInterior != null)
            {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance.MasterInterior, exteriorScene);
            }

            Environment.AlignWithExteriorShell(instance);

            // Player inside: activate immediately and close the shell.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                instance.MasterInterior.SetActive(true);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

                // Back from another scene through one of the building's doors.
                if (PlayerLocation.TryTakePendingArrival(instance, out Vector3 arrival, false))
                {
                    yield return null;   // colliders up first
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(InteriorQueries.EnsureAboveGround(arrival, instance), GameManager.GetPlayerTransform().rotation);
                }
            }

            RefreshPersistedInteriorBounds(instance);

            instance.InteriorPersisted = false;

            // Put this clone's fires back in front of FireManager: the persist path does not go through Run(), and a fire not in its lists is left out of the next save.
            RoomFireSave.RegisterCloneFiresWithManager();

            // In the persist flow the clone survives, so the junk state is re-synchronised from the save file.
            Junk.RestoreJunkState(instance);

            // A persisted clone normally still holds its content, so this is a no-op except when the player never went near the building and is put straight back inside.
            if (playerSavedInside)
                Hydration.EnsureHydratedNow(instance, "persisted + player saved inside");

            Visibility.InitializeVisibilityAndWatchdog(instance);

            // Release the loading screen and the shared scan window on the persist path, which does not go through Run(); Environment.TryBatchUpdateEnvironment is avoided because its orphan cleanup would destroy objects the game is still restoring.
            MelonCoroutines.Start(ReleaseLoadingScreenAfterPersist(instance.Config.ExteriorSceneName));

            PutPlayerBackAfterPersist(instance);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PERSIST] Clone interior reattached to {instance.Config.ExteriorSceneName}: {instance.Config.InteriorSceneBaseName}");
        }

        // Finds the kept clone's trigger again and refreshes its bounds and weather killers.
        private static void RefreshPersistedInteriorBounds(SeamlessInteriorInstance instance)
        {
            // The trigger reference was lost with the old scene; recover it from the clone.
            if (instance.InteriorTrigger == null && instance.MasterInterior != null)
            {
                var killer = instance.MasterInterior.transform.Find("ParticleKiller");
                if (killer != null)
                    instance.InteriorTrigger = killer.GetComponent<BoxCollider>();
            }

            Bounds interiorBounds = ShellMatching.ComputeLocalInteriorBounds(instance.MasterInterior, instance.Config.BoundsRadius);

            // Refresh the InteriorTrigger bounds with the padded version too
            // (used by the IsPositionInside fallback).
            if (instance.InteriorTrigger != null)
            {
                Bounds expandedBounds = interiorBounds;
                expandedBounds.Expand(InteriorWeather.TRIGGER_PADDING);
                instance.InteriorTrigger.center = expandedBounds.center;
                instance.InteriorTrigger.size = expandedBounds.size;
            }

            InteriorWeather.SetupWeatherParticleKillersOnly(instance, interiorBounds);

            Safehouse.ApplySafehouseCustomizationFix(instance);
        }

        // Puts a player inside the kept clone at the saved spot, or lifts them above the floor.
        private static void PutPlayerBackAfterPersist(SeamlessInteriorInstance instance)
        {
            // After a persist the player may be below the floor - correct with the saved position.
            Transform fixedPlayerTransform = GameManager.GetPlayerTransform();
            if (fixedPlayerTransform != null && instance.MasterInterior != null && instance.MasterInterior.activeSelf)
            {
                if (instance.IsPositionInside(fixedPlayerTransform.position))
                {
                    // PRIORITY 1: use the saved local-space position
                    // (only when the save belongs to this instance - see SaveData.GetSavedPlayerLocalPosition)
                    string instanceId = instance.Config.ResolvedInstanceId;
                    Vector3? savedLocalPosition = SaveData.GetSavedPlayerLocalPosition(instanceId);
                    Quaternion? savedLocalRotation = SaveData.GetSavedPlayerLocalRotation(instanceId);

                    if (savedLocalPosition.HasValue)
                    {
                        Vector3 restoredWorldPosition = instance.MasterInterior.transform.TransformPoint(savedLocalPosition.Value);
                        Quaternion restoredWorldRotation = savedLocalRotation.HasValue
                            ? instance.MasterInterior.transform.rotation * savedLocalRotation.Value
                            : fixedPlayerTransform.rotation;

                        GameManager.GetPlayerManagerComponent().TeleportPlayer(restoredWorldPosition, restoredWorldRotation);
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[PERSIST-FIX] Corrected using the saved local position: {restoredWorldPosition}");
                    }
                    else
                    {
                        // Fallback: EnsureAboveGround
                        Vector3 correctedPosition = InteriorQueries.EnsureAboveGround(fixedPlayerTransform.position, instance);
                        if (correctedPosition.y - fixedPlayerTransform.position.y > 0.1f)
                        {
                            fixedPlayerTransform.position = correctedPosition;
                            if (ModLogger.IsVerbose)
                                ModLogger.Info($"[PERSIST-FIX] Player Y corrected (fallback): {correctedPosition}");
                        }
                    }
                }
            }
        }
    }
}
