using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class FrozenTime
    {
        private readonly InteriorRegistry interiorRegistry;

        internal FrozenTime(InteriorRegistry interiorRegistry)
        {
            this.interiorRegistry = interiorRegistry;
        }

        // Time inside a closed clone: Unity stops Update under an inactive clone, so cooking, fire and lamp timers are advanced here by hand.

        // A closed clone's component lists are rebuilt at most this often, as a safety net for save/load paths that put objects into it.
        private const float CLOSED_INTERIOR_RESCAN_INTERVAL = 60f;

        // The game clock at the last tick; -1 until the first tick after a load.
        private float s_ClosedTimeLastHours = -1f;

        // A long jump of the clock is advanced in steps of this many game seconds, so a fire runs out before the pot on it stops cooking.
        private const float CLOSED_TIME_STEP_SECONDS = 600f;
        private const float SECONDS_PER_HOUR = 3600f;

        public void TickClosedInteriorTime()
        {
            var timeOfDay = GameManager.GetTimeOfDayComponent();
            if (timeOfDay == null) return;

            // Measured on the game clock, not the frame time: time acceleration and waiting move the clock further than the frames say.
            // Behind the loading screen the clock is set from the save, which is no time spent.
            float hoursNow = timeOfDay.GetHoursPlayedNotPaused();
            float hoursBefore = s_ClosedTimeLastHours;
            s_ClosedTimeLastHours = hoursNow;
            if (SeamlessInteriorsMod.s_ScreenHeldBlack || hoursBefore < 0f || hoursNow <= hoursBefore) return;

            float totalSeconds = (hoursNow - hoursBefore) * SECONDS_PER_HOUR;
            while (totalSeconds > 0f)
            {
                float stepSeconds = Mathf.Min(totalSeconds, CLOSED_TIME_STEP_SECONDS);
                totalSeconds -= stepSeconds;
                AdvanceAllClosedInteriors(stepSeconds, stepSeconds / SECONDS_PER_HOUR);
            }
        }

        // A load sets the clock from the save: the next tick starts counting from there.
        public void ResetClosedInteriorClock()
        {
            s_ClosedTimeLastHours = -1f;
        }

        private void AdvanceAllClosedInteriors(float timeOfDaySeconds, float timeOfDayHours)
        {
            foreach (var instance in interiorRegistry.ActiveInteriors.Values)
            {
                // A building being built switches its clone on and off; it is skipped until it is done.
                if (instance == null || !instance.RunCompleted || instance.IsCloningRoutineActive) continue;

                GameObject master = instance.MasterInterior;
                if (master == null) continue;

                // A clone parked for another region is left to the game's catch-up for its timers; only the heat keeps running here.
                if (instance.InteriorPersisted)
                {
                    try { AdvanceParkedInteriorHeat(instance, timeOfDaySeconds); }
                    catch (System.Exception exception)
                    {
                        instance.ParkedFires.Clear();
                        instance.ParkedFireSecondsLeft.Clear();
                        ModLogger.ErrorOnce($"[CLOSED-TIME] {instance.Config.ResolvedInstanceId}: its fires' heat could not be kept going while the building is parked", exception);
                    }
                    continue;
                }

                // Back in this region: the game catches the fires up itself, so the parked
                // budget is dropped.
                if (instance.ParkedHeatCacheBuilt) ClearParkedInteriorHeat(instance);

                if (master.activeInHierarchy)
                {
                    // Open: the game is ticking its contents itself.
                    instance.ClosedTimeWasOpen = true;
                    continue;
                }

                bool needsRescan = instance.ClosedTimeWasOpen || instance.ClosedTimeCacheDirty
                                   || Time.time >= instance.ClosedTimeNextRescan;
                instance.ClosedTimeWasOpen = false;

                // Runs every frame and calls into IL2CPP on switched-off objects; the guard keeps one throw from taking down the rest of OnUpdate.
                try
                {
                    // Just closed (the player walked out), or first sight of an already
                    // closed clone: collect what has to be kept running.
                    if (needsRescan) RebuildClosedInteriorTimeCache(instance);

                    AdvanceClosedInterior(instance, timeOfDaySeconds, timeOfDayHours);
                }
                catch (System.Exception exception)
                {
                    // Drop the lists (they caused the throw) and wait for the next scheduled rescan instead of retrying every frame.
                    instance.ClosedFires.Clear();
                    instance.ClosedCookingPots.Clear();
                    instance.ClosedLamps.Clear();
                    instance.ClosedTorches.Clear();
                    instance.ClosedFlares.Clear();
                    instance.ClosedEvolveItems.Clear();
                    instance.ClosedTimeCacheDirty = false;
                    instance.ClosedTimeNextRescan = Time.time + CLOSED_INTERIOR_RESCAN_INTERVAL;

                    ModLogger.ErrorOnce($"[CLOSED-TIME] Time could not be advanced for {instance.Config.ResolvedInstanceId}", exception);
                }
            }
        }

        // Heat while parked for another region: keeps the heat source running for exactly as long as the fire had life left; the fire's own timers are untouched.
        private static void AdvanceParkedInteriorHeat(SeamlessInteriorInstance instance, float timeOfDaySeconds)
        {
            if (!instance.ParkedHeatCacheBuilt) BuildParkedInteriorHeat(instance);

            var fires = instance.ParkedFires;
            for (int index = fires.Count - 1; index >= 0; index--)
            {
                Il2Cpp.Fire fire = fires[index];
                float secondsLeft = instance.ParkedFireSecondsLeft[index] - timeOfDaySeconds;

                if (fire == null || secondsLeft <= 0f)
                {
                    fires.RemoveAt(index);
                    instance.ParkedFireSecondsLeft.RemoveAt(index);
                    continue;
                }

                instance.ParkedFireSecondsLeft[index] = secondsLeft;

                // Only ramps the fire's heat value; nothing else in the building runs.
                HeatSource heatSource = fire.m_HeatSource;
                if (heatSource != null) heatSource.Update();
            }
        }

        private static void BuildParkedInteriorHeat(SeamlessInteriorInstance instance)
        {
            instance.ParkedHeatCacheBuilt = true;
            instance.ParkedFires.Clear();
            instance.ParkedFireSecondsLeft.Clear();

            GameObject master = instance.MasterInterior;
            if (master == null) return;

            foreach (var fire in master.GetComponentsInChildren<Il2Cpp.Fire>(true))
            {
                if (!IsFireStillAlive(fire)) continue;

                instance.ParkedFires.Add(fire);
                instance.ParkedFireSecondsLeft.Add(fire.GetRemainingLifeTimeSeconds());
            }

            if (ModLogger.IsVerbose && instance.ParkedFires.Count > 0)
            {
                ModLogger.Info($"[CLOSED-TIME] {instance.Config.ResolvedInstanceId}: {instance.ParkedFires.Count} fires keep heating the building while it is parked.");
            }
        }

        private static void ClearParkedInteriorHeat(SeamlessInteriorInstance instance)
        {
            instance.ParkedHeatCacheBuilt = false;
            instance.ParkedFires.Clear();
            instance.ParkedFireSecondsLeft.Clear();
        }

        // Marks a clone's fire / cooking-pot list as out of date. Used by the paths that can
        // put a new Fire into a clone while that clone is closed.
        public void InvalidateClosedInteriorTimeCaches()
        {
            foreach (var instance in interiorRegistry.ActiveInteriors.Values)
                if (instance != null) instance.ClosedTimeCacheDirty = true;
        }

        private static void RebuildClosedInteriorTimeCache(SeamlessInteriorInstance instance)
        {
            instance.ClosedTimeCacheDirty = false;
            instance.ClosedTimeNextRescan = Time.time + CLOSED_INTERIOR_RESCAN_INTERVAL;

            instance.ClosedFires.Clear();
            instance.ClosedCookingPots.Clear();
            instance.ClosedLamps.Clear();
            instance.ClosedTorches.Clear();
            instance.ClosedFlares.Clear();
            instance.ClosedEvolveItems.Clear();

            GameObject master = instance.MasterInterior;
            if (master == null) return;

            // Only what is under MasterInterior matters, since that is what Unity stops updating when the clone closes.
            var fires = InteriorScan.Components<Il2Cpp.Fire>(master);
            foreach (var fire in fires)
                if (fire != null) instance.ClosedFires.Add(fire);

            var pots = InteriorScan.Components<Il2Cpp.CookingPotItem>(master);
            foreach (var pot in pots)
                if (pot != null) instance.ClosedCookingPots.Add(pot);

            var lamps = InteriorScan.Components<Il2CppTLD.Gear.KeroseneLampItem>(master);
            foreach (var lamp in lamps)
                if (lamp != null) instance.ClosedLamps.Add(lamp);

            var torches = InteriorScan.Components<Il2Cpp.TorchItem>(master);
            foreach (var torch in torches)
                if (torch != null) instance.ClosedTorches.Add(torch);

            var flares = InteriorScan.Components<Il2Cpp.FlareItem>(master);
            foreach (var flare in flares)
                if (flare != null) instance.ClosedFlares.Add(flare);

            var evolvers = InteriorScan.Components<Il2Cpp.EvolveItem>(master);
            foreach (var evolve in evolvers)
                if (evolve != null) instance.ClosedEvolveItems.Add(evolve);

            if (ModLogger.IsVerbose && (instance.ClosedFires.Count > 0 || instance.ClosedCookingPots.Count > 0
                                  || instance.ClosedLamps.Count > 0 || instance.ClosedTorches.Count > 0
                                  || instance.ClosedFlares.Count > 0 || instance.ClosedEvolveItems.Count > 0))
            {
                ModLogger.Info($"[CLOSED-TIME] {instance.Config.ResolvedInstanceId}: tracking {instance.ClosedFires.Count} fires, {instance.ClosedCookingPots.Count} cooking pots, {instance.ClosedLamps.Count} lamps, {instance.ClosedTorches.Count} torches, {instance.ClosedFlares.Count} flares and {instance.ClosedEvolveItems.Count} curing items.");
            }
        }

        private static void AdvanceClosedInterior(SeamlessInteriorInstance instance, float timeOfDaySeconds, float timeOfDayHours)
        {
            // FIRES FIRST. A fire that runs out during this frame has to look burnt out to
            // the pot sitting on it, otherwise the pot gets a free frame of cooking.
            var fires = instance.ClosedFires;
            for (int index = fires.Count - 1; index >= 0; index--)
            {
                Il2Cpp.Fire fire = fires[index];
                if (fire == null) { fires.RemoveAt(index); continue; }

                if (!IsFireStillAlive(fire))
                {
                    AdvanceClosedEmbers(fire, timeOfDaySeconds);
                    continue;
                }

                // Mirrors what Fire.Update accumulates; the weather adjustment is skipped because a fire inside a building is sheltered.
                fire.m_ElapsedOnTODSeconds += timeOfDaySeconds;
                fire.m_ElapsedOnTODSecondsUnmodified += timeOfDaySeconds;
                fire.m_BurningTimeTODHours += timeOfDayHours;

                // The heat source runs as if the building were open, so mods listening to it keep warming it.
                // HeatSource.Update only ramps the heat value toward the fire's own maximum.
                HeatSource heatSource = fire.m_HeatSource;
                if (heatSource != null) heatSource.Update();
            }

            var pots = instance.ClosedCookingPots;
            for (int index = pots.Count - 1; index >= 0; index--)
            {
                Il2Cpp.CookingPotItem pot = pots[index];
                if (pot == null) { pots.RemoveAt(index); continue; }

                if (!pot.IsCookingSomething()) continue;
                if (pot.m_CookingState == Il2Cpp.CookingPotItem.CookingState.Ruined) continue;

                if (IsPotFireStillAlive(pot))
                {
                    pot.m_CookingElapsedHours += timeOfDayHours;

                    // The two countdowns the interface reads are normally derived on the next Update; they are also written here so they are right on the frame the clone re-opens.
                    float minutes = timeOfDayHours * 60f;
                    pot.m_MinutesUntilCooked = Mathf.Max(0f, pot.m_MinutesUntilCooked - minutes);
                    pot.m_MinutesUntilRuined = Mathf.Max(0f, pot.m_MinutesUntilRuined - minutes);
                }
                else
                {
                    // With the fire out, the cooking grace period keeps counting too, so a dead fire does not turn into free paused cooking.
                    pot.m_GracePeriodElapsedHours += timeOfDayHours;
                }
            }

            AdvanceClosedLightSources(instance, timeOfDayHours);
            AdvanceClosedEvolveItems(instance, timeOfDayHours);
        }

        // Only the evolve clock moves; EvolveItem.Update turns the item into its cured
        // form on the first frame after the building opens (same as its Deserialize catch-up).
        private static void AdvanceClosedEvolveItems(SeamlessInteriorInstance instance, float timeOfDayHours)
        {
            var items = instance.ClosedEvolveItems;
            for (int index = items.Count - 1; index >= 0; index--)
            {
                Il2Cpp.EvolveItem evolve = items[index];
                if (evolve == null) { items.RemoveAt(index); continue; }

                // Full already: nothing more to count until Update evolves it.
                if (evolve.m_TimeSpentEvolvingGameHours >= evolve.m_TimeToEvolveGameDays * 24f) continue;
                if (!evolve.CanEvolve()) continue;

                evolve.m_TimeSpentEvolvingGameHours += timeOfDayHours;
            }
        }

        // Is this point inside any SI building? Used where the game looks for an indoor trigger.
        public bool IsInsideAnyInteriorVolume(Vector3 position)
        {
            foreach (var instance in interiorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted) continue;
                if (instance.IsPositionInVolume(position)) return true;
            }
            return false;
        }

        // Lamps, torches and flares in a closed building only have fuel and burn time advanced; their Update is not called, the components decide spent or out on their first Update.
        private static void AdvanceClosedLightSources(SeamlessInteriorInstance instance, float timeOfDayHours)
        {
            float timeOfDayMinutes = timeOfDayHours * 60f;

            var lamps = instance.ClosedLamps;
            for (int index = lamps.Count - 1; index >= 0; index--)
            {
                Il2CppTLD.Gear.KeroseneLampItem lamp = lamps[index];
                if (lamp == null) { lamps.RemoveAt(index); continue; }

                if (lamp.IsOn()) lamp.ReduceFuel(timeOfDayHours);
            }

            var torches = instance.ClosedTorches;
            for (int index = torches.Count - 1; index >= 0; index--)
            {
                Il2Cpp.TorchItem torch = torches[index];
                if (torch == null) { torches.RemoveAt(index); continue; }

                // IsBurning() reports the state the last Update left behind, so the burn time
                // itself decides when there is nothing left to run down.
                if (!torch.IsBurning()) continue;
                if (torch.m_ElapsedBurnMinutes >= torch.GetModifiedBurnLifetimeMinutes()) continue;

                torch.m_ElapsedBurnMinutes += timeOfDayMinutes;
            }

            var flares = instance.ClosedFlares;
            for (int index = flares.Count - 1; index >= 0; index--)
            {
                Il2Cpp.FlareItem flare = flares[index];
                if (flare == null) { flares.RemoveAt(index); continue; }

                if (!flare.IsBurning()) continue;
                if (flare.m_ElapsedBurnMinutes >= flare.GetModifiedBurnLifetimeMinutes()) continue;

                flare.m_ElapsedBurnMinutes += timeOfDayMinutes;
            }
        }

        // IsBurning() is stale while the clone is closed, so the fire's remaining life is checked directly.
        internal static bool IsFireStillAlive(Il2Cpp.Fire fire)
        {
            if (fire == null) return false;
            if (!fire.IsBurning()) return false;
            return fire.GetRemainingLifeTimeSeconds() > 0f;
        }

        // Fuel gone: the game goes Off once m_EmberTimer reaches the ember duration, so both clocks are counted here.
        // Fire.Update switches m_UseEmbers on when the fuel ends, but it never runs while the building is closed, so it is switched on here.
        private static void AdvanceClosedEmbers(Il2Cpp.Fire fire, float timeOfDaySeconds)
        {
            if (fire == null || fire.m_FireState != Il2Cpp.FireState.FullBurn) return;

            float duration = fire.m_EmberDurationSecondsTOD;
            if (duration <= 0f) return;
            if (!fire.m_UseEmbers)
            {
                fire.m_UseEmbers = true;
                fire.m_EmberTimer = 0f;
            }

            float timer = fire.m_EmberTimer;
            if (timer >= duration) return;

            float step = Mathf.Min(timeOfDaySeconds, duration - timer);
            fire.m_EmberTimer = timer + step;
            fire.m_ElapsedOnTODSeconds += step;
            fire.m_ElapsedOnTODSecondsUnmodified += step;
        }

        private static bool IsPotFireStillAlive(Il2Cpp.CookingPotItem pot)
        {
            if (!pot.AttachedFireIsBurning()) return false;
            return IsFireStillAlive(pot.GetFireBeingUsed());
        }
    }
}
