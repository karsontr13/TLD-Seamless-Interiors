using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;

namespace SeamlessInteriors
{
    internal static class SaveDeletion
    {
        // The save is gone, the mod's data goes with it: the game's deletion hooks name the save, and a sweep checks saved names against the game's slot list; the currently played save, saves during a save or restore, an unreadable slot list and BayatVeri are never touched.

        // The list sweep runs off the game's own save-list refresh, which fires several
        // times while the player walks around the menus. One pass per interval is plenty.
        private const float ORPHAN_SWEEP_MINIMUM_INTERVAL = 2f;
        private static float s_LastOrphanSweepAt = -999f;

        // Two sweeps must agree before anything is deleted: the first only remembers the name, and a later refresh at least ORPHAN_SWEEP_MIN_INTERVAL away acts on it.
        private static readonly HashSet<string> s_MissingOnce = new HashSet<string>();

        // While the main menu is up the sweep is also given a turn of its own every few seconds, since the menu does not always offer a second refresh.
        private const float MENU_SWEEP_INTERVAL = 3f;
        private static float s_NextMenuSweepAt;

        public static void TickDeletedSaveSweep()
        {
            if (!SeamlessInteriorsMod.IsDeleteDataWithSaveEnabled) return;

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < s_NextMenuSweepAt) return;
            s_NextMenuSweepAt = now + MENU_SWEEP_INTERVAL;

            // Only at the main menu: no playthrough is loaded there, so nothing can be
            // half-written, and it is the one screen where saves are deleted.
            try { if (!GameManager.IsMainMenuActive()) return; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] TickDeletedSaveSweep failed", exception); return; }

            SweepDeletedSaveData("main menu", false);
        }

        // 1. The game named the save it is deleting.
        public static void OnGameDeletedSave(string saveName, string why)
        {
            if (!SeamlessInteriorsMod.IsDeleteDataWithSaveEnabled) return;
            if (string.IsNullOrEmpty(saveName)) return;

            if (IsSaveCurrentlyBeingPlayed(saveName))
            {
                // The game is rewriting the slot it is playing; deleting this save's files would throw away the running playthrough's interiors.
                ModLogger.Warning($"[SAVE-DELETE] '{saveName}' is the save currently being played - the mod data was NOT TOUCHED ({why}).");
                return;
            }

            DeleteModDataFor(saveName, why);
        }

        // 2. Nobody told us: ask the game about every save the mod still holds data for.
        public static void SweepDeletedSaveData(string why, bool force)
        {
            if (!SeamlessInteriorsMod.IsDeleteDataWithSaveEnabled) return;

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!force && now - s_LastOrphanSweepAt < ORPHAN_SWEEP_MINIMUM_INTERVAL) return;
            s_LastOrphanSweepAt = now;

            // Mid-save and mid-load the slot list is a moving target, and a file the mod
            // is writing this very moment must not be pulled out from under it.
            try
            {
                if (SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress())
                    return;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Reading whether a restore is in progress failed", exception); }

            List<string> names = CollectSaveNamesWithData();
            if (names.Count == 0) return;

            if (!SlotListReadable())
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[SAVE-DELETE] The game's save list cannot be read ({why}) - {names.Count} save names were not checked.");
                return;
            }

            foreach (string name in names)
            {
                if (IsSaveCurrentlyBeingPlayed(name)) { s_MissingOnce.Remove(name); continue; }

                if (SaveStillExists(name))
                {
                    // It was there all along - the earlier reading was a list still being
                    // filled, not a deleted save.
                    s_MissingOnce.Remove(name);
                    continue;
                }

                if (s_MissingOnce.Add(name))
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[SAVE-DELETE] '{name}' does not appear in the save list - waiting for a second check ({why}).");
                    continue;
                }

