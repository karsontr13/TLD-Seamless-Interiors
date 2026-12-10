using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Saves and restores the fires of a room.
    internal static class RoomFireSave
    {
        internal static void RestoreSceneSaveData(SeamlessInteriorInstance instance)
        {
            string currentSaveName = SaveGameSystem.m_CurrentSaveName;
            if (!string.IsNullOrEmpty(currentSaveName))
            {
                // Always: a building with no saved fires is marked restored too, so its fire file starts being written.
                RequestFireRestore();
                // LoadSceneDataAdditive was removed: gear, container and placeable data now come entirely from JSON, and fire data is handled by FireManagerStealerPatch.
            }
        }

        // Fires in clone scenes across a save/load: only one restore may be in flight, because the shared blob is consumed by the restore.
        private static bool s_FireRestorePending = false;

        // Cap on the wait below, a little longer than TryBatchUpdateEnvironment's own 30 seconds, so a stalled load still restores the fires of what was built.
        private const float FIRE_RESTORE_MAXIMUM_WAIT = 35f;

        private static void RequestFireRestore()
        {
            if (s_FireRestorePending) return;

            s_FireRestorePending = true;
            MelonCoroutines.Start(DelayedFireRestore());
        }

        private const float FIRE_RESTORE_POLL_SECONDS = 0.25f;

        // Re-applies the saved fires: buildings near the player as soon as they are built, the far ones once the region is done.
        private static IEnumerator DelayedFireRestore()
        {
            // The game's records stay after the last pass: a building built later in the session falls back on them too.
            float waited = 0f;
            while (true)
            {
                bool regionBuilt = Safehouse.AreAllInstancesReady() && !Safehouse.IsAnyCloningActive();
                bool lastPass = regionBuilt || waited >= FIRE_RESTORE_MAXIMUM_WAIT;
                if (lastPass || HasNearbyBuildingAwaitingFires())
                {
                    // A couple of frames, so the newest building's fire objects have finished waking up.
                    yield return null;
                    yield return null;
                    yield return RestoreFiresOfBuiltBuildings(waited);
                }
                if (lastPass) break;

                yield return new WaitForSeconds(FIRE_RESTORE_POLL_SECONDS);
                waited += FIRE_RESTORE_POLL_SECONDS;
            }

            s_FireRestorePending = false;
        }

        // A built building near the player whose fires still carry the template's state instead of the saved one.
        private static bool HasNearbyBuildingAwaitingFires()
        {
            Vector3 playerPosition;
            if (!RegionLifecycle.TryGetPlacedPlayerPosition(out playerPosition)) return false;
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.FiresRestored || !RegionLifecycle.IsBuiltForPlay(instance)) continue;
                if (!string.IsNullOrEmpty(region) && instance.Config.ExteriorSceneName != region) continue;
                if (instance.DistanceFrom(playerPosition) <= Safehouse.NEARBY_BUILDING_RANGE) return true;
            }
            return false;
        }

        private static IEnumerator RestoreFiresOfBuiltBuildings(float waited)
        {
            string blob = FireManagerStealerPatch.s_StolenFireData;
            int registered = RegisterCloneFiresWithManager();

            yield return null;
            yield return null;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[FIRE-RESTORE] Waited {waited:F2}s, {registered} clone fire objects registered with FireManager, applying fire data.");

            // Diagnostics (verbose only, see FireDiagnostics.cs).
            if (!string.IsNullOrEmpty(blob)) FireDiagnostics.DumpFireBlob(blob, "load");
            FireDiagnostics.DumpFireState("before-load");

            // No second FireManager.Deserialize: it skips fires in switched-off hierarchies and re-creates fires with new guids; instead the same per-fire restore is applied to the fires this mod owns, matched by guid, and PruneDuplicateFires clears old duplicates.
            if (RestoreAllCloneFireStates(blob) == 0) yield break;
            PruneDuplicateFires();

            // The same fires, straight after. Compared with the dump above this says
            // whether the restore actually reached them.
            FireDiagnostics.DumpFireState("after-load");

            // A pruned duplicate is a destroyed object, so the closed-clone time lists may hold a reference to one (see FrozenTime.cs).
            ModServices.FrozenTime.InvalidateClosedInteriorTimeCaches();
        }

        // Every built building's fires, from its own fire file, else the region's kept records, else the game's save; each is then marked restored.
        // Returns how many buildings were handled.
        private static int RestoreAllCloneFireStates(string blob)
        {
            // Only the loaded region's buildings: a clone kept for another region has live fires of its own.
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            FireFiles.KeepRegionFireFallback(region, blob);

            Dictionary<string, string> blobRecords = FireFiles.ReadRegionFireFallback(region);
            if (blobRecords == null && !string.IsNullOrEmpty(blob))
            {
                try { blobRecords = ParseBurningFireRecords(blob); }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-RESTORE] Fire records could not be parsed", exception); }
            }

            int restored = 0, fromFiles = 0, fromGameSave = 0, opened = 0, handled = 0;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null || !RegionLifecycle.IsBuiltForPlay(instance)) continue;
                if (!string.IsNullOrEmpty(region) && instance.Config.ExteriorSceneName != region) continue;
                // Restored once per build: applied again later it would relight a fire put out since the save.
                if (instance.FiresRestored) continue;

                Dictionary<string, string> records = FireFiles.ReadBurningFireRecords(instance);
                if (records != null) fromFiles++;
                else if (blobRecords != null) { records = blobRecords; fromGameSave++; }

                if (records != null && records.Count > 0)
                {
                    bool openedNow;
                    restored += RestoreCloneFireStates(records, instance, out openedNow);
                    if (openedNow) opened++;
                }
                instance.FiresRestored = true;
                handled++;
            }

            if (handled > 0)
                ModLogger.Info($"[FIRE-RESTORE] {restored} fires in closed buildings restored ({opened} buildings were opened for one frame to do it; {fromFiles} buildings read their own fire file, {fromGameSave} the game's save).");
            return handled;
        }

        // Fires stacked on top of each other: fires within a few centimetres are copies, and only unlit, unowned copies that are not the keeper may be removed.
        private const float DUPLICATE_FIRE_RADIUS = 0.05f;

        private static int PruneDuplicateFires()
        {
            var managerFires = VanillaView.RealFires();
            if (managerFires == null || managerFires.Count < 2) return 0;

            var live = new List<Il2Cpp.Fire>(managerFires.Count);
            try
            {
                foreach (var fire in managerFires)
                    if (fire != null && fire.gameObject != null) live.Add(fire);
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-DEDUP] The fire list could not be read", exception);
                return 0;
            }

            float squaredRadius = DUPLICATE_FIRE_RADIUS * DUPLICATE_FIRE_RADIUS;
            var claimed = new bool[live.Count];
            var group = new List<Il2Cpp.Fire>();
            int removed = 0;

            for (int index = 0; index < live.Count; index++)
            {
                if (claimed[index]) continue;
                claimed[index] = true;

                group.Clear();
                group.Add(live[index]);

                Vector3 anchor = live[index].transform.position;
                for (int innerIndex = index + 1; innerIndex < live.Count; innerIndex++)
                {
                    if (claimed[innerIndex]) continue;
                    if ((live[innerIndex].transform.position - anchor).sqrMagnitude > squaredRadius) continue;

                    claimed[innerIndex] = true;
                    group.Add(live[innerIndex]);
                }

                if (group.Count < 2) continue;

                int keeper = ChooseFireToKeep(group);

                for (int deepIndex = 0; deepIndex < group.Count; deepIndex++)
                {
                    if (deepIndex == keeper) continue;

                    Il2Cpp.Fire dup = group[deepIndex];
                    if (dup == null || dup.gameObject == null) continue;

                    if (FrozenTime.IsFireStillAlive(dup)) continue;                       // in use
                    if (ModServices.InteriorRegistry.FindInstanceOwning(dup.transform) != null) continue;   // clone's own

                    string name = "?", parent = "ROOT";
                    try { name = dup.gameObject.name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] dup.gameObject.name failed", exception); }
                    try { if (dup.transform.parent != null) parent = dup.transform.parent.name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] dup.transform.parent.name failed", exception); }

                    try
                    {
                        Il2Cpp.FireManager.RemoveFire(dup);
                        UnityEngine.Object.Destroy(dup.gameObject);
                        removed++;

                        ModLogger.Info($"[FIRE-DEDUP] Duplicate fire deleted: '{name}' parent={parent} pos=({anchor.x:F2},{anchor.y:F2},{anchor.z:F2})");
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.ErrorOnce($"[FIRE-DEDUP] '{name}' could not be deleted", exception);
                    }
                }
            }

            if (removed > 0)
                ModLogger.Info($"[FIRE-DEDUP] {removed} overlapping duplicate fires cleaned up, {VanillaView.RealFires().Count} fires left in FireManager.");

            return removed;
        }

        // The most "real" member of a stack: one that is alight, then one the mod owns, then one attached to a stove or campfire, then anything with a parent; a tie keeps the first.
        private static int ChooseFireToKeep(List<Il2Cpp.Fire> group)
        {
            int best = 0;
            int bestScore = -1;

            for (int index = 0; index < group.Count; index++)
            {
                Il2Cpp.Fire fire = group[index];
                if (fire == null || fire.gameObject == null) continue;

                int score = 0;
                try { if (FrozenTime.IsFireStillAlive(fire)) score += 8; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] IsFireStillAlive failed", exception); }
                try { if (ModServices.InteriorRegistry.FindInstanceOwning(fire.transform) != null) score += 4; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] FindInstanceOwning failed", exception); }

                try
                {
                    Transform transform = fire.transform.parent;
                    if (transform != null)
                    {
                        score += 1;
                        if (transform.GetComponentInParent<Il2Cpp.WoodStove>() != null
                            || transform.GetComponentInParent<Il2Cpp.Campfire>() != null) score += 2;
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Scoring a fire failed", exception); }

                if (score > bestScore) { bestScore = score; best = index; }
            }

            return best;
        }

        // The same from a fire blob in the game's own format (a pre-mod save's region fires).
        internal static int RestoreCloneFireStates(string blob, SeamlessInteriorInstance instance)
        {
            if (string.IsNullOrEmpty(blob)) return 0;

            Dictionary<string, string> burning;
            try { burning = ParseBurningFireRecords(blob); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-RESTORE] Fire records could not be parsed", exception);
                return 0;
            }

            bool opened;
            return RestoreCloneFireStates(burning, instance, out opened);
        }

        private static bool TryApplyFireRecord(Il2Cpp.Fire fire, string record)
        {
            try
            {
                fire.Deserialize(record);
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[FIRE-RESTORE] The state of '{fire.gameObject.name}' could not be applied", exception);
                return false;
            }
        }

        private static void LogRelitFire(Il2Cpp.Fire fire, Vector3 position)
        {
            bool lit = false; float life = 0f;
            try { lit = fire.IsBurning(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.IsBurning failed", exception); }
            try { life = fire.GetRemainingLifeTimeSeconds(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.GetRemainingLifeTimeSeconds failed", exception); }

            ModLogger.Info($"[FIRE-RESTORE] '{fire.gameObject.name}' relit: burning={lit} remainingLife={life:F1}s pos=({position.x:F2},{position.y:F2},{position.z:F2})");
        }

        // Applying the saved fire state to one building's fires: records are matched to clone fires by guid and the game's own per-fire Fire.Deserialize is applied, only to fires the save says should be burning and are not.
        private static int RestoreCloneFireStates(Dictionary<string, string> burning, SeamlessInteriorInstance instance, out bool opened)
        {
            opened = false;
            if (burning == null || burning.Count == 0 || instance == null || instance.MasterInterior == null) return 0;

            // Which fires actually need putting back.
            var work = new List<KeyValuePair<Il2Cpp.Fire, string>>();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
            {
                if (fire == null || fire.gameObject == null) continue;

                string key = GetFireKey(fire);
                if (string.IsNullOrEmpty(key)) continue;

                string record;
                if (!burning.TryGetValue(key, out record)) continue;

                bool alreadyLit = false;
                try { alreadyLit = fire.IsBurning(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.IsBurning failed", exception); }
                if (alreadyLit) continue;

                work.Add(new KeyValuePair<Il2Cpp.Fire, string>(fire, record));
            }

            if (work.Count == 0) return 0;

            int restored = 0;

            // A closed building is opened only for the few statements below, with no yield before it is shut again, so Unity draws nothing of it.
            var toOpen = new List<GameObject>();
            if (!instance.MasterInterior.activeSelf) toOpen.Add(instance.MasterInterior);
            opened = toOpen.Count > 0;
            foreach (var gameObject in toOpen)
                if (gameObject != null) gameObject.SetActive(true);

            try
            {
                foreach (var entry in work)
                {
                    Il2Cpp.Fire fire = entry.Key;
                    if (fire == null || fire.gameObject == null) continue;

                    // The clone owns the position, the save owns the state: the fire's transform is put back where the clone had it.
                    Vector3 position = fire.transform.position;
                    Quaternion rotation = fire.transform.rotation;

                    if (!TryApplyFireRecord(fire, entry.Value)) continue;
                    restored++;

                    fire.transform.position = position;
                    fire.transform.rotation = rotation;

                    if (ModLogger.IsVerbose) LogRelitFire(fire, position);
                }
            }
            finally
            {
                foreach (var gameObject in toOpen)
                    if (gameObject != null) gameObject.SetActive(false);
            }

            return restored;
        }

        // How a fire is addressed in the save: the record's m_Guid, or PDID on a clone; both are accepted.
        internal static string GetFireKey(Il2Cpp.Fire fire)
        {
            try
            {
                var objectGuid = fire.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) objectGuid = fire.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) return null;

                string modGuid = ModServices.ModGuidRegistry.ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(modGuid)) return modGuid;
                return objectGuid.PDID;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] GetFireKey failed", exception); return null; }
        }

        internal const string FIRE_REC_PAYLOAD = "\"m_SearializedFire\":\"";

        internal const string FIRE_REC_GUID = "\",\"m_Guid\":\"";

        // The blob is one record after another ("m_SearializedFire":"<escaped json>","m_Guid":"<guid>") and the separator cannot occur inside the escaped payload, so pairs can be lifted out without a JSON parser.
        internal static Dictionary<string, string> ParseBurningFireRecords(string blob)
        {
            var result = new Dictionary<string, string>();

            int index = 0;
            while (true)
            {
                int start = blob.IndexOf(FIRE_REC_PAYLOAD, index, System.StringComparison.Ordinal);
                if (start < 0) break;
                start += FIRE_REC_PAYLOAD.Length;

                int end = blob.IndexOf(FIRE_REC_GUID, start, System.StringComparison.Ordinal);
                if (end < 0) break;

                int guidStart = end + FIRE_REC_GUID.Length;
                int guidEnd = blob.IndexOf('"', guidStart);
                if (guidEnd < 0) break;

                index = guidEnd + 1;

                string guid = blob.Substring(guidStart, guidEnd - guidStart);
                if (string.IsNullOrEmpty(guid)) continue;

                string payload = JsonUnescape(blob.Substring(start, end - start));
                if (!RecordSaysBurning(payload)) continue;

                result[guid] = payload;
            }

            return result;
        }

        // FireState: Off=0, Starting_*=1..5, FullBurn=6, Blownout=7. A record with no state
        // at all is a fire that was never lit - the scene template already has it that way.
        private static bool RecordSaysBurning(string payload)
        {
            string state = SaveText.ExtractString(payload, "\"m_FireStateProxy\":\"", "\"");
            if (string.IsNullOrEmpty(state)) return false;

            return state != "Off" && state != "Blownout";
        }

        private static string JsonUnescape(string text)
        {
            if (text.IndexOf('\\') < 0) return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character != '\\' || index + 1 >= text.Length) { builder.Append(character); continue; }

                char next = text[++index];
                switch (next)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    default: builder.Append('\\').Append(next); break;
                }
            }
            return builder.ToString();
        }

        // FireManager only knows fires registered with it and Serialize walks only that list, so a clone fire missing from it would be absent from the next save.
        public static int RegisterCloneFiresWithManager()
        {
            int added = 0;

            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;

                // includeInactive: a closed clone is switched off, and its stove still has
                // to be in the list.
                var allFires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true);
                foreach (var fire in allFires)
                    if (fire != null && !VanillaView.RealFires().Contains(fire)) { Il2Cpp.FireManager.AddFire(fire); added++; }

                var allWoodStoves = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.WoodStove>(true);
                foreach (var woodStove in allWoodStoves)
                    if (woodStove != null && !VanillaView.RealWoodStoves().Contains(woodStove)) { Il2Cpp.FireManager.AddWoodStove(woodStove); added++; }

                var allCampfires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Campfire>(true);
                foreach (var campfire in allCampfires)
                    if (campfire != null && !VanillaView.RealCampfires().Contains(campfire)) { Il2Cpp.FireManager.AddCampfire(campfire); added++; }
            }

            return added;
        }

        // Fire.Serialize reads m_HeatSource unchecked, and only Fire.Awake sets it; a fire in a clone
        // never switched on throws and the whole region's fire data is lost from the save.
        public static void PrepareFiresForSave()
        {
            var fires = VanillaView.RealFires();
            if (fires == null) return;

            int woken = 0, dropped = 0;
            for (int index = fires.Count - 1; index >= 0; index--)
            {
                var fire = fires[index];
                if (fire != null && fire.m_HeatSource == null) { fire.m_HeatSource = fire.GetComponent<Il2Cpp.HeatSource>(); if (fire.m_HeatSource != null) woken++; }
                if (fire == null || fire.m_HeatSource == null) { fires.RemoveAt(index); dropped++; }
            }

            if (woken > 0 || dropped > 0)
                ModLogger.Info($"[FIRE-SAVE] Before the save: {woken} fires that never woke up were prepared, {dropped} invalid entries taken off the list.");
        }
    }
}
