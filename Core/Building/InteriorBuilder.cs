using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Builds one building's room from its interior scene.
    internal static class InteriorBuilder
    {
        // The full clone pipeline for one building: load the interior scene, clone it, align it with the shell, roll the loot, restore the saved data and hand it to the visibility watchdog.
        internal static IEnumerator Run(SeamlessInteriorInstance instance, bool playerSavedInside = false)
        {
            if (instance.IsCloningRoutineActive) yield break;
            instance.IsCloningRoutineActive = true;
            var trace = PerfTrace.Start();
            trace?.Begin();

            // First: does the data on disk belong to this playthrough? The game reuses slot names of deleted saves; runs once per save (see SaveIdentity.cs).
            SaveIdentity.EnsureSaveIdentity();

            Spawning.CheckNewGameLootLock(instance);
            trace?.End("identity");

            // Wait for the scene load lock through IsLoadingInteriorScene, so a lock left by an interrupted load cannot stop the remaining buildings from being cloned.
            while (SeamlessInteriorsMod.IsLoadingInteriorScene || OnDemandBuild.IsWaitingBehindPriorityBuild(instance))
                yield return null;

            float sceneWait = Time.realtimeSinceStartup;
            SeamlessInteriorsMod.TakeSceneLoadLock();
            OnDemandBuild.NotePriorityBuildTookLock(instance);
            yield return InteriorTemplates.LoadInteriorScenes(instance);
            SeamlessInteriorsMod.ReleaseSceneLoadLock();
            if (trace != null) trace.Add("scene-load(wall-clock)", (Time.realtimeSinceStartup - sceneWait) * 1000.0);
            trace?.Begin();

            // If the game tried to restore the region's loose gear while that scene was
            // coming in, it was turned away - run it now that the window has closed.
            PreventGearManagerDuplicationPatch.ReplayIfDeferred();

            // During play the strip is spread over frames; behind the loading screen or with the player inside it runs at once.
            bool spreadOverFrames = !playerSavedInside && !SeamlessInteriorsMod.s_ScreenHeldBlack && !OnDemandBuild.IsDoorBuildHoldingScreen;
            yield return Environment.PrepareMasterInterior(instance, spreadOverFrames);
            if (instance.MasterInterior == null) { instance.IsCloningRoutineActive = false; instance.BuildQueued = false; OnDemandBuild.FinishPriorityBuild(instance); yield break; }
            if (spreadOverFrames) yield return null;
            long stepStart = PerfProbe.Begin();
            Environment.AlignWithExteriorShell(instance);
            PerfProbe.Step("align", stepStart);
            trace?.End("prepare");

            // Early activation: if the player saved inside this scene, activate MasterInterior right away and move the player to the spawn position.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                instance.MasterInterior.SetActive(true);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

                // Move the player to the position they saved at (and keep them off the floor).
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform != null)
                {
                    // One frame, so the colliders become active.
                    yield return null;

                    PlacePlayerInSavedRoom(instance, playerTransform);
                }

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[EARLY-ACTIVATE] Run flow: {instance.Config.ResolvedInstanceId} activated early, the player was spawned inside.");
            }

            trace?.Begin();
            stepStart = PerfProbe.Begin();
            Spawning.HandleInitialPlaceables(instance);
            PerfProbe.Step("first-furniture", stepStart);
            trace?.End("first-furniture");
            // Behind the loading screen every building takes the short waits of the one the player loaded in: nobody sees it, and the long ones kept the screen black for seconds.
            if (!playerSavedInside && !SeamlessInteriorsMod.s_ScreenHeldBlack && !OnDemandBuild.IsUrgentBuild(instance))
                yield return new WaitForSeconds(0.5f);
            else
                yield return null;

            ImportSavedContents(instance, trace);
            yield return null;
            ActivateInteriorUnseen(instance, trace);

            // Give container Awake time to fire.
            // Minimal wait when the player is inside or the loading screen is up; the normal delay otherwise.
            if (!playerSavedInside && !SeamlessInteriorsMod.s_ScreenHeldBlack && !OnDemandBuild.IsUrgentBuild(instance))
                yield return new WaitForSeconds(3f);
            else
                yield return new WaitForSeconds(0.5f);

#if SI_MULTIPLAYER
            if (MultiplayerCompat.IsInstalled) Hydration.GuardedCall(() => SharedWorld.RememberAuthoredGuids(instance), instance.Config.ResolvedInstanceId, "authored ids");
