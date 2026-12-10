using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Which playthrough does this data belong to? A random tag is written into the game's own save slot and next to the mod's files on every save; at load a mismatch moves the files to "BayatVeri\<save>_<date>\" instead of deleting them.

        // The key the tag lives under inside the game's own save slot; it is not a scene name, so nothing can mistake it for one.
        private const string SAVE_TAG_SLOT_KEY = "SeamlessInteriors_SaveTag";

        // Where quarantined data goes, under the mod's data directory.
        private const string STALE_DATA_DIRECTORY_NAME = "BayatVeri";

        // The tag belonging to the save that is currently loaded. Decided once per save
        // by EnsureSaveIdentity and stamped into the slot on every save after that.
        private static string s_CurrentSaveTag;

        // The save name EnsureSaveIdentity has already run for, so it runs once per save
        // and not once per building.
        private static string s_SaveIdentityCheckedFor;

        private const string SaveIdentityEntry = "save_id.json";

        // Back to the main menu: forget what was decided for the last save, since the memo was keyed on the save name and a new game can be handed the same name.
        public static void ForgetSaveIdentity(string why)
        {
            if (s_SaveIdentityCheckedFor == null && s_CurrentSaveTag == null) return;

            if (s_DebugBounds)
                ModLogger.Info($"[SAVE-IDENTITY] Identity memory reset ({why}) - the previous save was '{s_SaveIdentityCheckedFor}'.");

            s_SaveIdentityCheckedFor = null;
            s_CurrentSaveTag = null;
        }

        // The check, called at the top of Run() before anything is restored.
        public static void EnsureSaveIdentity()
        {
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return;

            // Once per save, not once per building.
            if (s_SaveIdentityCheckedFor == saveName) return;
            s_SaveIdentityCheckedFor = saveName;

            if (!IsSaveIdentityGuardEnabled)
            {
                s_CurrentSaveTag = null;
                ModLogger.Info("[SAVE-IDENTITY] Disabled (EnableSaveIdentityGuard=false) - the stale data check is not being performed.");
                return;
            }

            string slotTag;
            SlotTagProbe probe = ProbeSlotTag(saveName, out slotTag);

            string fileTag;
            float fileHours;
            bool haveFile = ReadSaveIdentityFile(saveName, out fileTag, out fileHours);
            float hoursNow = GetHoursPlayedSafe();

            // What the slot actually told us, every time. This is the one line that says
            // why the decision below went the way it did.
            ModLogger.Info($"[SAVE-IDENTITY] '{saveName}' slot probe: {probe} (save={Shorten(slotTag)}, files={(haveFile ? Shorten(fileTag) : "(yok)")}).");

            // Never stamped before: nothing can be proven, so nothing is touched and the tag is only settled so the next save can write it.
            if (!haveFile)
            {
                s_CurrentSaveTag = string.IsNullOrEmpty(slotTag) ? NewSaveTag() : slotTag;

                if (HasAnyModDataFor(saveName))
                {
                    ModLogger.Warning($"[SAVE-IDENTITY] '{saveName}' has mod data but no identity stamp (left by a version before this check). This load cannot be verified; if the interiors do not look like they belong to this save, reset the data of '{saveName}' with Tools\\ResetInteriorLoot.ps1. It is protected automatically from the next save on.");
                }
                else if (s_DebugBounds)
                {
                    ModLogger.Info($"[SAVE-IDENTITY] '{saveName}' will be stamped for the first time (tag={s_CurrentSaveTag}).");
                }
                return;
            }

            // Stamped before: the two must agree, and only a proven mismatch may throw anything away (ProbeSlotTag separates "unreadable" from "absent" with a canary).
            string reason = null;

            if (probe == SlotTagProbe.Unstamped)
            {
                // The slot's storage is readable and our key is not in it: the save was replaced by one made without the mod.
                reason = "the game's save file has no mod stamp";
            }
            else if (probe == SlotTagProbe.Tagged && slotTag != fileTag)
            {
                // Both sides are stamped and they disagree: two different playthroughs.
                reason = $"stamps differ (save={Shorten(slotTag)}, files={Shorten(fileTag)})";
            }
            else if (probe == SlotTagProbe.Stamped)
            {
                // The key is in the slot but its value could not be decoded. The save is
                // one the mod has stamped, so there is nothing to act on.
                ModLogger.Info($"[SAVE-IDENTITY] '{saveName}': the save file carries a stamp but its value could not be read - treated as verified (files={Shorten(fileTag)}).");
            }
            else if (probe == SlotTagProbe.Unreadable)
            {
                // We cannot see the slot's storage at all right now, so nothing can be
                // proven either way. Leaving the data alone is the only safe answer.
                ModLogger.Warning($"[SAVE-IDENTITY] '{saveName}': the game's save slot cannot be read right now, identity not verified - the data is NOT TOUCHED (files={Shorten(fileTag)}). The stale-data guard is off for this load; if the interiors do not look like they belong to this save, reset the data of '{saveName}' with Tools\\ResetInteriorLoot.ps1.");
            }

            if (reason == null)
            {
                s_CurrentSaveTag = fileTag;

                // Not a reason to throw anything away (loading an earlier save of the same game puts the clock back), but worth logging.
                if (hoursNow > 0f && fileHours > 0f && hoursNow + 0.5f < fileHours)
                {
                    ModLogger.Warning($"[SAVE-IDENTITY] '{saveName}': the played time went backwards ({fileHours:F2}h -> {hoursNow:F2}h). An older save of the same game may have been loaded; the interiors may be ahead of the world.");
                }
                else if (s_DebugBounds)
                {
                    ModLogger.Info($"[SAVE-IDENTITY] '{saveName}' verified (tag={Shorten(fileTag)}).");
                }
                return;
            }

            // ── Mismatch: the files belong to another game ───────────────────
            ModLogger.Warning($"[SAVE-IDENTITY] Mod data belonging to ANOTHER GAME was found for '{saveName}' - {reason}. The game reuses the slot names of deleted saves, which is how an old interior layout could bleed into a new game. The data is being quarantined.");

            QuarantineSaveData(saveName, reason);

            // The new game gets its own identity from here on; an existing slot tag is kept, since the files were the stale side.
            s_CurrentSaveTag = string.IsNullOrEmpty(slotTag) ? NewSaveTag() : slotTag;
        }

        // The stamp, called from the SaveSceneData patch: the tag goes into the game's slot first and the matching file straight after, in the same save operation.
        public static void StampSaveIdentity(SlotData slot)
        {
            if (!IsSaveIdentityGuardEnabled) return;
            if (slot == null) return;

            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return;

            // The tag and the files must end up in the same place: a slot that is not this save is left alone, since stamping another slot would make the next load quarantine good interiors.
            if (!SlotBelongsToSave(slot, saveName))
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[SAVE-IDENTITY] Stamp skipped: the slot written '{DescribeSlot(slot)}' is not the current save '{saveName}'.");
                return;
            }

            // Run() has not happened yet (saved before any building was built, or in an unsupported region): settle the identity now so the save is stamped anyway.
            if (s_SaveIdentityCheckedFor != saveName) EnsureSaveIdentity();
            if (string.IsNullOrEmpty(s_CurrentSaveTag)) return;

            string payload = "{\"v\":1,\"tag\":\"" + s_CurrentSaveTag + "\"}";

            bool stamped;
            try
            {
                stamped = SaveGameSlots.SaveDataToSlot(slot, SAVE_TAG_SLOT_KEY, (Il2CppSystem.String)payload);
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[SAVE-IDENTITY] The stamp could not be written to the save file: {exception.Message}");
                return;
            }

            // The companion file is only written when the slot really took the tag, so it never claims a tag the save does not have.
            if (!stamped)
            {
                ModLogger.Warning("[SAVE-IDENTITY] The game did not accept the stamp, the identity file is not being written.");
                return;
            }

            WriteSaveIdentityFile(saveName, s_CurrentSaveTag, GetHoursPlayedSafe());
        }

        // Quarantine, move never delete: copies every entry of this save to a folder on disk, then clears it from ModData.
        private static void QuarantineSaveData(string saveName, string reason)
        {
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string targetDirectory = Path.Combine(Path.Combine(ModPaths.DataDirectory(), STALE_DATA_DIRECTORY_NAME), saveName + "_" + stamp);

            int moved = 0;
            try
            {
                Directory.CreateDirectory(targetDirectory);

                foreach (string entryName in SaveStore.ListEntries())
                {
                    if (entryName == LegacyDataImportedEntry) continue;
                    try
                    {
                        File.WriteAllText(Path.Combine(targetDirectory, entryName), SaveStore.Read(entryName));
                        SaveStore.Delete(entryName);
                        moved++;
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.Warning($"[SAVE-IDENTITY] '{entryName}' could not be quarantined: {exception.Message}");
                    }
                }

                File.WriteAllText(Path.Combine(targetDirectory, "_REASON.txt"),
                    $"Save: {saveName}\r\nDate: {System.DateTime.Now}\r\nReason: {reason}\r\n\r\n" +
                    "This data looked like it belonged to ANOTHER game that used this slot name before.\r\n");
            }
            catch (System.Exception exception)
            {
                ModLogger.Error($"[SAVE-IDENTITY] The quarantine folder could not be prepared: {exception.Message}");
            }

            ResetInstanceStateAfterQuarantine();

            ModLogger.Info($"[SAVE-IDENTITY] {moved} entries quarantined: {targetDirectory}");
        }

        // PlayerPrefs records of older versions, addressed by save name.
        private static void ClearSaveScopedPrefs(string saveName)
        {
            foreach (var config in SupportedInteriors)
            {
                if (config == null) continue;
                UnityEngine.PlayerPrefs.DeleteKey(config.SaveKeyPrefix + saveName);
            }

            UnityEngine.PlayerPrefs.DeleteKey(PLAYER_INSIDE_KEY_PREFIX + saveName);
            UnityEngine.PlayerPrefs.DeleteKey(PLAYER_LOCALPOS_KEY_PREFIX + saveName);
            UnityEngine.PlayerPrefs.DeleteKey(PLAYER_LOCALROT_KEY_PREFIX + saveName);
            UnityEngine.PlayerPrefs.Save();
        }

        // A building probed before the quarantine (there is none in the normal flow, but
        // Run() order is not something to rely on) must not keep the answer it got.
        private static void ResetInstanceStateAfterQuarantine()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null) continue;
                instance.LegacyImport = LegacyImportState.Unknown;
                instance.LegacySource = LegacySourceKind.None;
                instance.LegacySourceId = null;
                instance.LegacyRawBlob = null;
                instance.JunkCleared = false;
            }
        }

        // What the game's save slot can tell us about our stamp: "no stamp" is evidence, "cannot read the storage" is not.
        private enum SlotTagProbe
        {
            Unreadable,  // the slot's storage cannot be read from here - prove nothing
            Unstamped,   // storage readable, our key is genuinely absent
            Stamped,     // our key is there, its value could not be decoded
            Tagged       // our key is there and the tag was read
        }

        private static SlotTagProbe ProbeSlotTag(string saveName, out string tag)
        {
            tag = ReadSaveTagFromSlot(saveName);
            if (!string.IsNullOrEmpty(tag)) return SlotTagProbe.Tagged;

            // The value did not come back. Does the key exist at all? This asks the slot
            // a plain yes/no question and never has to decode anything.
            if (SlotHasKey(saveName, SAVE_TAG_SLOT_KEY)) return SlotTagProbe.Stamped;

            // The canary: "our key is not there" only means something if the slot would have shown a key that is there, so one of the game's own entries is asked for with the same call.
            return SlotStorageReadable(saveName) ? SlotTagProbe.Unstamped : SlotTagProbe.Unreadable;
        }

        // Keys the game writes into every save of its own accord.
        private static string[] CanaryKeys()
        {
            var keys = new List<string>(3);
            try { if (!string.IsNullOrEmpty(SlotData.GLOBAL_KEY)) keys.Add(SlotData.GLOBAL_KEY); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] Reading SlotData.GLOBAL_KEY failed", exception); }
            try { if (!string.IsNullOrEmpty(SlotData.INFO_KEY)) keys.Add(SlotData.INFO_KEY); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] Reading SlotData.INFO_KEY failed", exception); }
            try { if (!string.IsNullOrEmpty(SlotData.BOOT_KEY)) keys.Add(SlotData.BOOT_KEY); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] Reading SlotData.BOOT_KEY failed", exception); }
            return keys.ToArray();
        }

        private static bool SlotStorageReadable(string saveName)
        {
            foreach (string key in CanaryKeys())
                if (SlotHasKey(saveName, key)) return true;

            return false;
        }

        private static bool SlotHasKey(string saveName, string key)
        {
            if (string.IsNullOrEmpty(key)) return false;

            try { if (SaveGameSlots.HasFilenameInSlot(saveName, key)) return true; }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[SAVE-IDENTITY] The slot key could not be queried ({key}): {exception.Message}");
            }

            return SlotKeyListContains(saveName, key);
        }

        // Second way to ask the same question: HasFilenameInSlot answers "no" for every key on this build, so GetSceneKeysForCurrentSaveSlot is used; an empty list means "cannot see the slot".
        private static bool SlotKeyListContains(string saveName, string key)
        {
            try
            {
                if (saveName != SaveGameSystem.m_CurrentSaveName) return false;

                var keys = SaveGameSlots.GetSceneKeysForCurrentSaveSlot();
                if (keys == null) return false;

                for (int index = 0; index < keys.Count; index++)
                    if (keys[index] == key) return true;
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[SAVE-IDENTITY] The slot key list could not be read ({key}): {exception.Message}");
            }

            return false;
        }

        // The generic argument decides how the game hands the value back, so both instantiations are tried and the first that yields a tag wins.
        private static string ReadSaveTagFromSlot(string saveName)
        {
            // Neither generic read ever returned the tag (2.55-2.60): the raw bytes are unpacked instead.
            try
            {
                string tag = ExtractTag(ReadRawSlotEntry(saveName, SAVE_TAG_SLOT_KEY));
                if (!string.IsNullOrEmpty(tag)) return tag;
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[SAVE-IDENTITY] The slot stamp could not be read (raw): {exception.Message}");
            }

            try
            {
                string raw;
                if (SaveGameSlots.TryLoadDataFromSlot<string>(saveName, SAVE_TAG_SLOT_KEY, out raw))
                    return ExtractTag(raw);
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[SAVE-IDENTITY] The slot stamp could not be read (string): {exception.Message}");
            }

            return null;
        }

        // One entry of a save slot as text: its bytes unpacked by the game's own routine, found by name
        // because its assembly is not referenced. Null when any step is missing.
        private static System.Reflection.MethodInfo s_SlotUnpack;
        private static bool s_SlotUnpackSearched;

        private static string ReadRawSlotEntry(string saveName, string key)
        {
            SlotData slot = SaveGameSlots.GetSaveSlotFromName(saveName);
            if (slot == null || slot.m_Dict == null) return null;

            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte> packed;
            if (!slot.m_Dict.TryGetValue(key, out packed) || packed == null) return null;

            if (!s_SlotUnpackSearched)
            {
                s_SlotUnpackSearched = true;
                foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    System.Type type = assembly.GetType("Il2CppTLD.Encryption.EncryptString", false);
                    s_SlotUnpack = type?.GetMethod("DecompressBytes", new[] { typeof(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>) });
                    if (s_SlotUnpack != null) break;
                }
            }
            if (s_SlotUnpack == null) return null;

            var unpacked = s_SlotUnpack.Invoke(null, new object[] { packed }) as Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>;
            if (unpacked == null) return null;
            byte[] bytes = unpacked;
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        private static bool ReadSaveIdentityFile(string saveName, out string tag, out float hours)
        {
            tag = null;
            hours = 0f;

            string text = SaveStore.Read(SaveIdentityEntry);
            if (text == null) return false;

            try
            {
                tag = ExtractTag(text);
                hours = ExtractFloat(text, "\"hours\":");
                return !string.IsNullOrEmpty(tag);
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[SAVE-IDENTITY] The identity file could not be read: {exception.Message}");
                return false;
            }
        }

        private static void WriteSaveIdentityFile(string saveName, string tag, float hours)
        {
            string json = "{\"v\":1,\"tag\":\"" + tag + "\"," +
                          "\"hours\":" + hours.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "," +
                          "\"saved\":\"" + System.DateTime.Now.ToString("s") + "\"}";

            SaveStore.Write(SaveIdentityEntry, json);
        }

        // Both sides store {"v":1,"tag":"..."}, but the game may wrap the value, so it is pulled out by name and a bare tag is still accepted.
        private static string ExtractTag(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;

            string tag = ExtractString(raw, "\"tag\":\"", "\"");
            if (!string.IsNullOrEmpty(tag)) return tag;

            // Escaped once by the game's own serializer: {\"tag\":\"...\"}
            tag = ExtractString(raw, "\\\"tag\\\":\\\"", "\\\"");
            if (!string.IsNullOrEmpty(tag)) return tag;

            string trimmed = raw.Trim().Trim('"');
            return IsPlainTag(trimmed) ? trimmed : null;
        }

        // A tag is the "N" form of a Guid - 32 hex characters, nothing else - so anything
        // else that happens to come back from the slot is not mistaken for one.
        private static bool IsPlainTag(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length != 32) return false;
            foreach (char character in text)
            {
                bool hex = (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f') || (character >= 'A' && character <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        // The slot carries a couple of names depending on how it was created; any matching is enough, and a slot naming itself nothing is accepted.
        private static bool SlotBelongsToSave(SlotData slot, string saveName)
        {
            string internalName = null;
            string fileName = null;

            try { internalName = slot.m_InternalName; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] slot.m_InternalName failed", exception); }
            try { fileName = slot.m_Filename; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] slot.m_Filename failed", exception); }

            if (string.IsNullOrEmpty(internalName) && string.IsNullOrEmpty(fileName)) return true;

            return internalName == saveName || fileName == saveName;
        }

        private static string DescribeSlot(SlotData slot)
        {
            try { return string.IsNullOrEmpty(slot.m_InternalName) ? slot.m_Filename : slot.m_InternalName; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] DescribeSlot failed", exception); return "?"; }
        }

        private static string NewSaveTag()
        {
            return System.Guid.NewGuid().ToString("N");
        }

        private static string Shorten(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "(none)";
            return tag.Length <= 8 ? tag : tag.Substring(0, 8);
        }

        private static bool HasAnyModDataFor(string saveName)
        {
            // The identity entry and the import marker do not count as history.
            foreach (string entryName in SaveStore.ListEntries())
                if (entryName != SaveIdentityEntry && entryName != LegacyDataImportedEntry) return true;
            return false;
        }

        // Runs after EnsureSaveIdentity, which quarantines an identity entry of another game.
        private static bool HasOwnSaveIdentityFile()
        {
            return SaveStore.Exists(SaveIdentityEntry);
        }

        private static float GetHoursPlayedSafe()
        {
            try
            {
                var timeOfDay = GameManager.GetTimeOfDayComponent();
                return timeOfDay != null ? timeOfDay.GetHoursPlayedNotPaused() : 0f;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-IDENTITY] GetHoursPlayedSafe failed", exception); return 0f; }
        }
    }
}