                s_MissingOnce.Remove(name);
                DeleteModDataFor(name, why + " - the save no longer exists");
            }
        }

        // The actual removal.
        private static int DeleteModDataFor(string saveName, string why)
        {
            string dataDirectory;
            try { dataDirectory = ModServices.ModPaths.DataDirectory(); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SAVE-DELETE] The data folder could not be reached", exception);
                return 0;
            }

            // "sandbox1_" cannot match "sandbox13_" - the underscore is what separates the
            // save name from the building id, so it belongs in the prefix.
            string prefix = saveName + "_";

            string[] paths;
            try { paths = Directory.GetFiles(dataDirectory); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SAVE-DELETE] The data folder could not be listed", exception);
                return 0;
            }

            int deleted = 0;
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                if (!name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[SAVE-DELETE] '{name}' could not be deleted", exception);
                }
            }

            // Old files already copied into ModData; ModData deletes its own file with the save.
            string importedFolder = Path.Combine(Path.Combine(dataDirectory, SaveStoreMigration.ImportedFilesFolderName), saveName);
            try { if (Directory.Exists(importedFolder)) { Directory.Delete(importedFolder, true); deleted++; } }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[SAVE-DELETE] '{importedFolder}' could not be deleted", exception); }

            bool prefsCleared = ClearSaveScopedPrefsIfAny(saveName);

            // A memo decided for a save that no longer exists must not answer for the next
            // game handed the same name.
            if (SaveIdentity.s_SaveIdentityCheckedFor == saveName) SaveIdentity.ForgetSaveIdentity("save deleted");

            if (deleted > 0 || prefsCleared)
            {
                ModLogger.Info($"[SAVE-DELETE] Mod data for '{saveName}' was removed ({why}): {deleted} files{(prefsCleared ? " + PlayerPrefs records" : "")}.");
            }
            else if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[SAVE-DELETE] There was no mod data to remove for '{saveName}' ({why}).");
            }

            return deleted;
        }

        // The "loot was generated" flags and the "player was inside" record live in PlayerPrefs by save name, so they are cleared as well; nothing is written unless something is there.
        private static bool ClearSaveScopedPrefsIfAny(string saveName)
        {
            bool any = false;
            try
            {
                foreach (var config in InteriorCatalog.SupportedInteriors)
                {
                    if (config == null) continue;
                    if (UnityEngine.PlayerPrefs.HasKey(config.SaveKeyPrefix + saveName)) { any = true; break; }
                }

                if (!any) any = UnityEngine.PlayerPrefs.HasKey(SaveData.PLAYER_INSIDE_KEY_PREFIX + saveName);
                if (!any) any = UnityEngine.PlayerPrefs.HasKey(SaveData.PLAYER_LOCALPOS_KEY_PREFIX + saveName);
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SAVE-DELETE] PlayerPrefs could not be queried", exception);
                return false;
            }

            if (!any) return false;

            SaveIdentity.ClearSaveScopedPrefs(saveName);
            return true;
        }

        // What the game can tell us: "this save is the one being played" is only true while a game is on screen, since m_CurrentSaveName survives the trip to the main menu.
        private static bool IsSaveCurrentlyBeingPlayed(string saveName)
        {
            string current = null;
            try { current = SaveGameSystem.m_CurrentSaveName; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] SaveGameSystem.m_CurrentSaveName failed", exception); }

            if (string.IsNullOrEmpty(current)) return false;
            if (!string.Equals(current, saveName, System.StringComparison.Ordinal)) return false;

            try { if (GameManager.IsMainMenuActive()) return false; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] GameManager.IsMainMenuActive failed", exception); }

            // No player object means no playthrough on screen; if even this cannot be answered the name match stands, since keeping data is the recoverable mistake.
            try { if (GameManager.GetPlayerTransform() == null) return false; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] GameManager.GetPlayerTransform failed", exception); }

            return true;
        }

        // Does the game still have this save? Both questions must answer "no", and anything throwing is read as "yes, keep the data".
        private static bool SaveStillExists(string saveName)
        {
            try { if (SaveGameSlots.HasSaveSlot(saveName)) return true; }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose) ModLogger.Info($"[SAVE-DELETE] HasSaveSlot('{saveName}') could not be queried: {exception.Message}");
                return true;
            }

            try { if (SaveGameSlots.SaveExists(saveName)) return true; }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose) ModLogger.Info($"[SAVE-DELETE] SaveExists('{saveName}') could not be queried: {exception.Message}");
                return true;
            }

            return false;
        }

        // The canary: an empty or still-loading save list, or any refused question, is treated as unreadable.
        private static readonly SaveSlotType[] SLOT_TYPES =
        {
            SaveSlotType.SANDBOX, SaveSlotType.STORY, SaveSlotType.CHALLENGE,
            SaveSlotType.CHECKPOINT, SaveSlotType.AUTOSAVE
        };

        private static bool SlotListReadable()
        {
            try
            {
                if (!SaveGameSlots.HasLoadedAllSavedGameFiles) return false;

                foreach (SaveSlotType type in SLOT_TYPES)
                    if (SaveGameSlots.SlotsAreLoading(type)) return false;

                return SaveGameSlots.GetNumSaveSlotsInUse() > 0;
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose) ModLogger.Info($"[SAVE-DELETE] The save list could not be queried: {exception.Message}");
                return false;
            }
        }

        // Which saves does the data directory still speak for?
        private static List<string> CollectSaveNamesWithData()
        {
            var names = new List<string>();

            string dataDirectory;
            try { dataDirectory = ModServices.ModPaths.DataDirectory(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] CollectSaveNamesWithData failed", exception); return names; }

            string[] paths;
            try { paths = Directory.GetFiles(dataDirectory); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] CollectSaveNamesWithData failed", exception); return names; }

            foreach (string path in paths)
            {
                string file = Path.GetFileName(path);

                // Everything the mod writes is "<save>_<building><suffix>", so the save name is what stands before the first underscore.
                int cut = file.IndexOf('_');
                if (cut <= 0) continue;

                string name = file.Substring(0, cut);
                if (!LooksLikeSlotName(name)) continue;
                if (!names.Contains(name)) names.Add(name);
            }

            return names;
        }

        // A slot name is a type prefix followed by the game id ("sandbox29", "story4"); nothing else is offered to the game as a save name.
        private static bool LooksLikeSlotName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 32) return false;

            int index = 0;
            while (index < name.Length && char.IsLetter(name[index])) index++;

            if (index == 0) return false;            // no prefix
            if (index == name.Length) return false;  // no id

            for (int innerIndex = index; innerIndex < name.Length; innerIndex++)
                if (!char.IsDigit(name[innerIndex])) return false;

            return true;
        }
    }
}