#endif

            long stepStartAfterEnvironment = PrepareRoomEnvironment(instance, playerSavedInside, trace);

            long stepStartAfterHandover = HandOverBuiltBuilding(instance, trace, stepStartAfterEnvironment);

            FinishBuilding(instance, playerSavedInside, trace, stepStartAfterHandover);
        }

        // Puts the player back where they saved, or at the best spot known inside this building.
        private static void PlacePlayerInSavedRoom(SeamlessInteriorInstance instance, Transform playerTransform)
        {
            Vector3 safePosition;
            Quaternion safeRotation = playerTransform.rotation;

            // PRIORITY 1: the saved local-space position (most reliable)
            // (only when the save belongs to this instance - see SaveData.GetSavedPlayerLocalPosition)
            string instanceId = instance.Config.ResolvedInstanceId;
            Vector3? savedLocalPosition = SaveData.GetSavedPlayerLocalPosition(instanceId);
            Quaternion? savedLocalRotation = SaveData.GetSavedPlayerLocalRotation(instanceId);

            // PRIORITY 0: back from another scene through one of the building's doors.
            if (PlayerLocation.TryTakePendingArrival(instance, out Vector3 arrival, false))
            {
                safePosition = InteriorQueries.EnsureAboveGround(arrival, instance);
            }
            else if (savedLocalPosition.HasValue && instance.MasterInterior != null)
            {
                // Convert the local position into the current clone's world space.
                safePosition = instance.MasterInterior.transform.TransformPoint(savedLocalPosition.Value);
                if (savedLocalRotation.HasValue)
                    safeRotation = instance.MasterInterior.transform.rotation * savedLocalRotation.Value;

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[EARLY-ACTIVATE] Used the saved local position: local={savedLocalPosition.Value} -> world={safePosition}");
            }
            // Priority 1b: no record of where in the room, but the save's own position stands in this parked room, so that spot is where the player was (asked of the real box now that the shell is bound).
            else if (SaveData.s_SavePositionInParkedRoom.HasValue && SaveData.s_SavePositionInParkedRoomId == instanceId
                     && instance.IsPositionInParkedRoom(SaveData.s_SavePositionInParkedRoom.Value, 0f))
            {
                safePosition = InteriorQueries.EnsureAboveGround(SaveData.s_SavePositionInParkedRoom.Value, instance);
                var savedPlayerManager = GameManager.GetPlayerManagerComponent();
                if (savedPlayerManager != null) safeRotation = savedPlayerManager.m_SaveGameRotation;

                ModLogger.Info($"[EARLY-ACTIVATE] {instanceId}: player put back at the save file's own position in the room (X {safePosition.x:F1}, Z {safePosition.z:F1}).");
            }
            // PRIORITY 2: the EntrySpawnPosition fallback
            else if (instance.Config.EntrySpawnPosition != Vector3.zero)
            {
                safePosition = InteriorQueries.EnsureAboveGround(ParkedRoomYaw.ParkedInteriorPoint(instance, instance.Config.EntrySpawnPosition), instance);
            }
            // PRIORITY 3: lift the current position onto the floor
            else
            {
                safePosition = InteriorQueries.EnsureAboveGround(playerTransform.position, instance);
            }

            GameManager.GetPlayerManagerComponent().TeleportPlayer(safePosition, safeRotation);
        }

        // Checks for pre-mod data, rolls and deduplicates spawns and restores the scene's save data.
        private static void ImportSavedContents(SeamlessInteriorInstance instance, PerfTrace trace)
        {
            trace?.Begin();
            long stepStart = PerfProbe.Begin();
            // Pre-mod save check, before Spawning.ProcessSpawnsAndDeduplication: a building visited in the original interior must not roll fresh loot; the data is imported later during hydration.
            LegacyImport.ProbeLegacySave(instance);
            if (LegacyImport.IsLegacyImportPending(instance)) Spawning.SetLootGenerated(instance.Config, true);

            trace?.End("legacy-save");

            // The template's own ids, while it still has them (VanillaIndex.cs).
            VanillaIndex.CaptureVanillaFacts(instance);
#if SI_MULTIPLAYER
            if (MultiplayerCompat.IsInstalled) Hydration.GuardedCall(() => SharedLoot.RememberRoomLoot(instance), instance.Config.ResolvedInstanceId, "random sets");
#endif
            stepStart = PerfProbe.Step("legacy-check+facts", stepStart);
            trace?.Begin();
            Spawning.ProcessSpawnsAndDeduplication(instance, trace);
            stepStart = PerfProbe.Step("spawns+dedup", stepStart);

            trace?.Begin();
            RoomGearSave.DisableInteriorContainerSerialization(instance.MasterInterior);
            RoomFireSave.RestoreSceneSaveData(instance);
            PerfProbe.Step("scene-save-restore", stepStart);
            trace?.End("save-restore");
        }

        // Rolls the loot and switches the clone on with its renderers off, so container Awake runs.
        private static void ActivateInteriorUnseen(SeamlessInteriorInstance instance, PerfTrace trace)
        {
            long stepStart = PerfProbe.Begin();

            // Nothing saved yet: the interior loads for mods as on a first visit, before the spawn roll (SceneLoadReplay.cs).
            trace?.Begin();
            if (!Spawning.HasPersistedLootRecord(instance))
                SceneLoadReplay.LoadBuildingContentForMods(instance);
            stepStart = PerfProbe.Step("content-for-mods", stepStart);
            trace?.End("content-for-mods");
            trace?.Begin();

            // Activate the scene invisibly (so container Awake fires) with the renderers
            // switched off, so the player does not notice.
            if (instance.MasterInterior != null && !instance.MasterInterior.activeSelf)
            {
                // Loot roll before SetActive, while the clone scene is inactive; it only toggles candidate GameObjects and writes the "loot generated" flag.
                Spawning.PerformInitialLootRoll(instance);

                // The existence of the gear JSON (or a pending pre-mod import) decides whether this was saved before; this block must stay conditional, since destroying the component on the first generation crashed the game.
                bool hasExistingSave = Spawning.HasPersistedLootRecord(instance);

                // Last moment the random spawn filters still exist: replay what the player's own save chose before they are destroyed.
                LegacyTranscoder.ApplyLegacyRandomSpawns(instance);

                if (hasExistingSave)
                {
                    var allRandomSpawnObjects = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.RandomSpawnObject>(true);
                    int randomSpawnObjectCount = 0;
                    foreach (var randomSpawnObject in allRandomSpawnObjects)
                    {
                        if (randomSpawnObject != null)
                        {
                            UnityEngine.Object.DestroyImmediate(randomSpawnObject);
                            randomSpawnObjectCount++;
                        }
                    }
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[RSO-CLEANUP] {instance.Config.InteriorSceneBaseName}: {randomSpawnObjectCount} RSO components destroyed before SetActive.");
                }

                foreach (var renderer in ModServices.InteriorScan.Renderers(instance.MasterInterior))
                    if (renderer != null) renderer.enabled = false;

                // Its lights would shine through the walls onto the snow outside until the room closes again.
                OnDemandBuild.HoldLightsOffWhileBuilding(instance);
                stepStart = PerfProbe.Step("loot-roll+hide", stepStart);

                instance.MasterInterior.SetActive(true);
                stepStart = PerfProbe.Step("first-switch-on", stepStart);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[GEAR-INIT] {instance.Config.InteriorSceneBaseName} activated invisibly (to trigger container Awake).");
            }
            // Template loot with live physics would fall once the room's colliders go off.
            GearLeak.FreezeGearPhysicsIn(instance.MasterInterior);
            PerfProbe.Step("freeze-physics", stepStart);
            trace?.End("loot-activation");
        }

        // Weather, perimeter and lightmaps of the room; returns the last step's timestamp.
        private static long PrepareRoomEnvironment(SeamlessInteriorInstance instance, bool playerSavedInside, PerfTrace trace)
        {
            // Do not enable the renderers yet: lightmap stripping and the environment fix come first.

            trace?.Begin();
            long stepStart = PerfProbe.Begin();
            Bounds interiorBounds = ShellMatching.ComputeLocalInteriorBounds(instance.MasterInterior, instance.Config.BoundsRadius);

            InteriorWeather.SetupWeatherAndParticles(instance, interiorBounds);

            Environment.AutoResolveOverlappingExternalObjects(instance);

            Environment.SetupSolidPerimeter(instance, interiorBounds);

            // The environment fix itself runs in one batch once all buildings are built.
            InteriorCloneLighting.StripBakedLightmaps(instance);
            stepStart = PerfProbe.Step("bounds-weather-perimeter-lightmaps", stepStart);

            // Player is in this scene: bring the renderers and the environment up
            // immediately, no waiting.
            if (playerSavedInside && instance.MasterInterior != null)
            {
                Environment.UpdateGlobalEnvironment(instance);
                Environment.ShowCloneRenderers(instance);

                // Renderers were enabled unconditionally, so the colliders must be too (see Interactivity.cs).
                Interactivity.RestoreInteriorItemColliders(instance);
            }
            trace?.End("light-weather-environment");
            trace?.Begin();
            return stepStart;
        }

        // Marks the building as built, runs the follow-up cleanups and returns the last step's timestamp.
        private static long HandOverBuiltBuilding(SeamlessInteriorInstance instance, PerfTrace trace, long stepStart)
        {
            // Otherwise the renderers stay off - they come up in the batched
            // Environment.UpdateGlobalEnvironment call.
            instance.IsCloningRoutineActive = false;
            instance.RunCompleted = true;
            instance.BuiltAtFrame = Time.frameCount;
            instance.BuildQueued = false;
            OnDemandBuild.FinishPriorityBuild(instance);
            Hydration.GuardedCall(() => RoomPlaceableSave.ClaimWaitingMoves(instance), instance.Config.ResolvedInstanceId, "moved object handover");
            VanillaIndex.UpdateVanillaFacts(instance);
            stepStart = PerfProbe.Step("handover+facts", stepStart);

            // Check whether all instances are ready; if so, run the batched environment fix.
            if (Environment.IsRegionBatchDone) OnDemandBuild.FinishBuildAfterLoad(instance);
            else MelonCoroutines.Start(Environment.TryBatchUpdateEnvironment());
            stepStart = PerfProbe.Step("finish-build", stepStart);

            // Scene-wide cleanups: these run once per scene, not once per building
            // (see Spawning.ResetSceneWideCleanupState).
            Spawning.CleanupOrphanPlaceables();
            stepStart = PerfProbe.Step("orphan-furniture-cleanup", stepStart);
            Spawning.CleanupLostAndFoundBoxes();
            stepStart = PerfProbe.Step("lost-and-found-cleanup", stepStart);

            Safehouse.ApplySafehouseCustomizationFix(instance);
            stepStart = PerfProbe.Step("safehouse-fix", stepStart);
            trace?.End("cleanup");
            trace?.Begin();
            return stepStart;
        }

        // Asks for the contents, starts the visibility watchdog and shows a building finished during play.
        private static void FinishBuilding(SeamlessInteriorInstance instance, bool playerSavedInside, PerfTrace trace, long stepStart)
        {
            // Content: placed furniture, loose items, container contents and the interaction and junk state, from the mod's own JSON per building; filled lazily (Hydration.cs) except for the building the player saved inside.
            if (SeamlessInteriorsMod.IsLazyContentEnabled && !playerSavedInside)
            {
                // Covers the case where the player loaded in already standing next to the
                // building; otherwise the watchdog's distance check picks it up later.
                Transform hydratePlayerTransform = GameManager.GetPlayerTransform();
                if (hydratePlayerTransform != null)
                {
                    float distance = Vector3.Distance(hydratePlayerTransform.position, instance.Config.FallbackPosition);
                    Hydration.MaybeRequestHydrationByDistance(instance, distance);
                }
            }
            else
            {
                Hydration.EnsureHydratedNow(instance, playerSavedInside ? "player saved inside" : "lazy loading off");
            }

            stepStart = PerfProbe.Step("hydrate-request", stepStart);
            trace?.End("hydrate-request");
            trace?.Begin();
            Visibility.InitializeVisibilityAndWatchdog(instance);
            OnDemandBuild.ReleaseLightsHeldOffWhileBuilding(instance);
            stepStart = PerfProbe.Step("visibility-init", stepStart);

            // The screen is open, so the environment was already fixed for it: a building finished
            // behind it shows itself instead of waiting for the rest of the region.
            if (!SeamlessInteriorsMod.s_ScreenHeldBlack && !playerSavedInside && instance.MasterInterior != null)
            {
                Environment.ShowCloneRenderers(instance);
                Interactivity.RestoreInteriorItemColliders(instance);
                PerfProbe.Step("show-renderers+colliders", stepStart);
            }

            // Fix the wind audio once Run() finishes in a new save.
            MelonCoroutines.Start(InteriorWeather.FixWindAfterRun(instance));

            if (trace != null)
            {
                trace.End("visibility-watchdog");
                trace.Log("PERF-LOAD", instance.Config.ResolvedInstanceId,
                    $"items={ModServices.InteriorScan.Gear(instance.MasterInterior).Length} furniture={ModServices.InteriorScan.Placeables(instance.MasterInterior).Length} inside={playerSavedInside}");
            }
        }
    }
}
