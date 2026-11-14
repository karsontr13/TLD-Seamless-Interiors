using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── TIME INSIDE A CLOSED CLONE ───
        //
        // PROBLEM: leaving a building closes the clone with MasterInterior.SetActive(false).
        // Unity then stops calling Update on everything underneath it, and the two things in
        // a building that measure time in Update stop with it:
        //   * CookingPotItem - m_CookingElapsedHours (cooking, melting snow, boiling water)
        //   * Fire           - m_ElapsedOnTODSeconds (how much of the fire's life is spent)
        //   * KeroseneLampItem, TorchItem, FlareItem - the fuel and burn time of a light left lit
        //
        // So a pot left boiling in the camp office made no progress at all while the player
        // was outside: come back half an hour later and the timer sits exactly where it was.
        //
        // The vanilla game never hits this because leaving a building UNLOADS the interior
        // scene: the pot and the fire are serialised together with the hours played at that
        // moment (CookingPotItemSaveDataProxy.m_HoursPlayedWhenSerialized,
        // FireSaveDataProxy.m_HoursPlayed) and Deserialize catches the missing hours up when
        // the scene comes back. This mod deliberately skips that scene transition, so the
        // catch-up has to happen here instead.
        //
        // WHAT THIS DOES: on every frame in which a clone is closed, the time the game would
        // have given those components is added to their accumulators by hand. The amount
        // comes from TimeOfDay.GetTODSeconds(Time.deltaTime) - the same conversion the
        // components' own Update uses - so accelerated time (sleeping, or passing time in a
        // snow shelter while a stove burns indoors) is followed automatically.
        //
        // Derived values are deliberately NOT computed here: m_PercentCooked, the cooking
        // state and whether the fire goes out are all recomputed by the components
        // themselves from these accumulators on the first Update after the clone opens
        // again. This code only has to make sure the accumulators are not missing any hours.
        //
        // WHY IT CANNOT DOUBLE COUNT: the work is done ONLY while the clone is inactive,
        // which is exactly when Unity is not calling the components' own Update. The brief
        // activate / work / deactivate cycles the save and hydration code performs are seen
        // here as "open" and skipped, so those frames are counted once, by the game.

        // Rebuilding the component lists is cheap but not free, so a closed clone is
        // re-scanned only this often. Nothing new can appear inside a closed clone while the
        // player is outside; this interval is a safety net for the save/load paths that do
        // put objects into a closed clone (DelayedFireRestore).
        private const float CLOSED_INTERIOR_RESCAN_INTERVAL = 60f;

        public static void TickClosedInteriorTime()
        {
            // Cloning toggles MasterInterior on and off repeatedly and the screen is black
            // while it runs - there is no game time passing that anyone can observe.
            if (s_ScreenHeldBlack || IsAnyCloningActive()) return;

            var timeOfDay = GameManager.GetTimeOfDayComponent();
            if (timeOfDay == null) return;

            // The exact conversion Fire.Update and CookingPotItem.Update use. With the game
            // paused Time.deltaTime is 0, so a paused game adds nothing.
            float timeOfDaySeconds = timeOfDay.GetTODSeconds(Time.deltaTime);
            if (timeOfDaySeconds <= 0f) return;

            float timeOfDayHours = timeOfDaySeconds / 3600f;

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted) continue;

                GameObject master = instance.MasterInterior;
                if (master == null) continue;

                // A clone parked for another region is left to the game's own catch-up for its
                // timers: changing region writes a save and reloads it, and FireManager.Deserialize
                // then advances these same fires from the save's timestamp. Ticking them here as
                // well would count those hours twice. Only the heat keeps running (see below).
                if (instance.InteriorPersisted)
                {
                    try { AdvanceParkedInteriorHeat(instance, timeOfDaySeconds); }
                    catch (System.Exception exception)
                    {
                        instance.ParkedFires.Clear();
                        instance.ParkedFireSecondsLeft.Clear();
                        ModLogger.Warning($"[CLOSED-TIME] {instance.Config.ResolvedInstanceId}: its fires' heat could not be kept going while the building is parked: {exception.Message}");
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

                // This runs every frame and calls into IL2CPP on components whose
                // GameObject is switched off. Without the guard a single unexpected throw
                // would come out of OnUpdate and take the terrain holes and the lighting
                // guard down with it, every frame, for the rest of the session.
                try
                {
                    // Just closed (the player walked out), or first sight of an already
                    // closed clone: collect what has to be kept running.
                    if (needsRescan) RebuildClosedInteriorTimeCache(instance);

                    AdvanceClosedInterior(instance, timeOfDaySeconds, timeOfDayHours);
                }
                catch (System.Exception exception)
                {
                    // Drop the lists - whatever is in them is what threw - and hold off
                    // until the next scheduled rescan instead of retrying (and logging)
                    // every single frame.
                    instance.ClosedFires.Clear();
                    instance.ClosedCookingPots.Clear();
                    instance.ClosedLamps.Clear();
                    instance.ClosedTorches.Clear();
                    instance.ClosedFlares.Clear();
                    instance.ClosedEvolveItems.Clear();
                    instance.ClosedTimeCacheDirty = false;
                    instance.ClosedTimeNextRescan = Time.time + CLOSED_INTERIOR_RESCAN_INTERVAL;

                    ModLogger.Warning($"[CLOSED-TIME] Time could not be advanced for {instance.Config.ResolvedInstanceId}: {exception.Message}");
                }
            }
        }

        // ─── HEAT WHILE PARKED FOR ANOTHER REGION ───
        //
        // In the vanilla game a fire left burning in an interior keeps warming that interior
        // after its scene is gone: a temperature mod takes the fire's remaining life with it when
        // the scene unloads and heats from that. Here nothing unloads, so the same thing is done
        // by keeping the heat source running - for exactly as long as the fire had life left.
        // The fire's own timers stay untouched; the game advances them when the region returns.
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

            if (s_DebugBounds && instance.ParkedFires.Count > 0)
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
        public static void InvalidateClosedInteriorTimeCaches()
        {
            foreach (var instance in ActiveInteriors.Values)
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

            // Only what is UNDER MasterInterior matters: that is exactly the set Unity stops
            // updating when the clone closes. A fire or a pot that was never adopted into
            // the clone stays active in the world and keeps ticking on its own.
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

            if (s_DebugBounds && (instance.ClosedFires.Count > 0 || instance.ClosedCookingPots.Count > 0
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

                // Mirrors what Fire.Update accumulates. The weather adjustment
                // (Fire.GetWeatherAdjustedElapsedDuration) is deliberately skipped: it
                // reacts to cold and wind, and a fire inside a building is sheltered from
                // both, so the unmodified duration is the right answer here.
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

                    // The two countdowns the interface reads are normally derived from
                    // m_CookingElapsedHours on the next Update, which makes these two lines
                    // a no-op. They are written anyway so the numbers are already right on
                    // the frame the clone re-opens, before that Update has run.
                    float minutes = timeOfDayHours * 60f;
                    pot.m_MinutesUntilCooked = Mathf.Max(0f, pot.m_MinutesUntilCooked - minutes);
                    pot.m_MinutesUntilRuined = Mathf.Max(0f, pot.m_MinutesUntilRuined - minutes);
                }
                else
                {
                    // Fire out: the game gives interrupted cooking a grace period before it
                    // is cancelled (CookingPotItem.CheckForFireBurntOut). Letting that run
                    // too is what keeps "the fire died while I was away" from turning into
                    // free, indefinitely paused cooking.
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
        public static bool IsInsideAnyInteriorVolume(Vector3 position)
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted) continue;
                if (instance.IsPositionInVolume(position)) return true;
            }
            return false;
        }

        // Lamps, torches and flares burning inside the closed building. Only their fuel and burn
        // time are moved on - the same fields the vanilla save's catch-up writes (KeroseneLampItem
        // .Deserialize calls this very ReduceFuel). Their Update is deliberately NOT called: it
        // also re-enables renderers and objects, moves audio sources, drives the player's hands,
        // animation and control mode, and runs the ignite / extinguish paths - none of which
        // belongs to a building nobody is in. Whether the torch is spent and the lamp is out is
        // decided by the components themselves on their first Update after the building opens.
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

        // IsBurning() alone is not enough while the clone is closed: it reports the fire's
        // STATE, and the state is only re-evaluated in Fire.Update, which is not running. A
        // fire whose life has been used up therefore still says it is burning until the
        // clone opens again, so the remaining life is checked directly.
        private static bool IsFireStillAlive(Il2Cpp.Fire fire)
        {
            if (fire == null) return false;
            if (!fire.IsBurning()) return false;
            return fire.GetRemainingLifeTimeSeconds() > 0f;
        }

        // Fuel gone: the game goes Off once m_EmberTimer reaches the ember duration, while the elapsed
        // clock runs on (measured). Both are counted here, so a fire left for days is out on return.
        private static void AdvanceClosedEmbers(Il2Cpp.Fire fire, float timeOfDaySeconds)
        {
            if (fire == null || !fire.IsBurning() || !fire.m_UseEmbers) return;

            float duration = fire.m_EmberDurationSecondsTOD;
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
