using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class Hydration
    {
        // Lazy hydration: a clone's content is restored only when the player approaches (prefetch, immediate for the saved-inside building, forced at the door), one building at a time through a queue.

        // Prefetch radius, sized from the measured cost of filling a large base so the queue finishes before the player reaches the door.
        private const float HYDRATE_DISTANCE = 140f;

        // Buildings waiting to be filled, oldest request first.
        private static readonly List<SeamlessInteriorInstance> s_HydrationQueue = new List<SeamlessInteriorInstance>();
        internal static bool s_HydrationPumpRunning = false;

        // True while the mod is allowed to write this instance's content save files.
        // See the invariant above.
        public static bool CanPersistContent(SeamlessInteriorInstance instance)
        {
            if (instance == null) return false;
            if (!SeamlessInteriorsMod.IsLazyContentEnabled) return true;
            return instance.ContentHydrated;
        }

        public static bool NeedsHydration(SeamlessInteriorInstance instance)
        {
            return instance != null
                && instance.RunCompleted
                && instance.MasterInterior != null
                && !instance.ContentHydrated
                && !instance.HydrationInProgress;
        }

        // ─── Deferred request (prefetch) ───
        public static void RequestHydration(SeamlessInteriorInstance instance)
        {
            if (!NeedsHydration(instance)) return;
            if (s_HydrationQueue.Contains(instance)) return;

            s_HydrationQueue.Add(instance);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[HYDRATE] {instance.Config.ResolvedInstanceId}: queued (queue={s_HydrationQueue.Count}).");

            if (!s_HydrationPumpRunning)
            {
                s_HydrationPumpRunning = true;
                MelonCoroutines.Start(HydrationPump());
            }
        }

        private static IEnumerator HydrationPump()
        {
            while (s_HydrationQueue.Count > 0)
            {
                SeamlessInteriorInstance next = s_HydrationQueue[0];
                s_HydrationQueue.RemoveAt(0);

                if (!NeedsHydration(next)) continue;

                IEnumerator routine = HydrateRoutine(next, true);
                next.HydrationRoutine = routine;

                // MoveNext can return false because EnsureHydratedNow already finished this routine; the loop then moves on to the next building.
                var trace = PerfTrace.Start();
                int frames = 0;
                double worst = 0;
                string worstStep = null;
                while (true)
                {
                    long startTimestamp = PerfProbe.Begin();
                    bool more = routine.MoveNext();
                    if (startTimestamp != 0L) PerfProbe.Step(s_HydrateStepNow, startTimestamp);
                    if (trace != null)
                    {
                        double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        trace.Add(null, milliseconds);
                        if (milliseconds > worst) { worst = milliseconds; worstStep = s_HydrateStepNow; }
                        frames++;
                    }
                    if (!more) break;
                    yield return routine.Current;
                }
                trace?.Log("PERF-HYDRATE", next.Config.ResolvedInstanceId, $"background, {frames} frames, longest blocking step: {worstStep}");
            }

            s_HydrationPumpRunning = false;
        }

        // Immediate blocking hydration for when the player is about to see the inside: the enumerator is drained, ignoring its yields.
        public static void EnsureHydratedNow(SeamlessInteriorInstance instance, string reason)
        {
            if (instance == null || instance.MasterInterior == null) return;
            if (instance.ContentHydrated) return;

            // If the background prefetch is still running, take it over and drain it to the end so the building is not entered half empty.
            if (instance.HydrationInProgress)
            {
                IEnumerator running = instance.HydrationRoutine;
                if (running == null) return;   // nothing to drain; do not spin

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[HYDRATE] {instance.Config.ResolvedInstanceId}: took over the background fill ({reason}).");

                var takeover = PerfTrace.Start();
                takeover?.Begin();
                while (running.MoveNext()) { }
                takeover?.End("devralma");
                takeover?.Log("PERF-HYDRATE", instance.Config.ResolvedInstanceId, reason);
                return;
            }

            if (!NeedsHydration(instance)) return;

            s_HydrationQueue.Remove(instance);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[HYDRATE] {instance.Config.ResolvedInstanceId}: filling immediately ({reason}).");

            IEnumerator routine = HydrateRoutine(instance, false);
            instance.HydrationRoutine = routine;
            var trace = PerfTrace.Start();
            trace?.Begin();
            while (routine.MoveNext()) { }
            trace?.End("immediate");
            trace?.Log("PERF-HYDRATE", instance.Config.ResolvedInstanceId, reason);
        }

        // The actual work: runs the same restore functions in the same order, with the one-time legacy import first and the visibility fix-up last.
        private static IEnumerator HydrateRoutine(SeamlessInteriorInstance instance, bool spread)
        {
            if (instance == null || instance.MasterInterior == null) yield break;

            instance.HydrationInProgress = true;
            string instanceId = instance.Config.ResolvedInstanceId;
            float startedAt = Time.realtimeSinceStartup;

            // Per-step timing, reset before each step and read after it, to show which part was slow.
            float stepStart = startedAt;
            float importMilliseconds = 0f, placeMilliseconds = 0f, gearMilliseconds = 0f, containersMilliseconds = 0f, stateMilliseconds = 0f, visualMilliseconds = 0f;

            // How many placeables are switched off, sampled after each step, to show which step switched them off.
            int offStart = CountInactivePlaceables(instance);
            int offAfterPlace = offStart, offAfterGear = offStart;
            int offAfterContainers = offStart, offAfterState = offStart;

            PrepareHydration(instance, instanceId);

            // Step 1: one-time import of the player's pre-mod history; only writes the mod's own files, which the restore calls then read.
            bool importedNow = false;

            HydrateStep(instance, "1/7 pre-mod save import");
            if (LegacyImport.IsLegacyImportPending(instance))
            {
                IEnumerator legacy = Guarded(LegacyImport.TranscodeLegacySaveRoutine(instance), instanceId, "import");
                while (legacy.MoveNext())
                {
                    if (spread) yield return legacy.Current;
                }

                if (instance.MasterInterior == null)
                {
                    instance.HydrationInProgress = false; instance.HydrationRoutine = null;
                    yield break;
                }

                importedNow = true;
            }

            importMilliseconds = Time.realtimeSinceStartup - stepStart; stepStart = Time.realtimeSinceStartup;

            // Step 2: furniture the player put down; must come before SaveData.RestorePlaceablePositions, and is skipped right after an import that already created it.
            HydrateStep(instance, "2/7 furniture placed by the player");
            if (!importedNow)
            {
                IEnumerator spawned = Guarded(RoomPlaceableSave.RestoreSpawnedPlaceablesRoutine(instance, spread, null), instanceId, "furniture", () => instance.PlaceableSaveBlocked = true);
                while (spawned.MoveNext())
                {
                    if (spread) yield return spawned.Current;
                }
            }
            if (spread) yield return null;
            if (instance.MasterInterior == null) { instance.HydrationInProgress = false; instance.HydrationRoutine = null; yield break; }

            // ─── 3. Scene furniture the player moved ───
            HydrateStep(instance, "3/7 moved scene furniture");
            GuardedCall(() => RoomPlaceableSave.RestorePlaceablePositions(instance), instanceId, "moved furniture", () => instance.PlaceableSaveBlocked = true);
            instance.BoxSectorsSynced = false;
            if (spread) yield return null;
            placeMilliseconds = Time.realtimeSinceStartup - stepStart; stepStart = Time.realtimeSinceStartup;
            offAfterPlace = CountInactivePlaceables(instance);
            if (instance.MasterInterior == null) { instance.HydrationInProgress = false; instance.HydrationRoutine = null; yield break; }

            // ─── 4. Loose items (the expensive one) ───
            HydrateStep(instance, "4/7 items on the floor");
            IEnumerator gear = Guarded(RoomGearSave.RestoreInactiveSceneGearItemsRoutine(instance, spread), instanceId, "items", () => instance.GearSaveBlocked = true);
            while (gear.MoveNext())
            {
                if (spread) yield return gear.Current;
            }
            gearMilliseconds = Time.realtimeSinceStartup - stepStart; stepStart = Time.realtimeSinceStartup;
            offAfterGear = CountInactivePlaceables(instance);
            if (instance.MasterInterior == null) { instance.HydrationInProgress = false; instance.HydrationRoutine = null; yield break; }

            // ─── 5. Container contents ───
            HydrateStep(instance, "5/7 container contents");
            IEnumerator containers = Guarded(RoomContainerSave.RestoreContainerDataRoutine(instance, spread), instanceId, "containers", () => instance.ContainerSaveBlocked = true);
            while (containers.MoveNext())
            {
                if (spread) yield return containers.Current;
            }
            containersMilliseconds = Time.realtimeSinceStartup - stepStart; stepStart = Time.realtimeSinceStartup;
            offAfterContainers = CountInactivePlaceables(instance);
            if (instance.MasterInterior == null) { instance.HydrationInProgress = false; instance.HydrationRoutine = null; yield break; }

            RestoreStateAndFinish(instance, instanceId, out stateMilliseconds, ref stepStart, out offAfterState);
            visualMilliseconds = Time.realtimeSinceStartup - stepStart;

            int offEnd = CountInactivePlaceables(instance);

            float milliseconds = (Time.realtimeSinceStartup - startedAt) * 1000f;
            ModLogger.Info($"[HYDRATE] {instanceId}: content loaded ({(spread ? "spread" : "immediate")}, {milliseconds:F0} ms) | import={importMilliseconds * 1000f:F0} furniture={placeMilliseconds * 1000f:F0} items={gearMilliseconds * 1000f:F0} containers={containersMilliseconds * 1000f:F0} state={stateMilliseconds * 1000f:F0} visibility={visualMilliseconds * 1000f:F0} ms");

            ModLogger.Info($"[HYDRATE] {instanceId}: disabled placeable count step by step - start={offStart} after furniture={offAfterPlace} after gear={offAfterGear} after containers={offAfterContainers} after state={offAfterState} end={offEnd}");
        }

        // Second pre-mod save check and the ids and moves other mods need before restoring.
        private static void PrepareHydration(SeamlessInteriorInstance instance, string instanceId)
        {
            // Step 0: second chance for an undecided pre-mod probe, now that every sibling building has been through Run().
            HydrateStep(instance, "0/7 legacy save check");
            if (instance.LegacyImport == LegacyImportState.Unknown)
                GuardedCall(() => LegacyImport.ProbeLegacySave(instance, true), instanceId, "legacy save probe");

            // Objects other mods made placeable after the clone was built: before anything moves.
            GuardedCall(() => StableGuids.StabilizeRuntimeGuids(instance), instanceId, "stable ids");
            GuardedCall(() => ModExceptions.ApplySafehouseCustomizationPlusMoves(instance), instanceId, "SC+ tasima");
        }

        // Restores broken and junk state, marks the building filled and shows the new objects.
        private static void RestoreStateAndFinish(SeamlessInteriorInstance instance, string instanceId, out float stateMilliseconds, ref float stepStart, out int offAfterState)
        {
            // ─── 6. Broken / harvested / opened objects, and cleared junk ───
            HydrateStep(instance, "6/7 broken or harvested objects and junk state");
            GuardedCall(() => InteractiveState.RestoreInteractiveState(instance), instanceId, "state");
            GuardedCall(() => Junk.RestoreJunkState(instance), instanceId, "cop");
            stateMilliseconds = Time.realtimeSinceStartup - stepStart; stepStart = Time.realtimeSinceStartup;
            offAfterState = CountInactivePlaceables(instance);

            instance.ContentHydrated = true;
            instance.HydrationInProgress = false; instance.HydrationRoutine = null;

            // The room the player loaded inside: the game's copies of its loot are cleared now, not at
            // the door, or they show through the window views until the player steps out.
            if (instance.MasterInterior.activeSelf)
                GuardedCall(() => GearLeak.PurgeLeakedCloneGearDuplicates(instance), instanceId, "sizinti");

            // Step 7: puts freshly spawned objects into the right visual state, only while the building is open; a closed clone's subtree is already invisible.
            if (instance.MasterInterior.activeSelf)
            {
                HydrateStep(instance, "7/7 visibility and colliders");
                GuardedCall(() => Spawning.SetInteriorItemsVisible(instance, true), instanceId, "visibility");
                GuardedCall(() => Interactivity.RestoreInteriorItemColliders(instance), instanceId, "collider");
            }
        }

        // One log line per step before the work, so a native crash can be traced to the step that was running.
        private static string s_HydrateStepNow;

        private static void HydrateStep(SeamlessInteriorInstance instance, string step)
        {
            s_HydrateStepNow = step;
            if (!ModLogger.IsVerbose) return;
            ModLogger.Info($"[HYDRATE-STEP] {instance.Config.ResolvedInstanceId}: {step}");
        }

        // A step that throws used to leave the building stuck "hydrating" and never saved again.
        // Now the step is logged and skipped; onError blocks that step's save file.
        private static IEnumerator Guarded(IEnumerator inner, string instanceId, string step, System.Action onError = null)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!inner.MoveNext()) yield break;
                    current = inner.Current;
                }
                catch (System.Exception exception)
                {
                    ModLogger.Error($"[HYDRATE] {instanceId}: step '{step}' failed, its save file is kept untouched: {exception}");
                    onError?.Invoke();
                    yield break;
                }
                yield return current;
            }
        }

        internal static void GuardedCall(System.Action action, string instanceId, string step, System.Action onError = null)
        {
            try { action(); }
            catch (System.Exception exception)
            {
                ModLogger.Error($"[HYDRATE] {instanceId}: step '{step}' failed: {exception}");
                onError?.Invoke();
            }
        }

        private static int CountInactivePlaceables(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return 0;

            int off = 0;
            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (!placeable.gameObject.activeSelf) off++;
            }
            return off;
        }

        // Prefetch driver, called from the visibility watchdog: one comparison per tick per building.
        public static void MaybeRequestHydrationByDistance(SeamlessInteriorInstance instance, float distance)
        {
            if (!SeamlessInteriorsMod.IsLazyContentEnabled) return;
            if (distance > HYDRATE_DISTANCE) return;
            RequestHydration(instance);
        }

        // A region change invalidates every pending request: the clones those requests
        // pointed at are either gone or have been parked by the persist flow.
        public static void ResetHydrationQueue()
        {
            s_HydrationQueue.Clear();
        }
    }
}
