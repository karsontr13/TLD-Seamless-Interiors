using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class Visibility
    {
        // ─── Initial visibility sync and watchdog ───

        internal static void InitializeVisibilityAndWatchdog(SeamlessInteriorInstance instance)
        {
            try { Environment.ReviveHiddenPlacedDecorations(instance); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[PLACED-FIX] {instance.Config.ResolvedInstanceId}", exception); }

            // Prefer the real player position; fall back to the transform-less path
            // when the player has not been placed in the world yet.
            PlayerManager pmInit = GameManager.GetPlayerManagerComponent();
            if (pmInit != null && pmInit.transform.position.sqrMagnitude > 1f)
            {
                ApplyInitialSyncState(instance, pmInit.transform.position);
            }
            else
            {
                ApplyInitialSyncState(instance);
            }

            MelonCoroutines.Start(DelayedInitialVisibilityCheck(instance));
            MelonCoroutines.Start(DelayedSaveLoadVisibilityFix(instance));

            if (!instance.WatchdogStarted)
            {
                instance.WatchdogStarted = true;
                MelonCoroutines.Start(VisibilityWatchdog(instance));
            }
        }

        // Hiding outside-world objects is decided per object independently of order: an object stays hidden if it is in the hide list of any active clone and is shown if it is in none.
        internal static readonly System.Collections.Generic.HashSet<int> s_ExternalHideSet =
            new System.Collections.Generic.HashSet<int>();

        public static void SyncExternalHiddenObjects()
        {
            // Drop anything that has since become part of a clone: such decorations were added to the hide list before adoption and would be switched off again on every sync.
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.ResolvedExternalHiddenObjects == null) continue;

                var list = instance.ResolvedExternalHiddenObjects;
                for (int innerIndex = list.Count - 1; innerIndex >= 0; innerIndex--)
                {
                    GameObject targetObject = list[innerIndex];
                    if (targetObject == null) { list.RemoveAt(innerIndex); continue; }
                    if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(targetObject.transform)) { list.RemoveAt(innerIndex); continue; }
                    // Nor anything of the mod's own. See Environment.IsOwnPortalObject.
                    if (Environment.IsOwnPortalObject(targetObject)) { list.RemoveAt(innerIndex); continue; }
                    // Picked up since: it belongs to the backpack now and must stay off.
                    if (ModServices.PlayerRefs.IsPlayerRoot(targetObject.transform.root)) list.RemoveAt(innerIndex);
                }
            }

            // 1) Union of the hide lists of the clones that are currently active.
            s_ExternalHideSet.Clear();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (!instance.MasterInterior.activeSelf) continue;
                if (instance.ResolvedExternalHiddenObjects == null) continue;

                foreach (var targetObject in instance.ResolvedExternalHiddenObjects)
                    if (targetObject != null) s_ExternalHideSet.Add(targetObject.GetInstanceID());
            }

            // 2) Apply that union to every list.
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.ResolvedExternalHiddenObjects == null) continue;

                foreach (var targetObject in instance.ResolvedExternalHiddenObjects)
                {
                    if (targetObject == null) continue;
                    bool shouldHide = s_ExternalHideSet.Contains(targetObject.GetInstanceID());
                    if (IsAnimatedDoorPart(targetObject)) { SetPartsHidden(targetObject, shouldHide); continue; }
                    if (targetObject.activeSelf != shouldHide) continue; // already in the right state
                    targetObject.SetActive(!shouldHide);
                }
            }
        }

        // Door leaves replay their opening tween on OnEnable: hide their renderers and colliders instead.
        private static readonly Dictionary<int, bool> s_DoorPartCache = new Dictionary<int, bool>();
        private static readonly Dictionary<int, List<Component>> s_DoorPartsHidden = new Dictionary<int, List<Component>>();

        private static bool IsAnimatedDoorPart(GameObject targetObject)
        {
            int unityId = targetObject.GetInstanceID();
            if (!s_DoorPartCache.TryGetValue(unityId, out bool door))
            {
                door = targetObject.GetComponentInParent<OpenClose>(true) != null || targetObject.GetComponentInParent<ObjectAnim>(true) != null
                    || targetObject.GetComponentInChildren<OpenClose>(true) != null;
                s_DoorPartCache[unityId] = door;
            }
            return door;
        }

        private static void SetPartsHidden(GameObject targetObject, bool hide)
        {
            int unityId = targetObject.GetInstanceID();
            if (!hide && !targetObject.activeSelf) targetObject.SetActive(true);   // switched off by an older build
            if (hide)
            {
                if (s_DoorPartsHidden.ContainsKey(unityId)) return;
                var off = new List<Component>();   // only what was on, so an open door keeps its collider off
                foreach (var renderer in targetObject.GetComponents<Renderer>()) if (renderer != null && renderer.enabled) { renderer.enabled = false; off.Add(renderer); }
                foreach (var collider in targetObject.GetComponents<Collider>()) if (collider != null && !collider.isTrigger && collider.enabled) { collider.enabled = false; off.Add(collider); }
                s_DoorPartsHidden[unityId] = off;
            }
            else if (s_DoorPartsHidden.TryGetValue(unityId, out var off))
            {
                s_DoorPartsHidden.Remove(unityId);
                foreach (var component in off)
                {
                    if (component == null) continue;
                    var renderer = component.TryCast<Renderer>(); if (renderer != null) renderer.enabled = true;
                    var collider = component.TryCast<Collider>(); if (collider != null) collider.enabled = true;
                }
            }
        }

        // Full visibility setup used right after loading: decides inside or outside and puts the interior, shell, particle killers and audio flags into a consistent state.
        private static void ApplyInitialSyncState(SeamlessInteriorInstance instance, Vector3? overridePosition = null)
        {
            Vector3 position;
            if (overridePosition.HasValue) position = overridePosition.Value;
            else
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform == null) return;
                position = playerTransform.position;
            }

            if (instance.MasterInterior == null) return;
            // ExteriorShell may be null (sub-interiors can share a shell or have none); SeamlessInteriorsMod.ResolvePlayerInside lets the saved state outrank geometry after a load.
            bool isInside = SeamlessInteriorsMod.ResolvePlayerInside(instance, position);

            // Particle killers are only registered while the player is inside.
            var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();
            if (uniStorm != null && uniStorm.m_WeatherParticleManager != null && instance.CustomKillers != null)
            {
                foreach (var particleKiller in instance.CustomKillers)
                {
                    uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Remove(particleKiller);
                    if (isInside) uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Add(particleKiller);
                }
            }

            if (isInside)
            {
                // The player is about to see the inside, so contents cannot wait for the prefetch queue; normally a no-op because entering through a door already forced it.
                Hydration.EnsureHydratedNow(instance, "visibility sync: player inside");

                long stepStart = PerfProbe.Begin();
                instance.MasterInterior.SetActive(true);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);
                Spawning.SetInteriorItemsVisible(instance, true);
                stepStart = PerfProbe.Step("sync-show-items", stepStart);

                SyncExternalHiddenObjects();
                stepStart = PerfProbe.Step("sync-outside-objects", stepStart);

                // Player is inside after the load: set the global flags.
                PlayerLocation.MarkPlayerInside(instance, "visibility sync");
                stepStart = PerfProbe.Step("sync-mark-inside", stepStart);
                PlayerAudio.SetAudioOcclusion(true);
                PerfProbe.Step("sync-audio", stepStart);
            }
            else
            {
                // Hiding items and adopting stray objects must happen BEFORE
                // MasterInterior goes inactive; Spawning.HideInteriorCompletely guarantees that order.
                Spawning.HideInteriorCompletely(instance);
                if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(true);

                SyncExternalHiddenObjects();
            }

            // Audio occlusion is no longer handled here - only on door transitions (PortalPatches).
        }

        // Lightweight periodic update: only keeps the particle killers in sync with
        // whether the player is inside.
        private static void ApplyVisibilityState(SeamlessInteriorInstance instance, Vector3? overridePosition = null)
        {
            Vector3 position;
            if (overridePosition.HasValue) position = overridePosition.Value;
            else
            {
                Transform playerTransform = GameManager.GetPlayerTransform();
                if (playerTransform == null) return;
                position = playerTransform.position;
            }

            if (instance.MasterInterior == null) return;
            // ExteriorShell may be null (sub-interiors).

            ApplyParticleKillers(instance, instance.IsPositionInside(position));
        }

        // Adds or removes this building's kill zones from the weather manager, split out so a door transition can apply them on the spot instead of waiting for the watchdog.
        public static void ApplyParticleKillers(SeamlessInteriorInstance instance, bool isInside)
        {
            if (instance == null || instance.CustomKillers == null || instance.CustomKillers.Count == 0) return;

            var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();
            if (uniStorm == null || uniStorm.m_WeatherParticleManager == null) return;

            // Only touch the manager's list when the state actually changed; the first killer stands in for the whole set, which is added and removed together.
            bool isCurrentlyApplied = uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Contains(instance.CustomKillers[0]);

            if (isInside && !isCurrentlyApplied)
            {
                foreach (var particleKiller in instance.CustomKillers)
                    uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Add(particleKiller);
            }
            else if (!isInside && isCurrentlyApplied)
            {
                foreach (var particleKiller in instance.CustomKillers)
                    uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Remove(particleKiller);
            }
        }

        // The ten-second check: one timer for the region, not one per building. Ten seconds after a load every building is verified once, inside a single scan scope; a clone finishing later schedules a fresh batch.
        private static bool s_InitialCheckScheduled = false;

        // A region change bumps this, as WatchdogGeneration retires a watchdog, so the next region does not start a second coroutine while the first is waiting.
        private static int s_InitialCheckGeneration = 0;

        // Safety cap on waiting for the region to settle: a load interrupted halfway must
        // not leave this coroutine waiting for the rest of the session.
        private const float INITIAL_CHECK_SETTLE_TIMEOUT = 120f;

        private static IEnumerator DelayedInitialVisibilityCheck(SeamlessInteriorInstance instance)
        {
            // The caller is per building; the check is per region.
            if (s_InitialCheckScheduled) yield break;
            s_InitialCheckScheduled = true;

            int myGeneration = s_InitialCheckGeneration;

            float guard = Time.realtimeSinceStartup + INITIAL_CHECK_SETTLE_TIMEOUT;
            while (Time.realtimeSinceStartup < guard && (SeamlessInteriorsMod.s_ScreenHeldBlack || Safehouse.IsCloningNearPlayer()))
                yield return new WaitForSeconds(0.5f);

            yield return new WaitForSeconds(10f);

            // The region this was scheduled for is gone; whoever owns the new one has
            // scheduled its own.
            if (myGeneration != s_InitialCheckGeneration) yield break;

            s_InitialCheckScheduled = false;

            // Share the searches, spread the work: the scan scope stays open across frames while the per-building work yields on a frame budget; it has its own list because the stray sweep ticks in between.
            s_InitialCheckTargets.Clear();
            foreach (var interiorInstance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                // Buildings finished after this check schedule their own, so each building is checked once per region load.
                if (interiorInstance == null || !interiorInstance.RunCompleted || interiorInstance.IsCloningRoutineActive) continue;
                if (interiorInstance.MasterInterior == null || interiorInstance.InteriorPersisted || interiorInstance.InitialCheckDone) continue;
                interiorInstance.InitialCheckDone = true;
                s_InitialCheckTargets.Add(interiorInstance);
            }

            ModServices.SceneScan.Begin();
            try
            {
                // Showing the room the player stands in searches the whole scene twice; each search gets a frame of its own.
                if (IsPlayerRoomAwaitingFirstShow(s_InitialCheckTargets))
                {
                    long searchStart = PerfProbe.Begin();
                    ModServices.SceneScan.GearAll();
                    PerfProbe.Step("first-check-items-search", searchStart);
                    yield return null;

                    searchStart = PerfProbe.Begin();
                    ModServices.SceneScan.PlaceablesAll();
                    PerfProbe.Step("first-check-furniture-search", searchStart);
                    yield return null;
                }

                for (int index = 0; index < s_InitialCheckTargets.Count; index++)
                {
                    SeamlessInteriorInstance interiorInstance = s_InitialCheckTargets[index];

                    // The list was taken before the first yield; a region change or a
                    // rebuild since then leaves entries that no longer describe anything.
                    if (interiorInstance == null || !interiorInstance.RunCompleted || interiorInstance.MasterInterior == null) continue;
                    if (myGeneration != s_InitialCheckGeneration) break;

                    long perf = PerfProbe.Begin();

                    long stepStart = PerfProbe.Begin();
                    // The last point at which the game's restore can have switched the
                    // player's decorations off.
                    RoomPlaceableSave.RepairSpawnedPlaceables(interiorInstance);
                    stepStart = PerfProbe.Step("first-check-repair", stepStart);

                    // The game's own copies of this building's loot are purged now, not by the stray sweep (GearLeak.cs);
                    // during play only the building's own box is searched, a whole-world search cost about 50 ms in one frame.
                    if (Environment.IsRegionBatchDone) OutsideInPortals.PurgeLeakedCopiesOncePerRoom(interiorInstance);
                    else GearLeak.PurgeLeakedCloneGearDuplicates(interiorInstance);
                    stepStart = PerfProbe.Step("first-check-leaked-copies", stepStart);

                    Transform playerTransform = GameManager.GetPlayerTransform();
                    if (playerTransform != null) ApplyInitialSyncState(interiorInstance, playerTransform.position);
                    PerfProbe.Step("first-check-visibility", stepStart);

                    PerfProbe.End(PerfSection.InitialSync, perf);

                    if (ModServices.FrameBudget.Exceeded()) yield return null;
                }
            }
            finally
            {
                ModServices.SceneScan.End();
                s_InitialCheckTargets.Clear();
            }
        }

        // Has the player's own room never been hidden, so that showing it looks through the scene for what stands in it?
        private static bool IsPlayerRoomAwaitingFirstShow(List<SeamlessInteriorInstance> targets)
        {
            for (int index = 0; index < targets.Count; index++)
                if (targets[index].Config.ResolvedInstanceId == PlayerLocation.PlayerInteriorId && !targets[index].OutsidersRecorded) return true;
            return false;
        }

        private static readonly List<SeamlessInteriorInstance> s_InitialCheckTargets =
            new List<SeamlessInteriorInstance>();

        // Optimization: distance based frequency - distant buildings are checked less often.
        private const float WATCHDOG_NEAR_DISTANCE = 80f;   // frequent checks within this range
        private const float WATCHDOG_FAR_DISTANCE = 200f;   // very rare checks beyond this
        private const float WATCHDOG_NEAR_INTERVAL = 0.5f;  // near: 0.5s (was 0.3s)
        private const float WATCHDOG_FAR_INTERVAL = 3.0f;   // far: 3s
        private const float WATCHDOG_SKIP_INTERVAL = 8.0f;  // very far: 8s

        // Safety net: periodically collects and hides objects that reappear in the clone scene while the player is outside; only when nearby, and rarely, since FindObjectsOfType is expensive.
        private const float STRAY_SWEEP_INTERVAL = 5.0f;

        // How many consecutive "player is outside" checks must agree before an open clone scene is force-closed, so one missed raycast never throws the player out.
        private const int FORCE_HIDE_CONFIRMATIONS = 6;

        // The interactivity repair interval widens gradually while repairs find nothing and snaps back to the shortest value as soon as something is repaired.
        private const float INTERACTIVITY_REPAIR_MAXIMUM_INTERVAL = 10f;

        // Per-instance loop that keeps visibility, interactivity and stray objects in order while the instance is alive; this is the longest a closed building goes without a stray sweep while item counts stay the same.
        private const float STRAY_SWEEP_FALLBACK_INTERVAL = 120f;

        // Quiet collider repairs in a row before the watchdog stops repairing until the next door use.
        private const int INTERACTIVITY_REPAIR_QUIET_LIMIT = 3;

        private static IEnumerator VisibilityWatchdog(SeamlessInteriorInstance instance)
        {
            float lastInteractivityRepair = 0f;
            float interactivityRepairInterval = Interactivity.INTERACTIVITY_REPAIR_INTERVAL;
            int outsideConfirmations = 0;

            int quietRepairs = 0;
            var repairResult = new int[1];

            // The loop belongs to this incarnation of the instance: a region change bumps the generation, which ends this coroutine (RunCompleted alone does not).
            int myGeneration = instance.WatchdogGeneration;

            while (instance.RunCompleted && instance.WatchdogGeneration == myGeneration)
            {
                // Right after a door transition the portal code owns the state; stay out of its way.
                bool suppressed = Time.time - SeamlessInteriorsMod.s_LastPortalUseTime <= SeamlessInteriorsMod.PORTAL_SUPPRESS_WINDOW;
                if (!suppressed)
                {
                    Transform playerTransform = GameManager.GetPlayerTransform();
                    float interval = WATCHDOG_NEAR_INTERVAL;

                    if (playerTransform != null)
                    {
                        float distance = instance.DistanceFrom(playerTransform.position);

                        // Content prefetch: the lazy content restore rides on this loop, which already knows the distance to every building.
                        Hydration.MaybeRequestHydrationByDistance(instance, distance);

                        if (distance > WATCHDOG_FAR_DISTANCE)
                        {
                            // Very far: do not even raycast, just make sure it is closed.
                            interval = WATCHDOG_SKIP_INTERVAL;
                            HideFarInterior(instance);
                        }
                        else if (distance > WATCHDOG_NEAR_DISTANCE)
                        {
                            interval = WATCHDOG_FAR_INTERVAL;
                            long perf = PerfProbe.Begin();
                            ApplyVisibilityState(instance);
                            PerfProbe.End(PerfSection.WatchdogVisibility, perf);
                        }
                        else
                        {
                            long perf = PerfProbe.Begin();
                            ApplyVisibilityState(instance);
                            PerfProbe.End(PerfSection.WatchdogVisibility, perf);

                            if (instance.MasterInterior != null && instance.MasterInterior.activeSelf)
                            {
                                // Safety net: while the clone scene is open, periodically re-enable item colliders left disabled (see Interactivity.cs).
                                if (quietRepairs < INTERACTIVITY_REPAIR_QUIET_LIMIT
                                    && Time.time - lastInteractivityRepair >= interactivityRepairInterval)
                                {
                                    lastInteractivityRepair = Time.time;

                                    // The game's own scene restore finishes after the mod has rebuilt the interior and can switch the player's decorations off; this pass catches it whenever it happens.
                                    perf = PerfProbe.Begin();
                                    RoomPlaceableSave.RepairSpawnedPlaceables(instance);
                                    PerfProbe.End(PerfSection.WatchdogRepair, perf);

                                    // Reads the collider debt directly; nothing left to slice.
                                    var repair = RestoreInteriorItemCollidersSliced(instance, repairResult);
                                    while (repair.MoveNext()) yield return repair.Current;

                                    AdjustRepairInterval(repairResult, ref interactivityRepairInterval, ref quietRepairs, instance);

                                    // The repair spanned frames; the test below needs a fresh player.
                                    playerTransform = GameManager.GetPlayerTransform();
                                }

                                HideInteriorIfPlayerLooksOutside(playerTransform, instance, ref outsideConfirmations);
                            }
                            else
                            {
                                // Clone scene closed: the stray sweep now runs once for the whole region (see TickStraySweep).
                                outsideConfirmations = 0;
                            }
                        }
                    }

                    yield return new WaitForSeconds(interval);
                }
                else
                {
                    // A door transition just happened and visibility was changed in bulk, so reset the repair interval to its shortest value.
                    interactivityRepairInterval = Interactivity.INTERACTIVITY_REPAIR_INTERVAL;
                    lastInteractivityRepair = 0f;
                    quietRepairs = 0;

                    yield return new WaitForSeconds(WATCHDOG_NEAR_INTERVAL);
                }
            }
        }

        // Closes the clone of a building far from the player, unless a window view holds it open.
        private static void HideFarInterior(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior != null && instance.MasterInterior.activeSelf
                && !OutsideInPortals.OutsideInHoldsCloneOpen(instance))
            {
                // Takes the player's inside state along only when the player is
                // recorded in THIS building (see PlayerLocation.ExitInteriorState).
                PlayerLocation.ExitInteriorState(instance, "watchdog: building too far away", false);
            }
        }

        // Shortens the repair interval after a fix and widens it while nothing breaks.
        private static void AdjustRepairInterval(int[] repairResult, ref float interactivityRepairInterval, ref int quietRepairs, SeamlessInteriorInstance instance)
        {
            int fixedColliders = repairResult[0];
            if (fixedColliders > 0)
            {
                // Something did break: go back to the shortest interval.
                interactivityRepairInterval = Interactivity.INTERACTIVITY_REPAIR_INTERVAL;
                quietRepairs = 0;
                ModLogger.Info($"[INTERACTION-REPAIR] {instance.Config.ResolvedInstanceId}: {fixedColliders} disabled item colliders were re-enabled.");
            }
            else
            {
                // Quiet: widen the interval step by step.
                quietRepairs++;
                interactivityRepairInterval = Mathf.Min(
                    interactivityRepairInterval * 1.5f,
                    INTERACTIVITY_REPAIR_MAXIMUM_INTERVAL);
            }
        }

        // Closes the clone after the player has been seen outside it several times in a row.
        private static void HideInteriorIfPlayerLooksOutside(Transform playerTransform, SeamlessInteriorInstance instance, ref int outsideConfirmations)
        {
            // Clone scene open but the player looks outside by both the raycast and the volume test: a door transition was left half-finished; several consecutive confirmations are awaited.
            if (playerTransform != null && instance.MasterInterior != null && instance.MasterInterior.activeSelf)
            {
                bool looksOutside = PlayerLocation.PlayerIsInAnotherParkedBuilding(instance)
                                    || (!instance.IsPositionInside(playerTransform.position)
                                        && !instance.IsPositionInVolume(playerTransform.position, 2.0f));

                outsideConfirmations = looksOutside ? outsideConfirmations + 1 : 0;

                if (outsideConfirmations >= FORCE_HIDE_CONFIRMATIONS
                    && !OutsideInPortals.OutsideInHoldsCloneOpen(instance))
                {
                    outsideConfirmations = 0;
                    ModLogger.Info($"[WATCHDOG] {instance.Config.ResolvedInstanceId}: the player is outside but the clone scene was left open, closing it.");

                    PlayerLocation.ExitInteriorState(instance, "watchdog: player outside", false);
                }
            }
        }

        // The collider repair is no longer sliced over frames, because reading the debt directly costs a fraction of a frame; result[0] receives the number repaired.
        private static IEnumerator RestoreInteriorItemCollidersSliced(SeamlessInteriorInstance instance, int[] result)
        {
            long perf = PerfProbe.Begin();
            result[0] = Interactivity.RestoreInteriorItemColliders(instance, true);
            PerfProbe.End(PerfSection.WatchdogRepair, perf);
            yield break;
        }

        // One stray sweep for the whole region: objects the game puts back where a building stands are pulled under its clone, with one scan scope for every eligible building instead of one per building.
        private static float s_NextStraySweep = 0f;
        private static float s_LastFullStraySweep = 0f;
        private static bool s_FirstStraySweepDone;
        private static bool s_StraySweepRunning;
        private static float s_StraySweepInterval = STRAY_SWEEP_INTERVAL;
        private static int s_QuietStraySweeps = 0;
        private static int s_SweptGearCount = -1;
        private static int s_SweptPlaceableCount = -1;
        private static readonly List<SeamlessInteriorInstance> s_SweepTargets = new List<SeamlessInteriorInstance>();

        // Quiet sweeps in a row before the interval starts widening.
        private const int STRAY_SWEEP_QUIET_LIMIT = 3;
        private const float STRAY_SWEEP_MAXIMUM_INTERVAL = 30f;

        public static void TickStraySweep(Vector3 playerPosition)
        {
            if (s_StraySweepRunning || !CanSweepStraysNow()) return;

            if (Time.time < s_NextStraySweep) return;
            s_NextStraySweep = Time.time + s_StraySweepInterval;

            // Strays are new objects, so with unchanged item counts there is nothing to scan for; only the first sweep after a load searches the whole scene, later sweeps use the physics query.
            bool full = !s_FirstStraySweepDone;
            bool timed = Time.time - s_LastFullStraySweep >= STRAY_SWEEP_FALLBACK_INTERVAL;
            if (!full && !timed && !HasGamePopulationChanged(s_SweptGearCount, s_SweptPlaceableCount)) return;

            // Closed buildings near the player. An OPEN building is the one the player is
            // standing in and owns its own contents; a parked one belongs to another region.
            s_SweepTargets.Clear();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted || instance.IsCloningRoutineActive || instance.InteriorPersisted) continue;
                if (instance.MasterInterior == null || instance.MasterInterior.activeSelf) continue;
                if (Vector3.Distance(playerPosition, instance.Config.FallbackPosition) > WATCHDOG_NEAR_DISTANCE) continue;

                s_SweepTargets.Add(instance);
            }

            if (s_SweepTargets.Count == 0) return;

            if (full || timed) s_LastFullStraySweep = Time.time;
            s_FirstStraySweepDone = true;

            s_StraySweepRunning = true;
            MelonCoroutines.Start(RunStraySweep(s_InitialCheckGeneration, full));
        }

        // A door transition owns the visibility state for a moment after it runs, and a load is switching clones on and off behind a black screen.
        private static bool CanSweepStraysNow()
        {
            if (Time.time - SeamlessInteriorsMod.s_LastPortalUseTime <= SeamlessInteriorsMod.PORTAL_SUPPRESS_WINDOW) return false;
            return !SeamlessInteriorsMod.s_ScreenHeldBlack && !SeamlessInteriorsMod.IsLoadingInteriorScene && !Safehouse.IsCloningNearPlayer();
        }

        // One search or building a frame: in one frame the sweep stalled the game for over 100 ms.
        // The first sweep after a load searches the whole scene; later ones query the physics around each building.
        private static System.Collections.IEnumerator RunStraySweep(int regionGeneration, bool searchWholeScene)
        {
            int gearCountAtStart = CountGameGear(), placeableCountAtStart = CountGamePlaceables();
            Il2Cpp.GearItem[] sceneGear = null;
            Il2CppTLD.Placement.Placeable[] scenePlaceables = null;
            if (searchWholeScene)
            {
                long searchStart = PerfProbe.Begin();
                sceneGear = ModServices.SceneScan.GearAll();
                PerfProbe.Step("first-sweep-items", searchStart);
                yield return null;

                searchStart = PerfProbe.Begin();
                scenePlaceables = ModServices.SceneScan.PlaceablesAll();
                PerfProbe.Step("first-sweep-furniture", searchStart);
                yield return null;
            }

            int adopted = 0, purged = 0;
            for (int index = 0; index < s_SweepTargets.Count; index++)
            {
                while (regionGeneration == s_InitialCheckGeneration && !CanSweepStraysNow()) yield return null;
                if (regionGeneration != s_InitialCheckGeneration) yield break;

                SeamlessInteriorInstance instance = s_SweepTargets[index];
                // Opened or rebuilt since the sweep began: an open building looks after its own contents.
                if (instance.MasterInterior == null || instance.MasterInterior.activeSelf || !instance.RunCompleted || instance.IsCloningRoutineActive) continue;

                long buildingStart = PerfProbe.Begin();
                ModServices.SceneScan.Begin();
                try
                {
                    if (searchWholeScene) ModServices.SceneScan.SetLocal(sceneGear, scenePlaceables);
                    else if (!Spawning.QuickExitSearch(instance))
                    {
                        // Without the physics query the whole scene is searched, once for all the buildings left.
                        if (sceneGear == null) sceneGear = ModServices.SceneScan.GearAll();
                        if (scenePlaceables == null) scenePlaceables = ModServices.SceneScan.PlaceablesAll();
                        ModServices.SceneScan.SetLocal(sceneGear, scenePlaceables);
                    }
                    SweepStraysOfBuilding(instance, ref adopted, ref purged);
                }
                // A building that fails must not leave the sweep marked as running, which would stop every later sweep.
                catch (System.Exception exception) { ModLogger.ErrorOnce($"[STRAY-SWEEP] {instance.Config.ResolvedInstanceId}: the sweep failed for this building", exception); }
                finally
                {
                    ModServices.SceneScan.SetLocal(null, null);
                    ModServices.SceneScan.End();
                }
                if (searchWholeScene) PerfProbe.Step("first-sweep-building", buildingStart);
                else PerfProbe.End(PerfSection.WatchdogSweep, buildingStart);
                yield return null;
            }

            if (regionGeneration != s_InitialCheckGeneration) yield break;
            s_StraySweepRunning = false;
            // The counts from before the sweep: anything the game added while it ran brings another sweep.
            FinishStraySweep(adopted, purged, gearCountAtStart, placeableCountAtStart);
        }

        private static void SweepStraysOfBuilding(SeamlessInteriorInstance instance, ref int adopted, ref int purged)
        {
            adopted += Spawning.AdoptStrayInteriorObjects(instance);

            // Copies of this building's own loot that the game's save restored into the region are purged too, since adoption only catches part of them (see GearLeak.cs).
            purged += GearLeak.PurgeLeakedCloneGearDuplicates(instance);
            ModServices.SceneScan.SetLocal(null, null);
        }

        private static void FinishStraySweep(int adopted, int purged, int sweptGearCount, int sweptPlaceableCount)
        {
            s_SweptGearCount = sweptGearCount;
            s_SweptPlaceableCount = sweptPlaceableCount;
            s_SweepTargets.Clear();

            // Something was found: go back to the shortest interval; nothing for several sweeps in a row: widen it, as the collider repair does.
            if (adopted > 0 || purged > 0)
            {
                s_StraySweepInterval = STRAY_SWEEP_INTERVAL;
                s_QuietStraySweeps = 0;

                if (adopted > 0)
                    ModLogger.Info($"[STRAY-SWEEP] {adopted} objects that belonged to no building were moved into the clone scenes and hidden.");
            }
            else if (++s_QuietStraySweeps >= STRAY_SWEEP_QUIET_LIMIT)
            {
                s_StraySweepInterval = Mathf.Min(s_StraySweepInterval * 1.5f, STRAY_SWEEP_MAXIMUM_INTERVAL);
            }
        }

        // A region change invalidates the counts and the backoff, and releases the ten-second check so the new region schedules its own.
        public static void ResetStraySweep()
        {
            s_InitialCheckGeneration++;
            s_InitialCheckScheduled = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (instance != null) instance.InitialCheckDone = false;
            s_NextStraySweep = 0f;
            s_LastFullStraySweep = 0f;
            s_FirstStraySweepDone = false;
            s_StraySweepRunning = false;
            s_StraySweepInterval = STRAY_SWEEP_INTERVAL;
            s_QuietStraySweeps = 0;
            s_SweptGearCount = -1;
            s_SweptPlaceableCount = -1;
            s_SweepTargets.Clear();
        }

        private static int CountGameGear()
        {
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                return list != null ? list.Count : -1;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-LOAD-FIX] CountGameGear failed", exception); return -1; }
        }

        private static int CountGamePlaceables()
        {
            try
            {
                var placeables = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                return placeables != null ? placeables.Count : -1;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-LOAD-FIX] CountGamePlaceables failed", exception); return -1; }
        }

        // An unreadable count counts as a change, so the sweep falls back to its old schedule.
        private static bool HasGamePopulationChanged(int gearCount, int placeableCount)
        {
            int gear = CountGameGear();
            int placeables = CountGamePlaceables();
            return gear < 0 || placeables < 0 || gear != gearCount || placeables != placeableCount;
        }

        // ─── Post save/load visibility correction ───

        private static IEnumerator DelayedSaveLoadVisibilityFix(SeamlessInteriorInstance instance)
        {
            yield return new WaitForSeconds(0.1f);
            if (!instance.RunCompleted) yield break;

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) yield break;

            bool isInside = SeamlessInteriorsMod.ResolvePlayerInside(instance, playerTransform.position);

            // By now the game's own scene restore has run, which is the moment it can
            // have switched the player's decorations off (see SaveData.RepairSpawnedPlaceables).
            RoomPlaceableSave.RepairSpawnedPlaceables(instance);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SAVE-LOAD-FIX] {instance.Config.InteriorSceneBaseName} isInside={isInside} | pos={playerTransform.position}");

            // Shell and interior must be exact opposites, unless the building is parked, where the shell stays on with the player inside (see KeepParkedShellOn in WindowPortals.cs).
            bool parked = instance.Config != null && instance.Config.ParkOffset != Vector3.zero;
            bool shellActiveWrong = instance.ExteriorShell != null
                                 && instance.ExteriorShell.activeSelf == isInside
                                 && !(parked && isInside);
            bool interiorActiveWrong = instance.MasterInterior != null && instance.MasterInterior.activeSelf != isInside;

            if (shellActiveWrong || interiorActiveWrong)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[SAVE-LOAD-FIX] {instance.Config.InteriorSceneBaseName} wrong visibility detected, correcting.");
                ApplyInitialSyncState(instance, playerTransform.position);
            }

            if (isInside && instance.MasterInterior != null)
            {
                // Restore from the saved local-space position (the most reliable source), only when the save belongs to this instance.
                string instanceId = instance.Config.ResolvedInstanceId;
                Vector3? savedLocalPosition = SaveData.GetSavedPlayerLocalPosition(instanceId);
                Quaternion? savedLocalRotation = SaveData.GetSavedPlayerLocalRotation(instanceId);

                if (savedLocalPosition.HasValue)
                {
                    Vector3 restoredWorldPosition = instance.MasterInterior.transform.TransformPoint(savedLocalPosition.Value);
                    Quaternion restoredWorldRotation = savedLocalRotation.HasValue
                        ? instance.MasterInterior.transform.rotation * savedLocalRotation.Value
                        : playerTransform.rotation;

                    float heightDiff = restoredWorldPosition.y - playerTransform.position.y;
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(restoredWorldPosition, restoredWorldRotation);

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[SAVE-LOAD-FIX] Corrected using the saved local position: {restoredWorldPosition} (up: {heightDiff:F2}m)");
                }
                else
                {
                    // Fallback: find the floor with a raycast.
                    Vector3 correctedPosition = InteriorQueries.EnsureAboveGround(playerTransform.position, instance);
                    float heightDiff = correctedPosition.y - playerTransform.position.y;

                    if (heightDiff > 0.1f)
                    {
                        playerTransform.position = correctedPosition;
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[SAVE-LOAD-FIX] Player Y corrected (raycast fallback): {playerTransform.position} (up: {heightDiff:F2}m)");
                    }
                }
            }
        }
    }
}
