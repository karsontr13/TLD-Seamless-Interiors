using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SeamlessInteriors
{
    // ─────────────────────────────────────────────────────────────────────
    // REINSTALLING AFTER "PREPARE THE SAVE FOR UNINSTALL"
    //
    // After the export the player may play on without the mod; the base game then keeps the
    // buildings in its own interior records while SI's files stay as they were at the export.
    // Read back unchanged, those files would hide everything done meanwhile and bring back
    // items the player has since carried away.
    //
    // So SI notes the slot's timestamp at each of its own disk saves. A save that was written
    // since without SI has another timestamp: then every exported building's files are put
    // aside (never deleted) and the building is imported again from the base game's record,
    // through the pre-mod import (LegacyImport.cs), when it is next filled.
    //
    // Checked when the slot is restored, before any scene loads, so Safehouse Customization+
    // finds its records back under the region when it reads them.
    // ─────────────────────────────────────────────────────────────────────
    public partial class SeamlessInteriorsMod
    {
        // Per save: "seen|<slot ticks at SI's last disk save>", "X|<id>|<key>" exported,
        // "R|<id>|<key>" to import again from the base game's record.
        // Kept as a file, not in ModData: it is written after the game's disk save, too late for ModData.
        private const string VanillaStateFileSuffix = "_vanilla_state.txt";

        private static string GetVanillaStatePath(string saveName)
        {
            return Path.Combine(ModPaths.DataDirectory(), saveName + VanillaStateFileSuffix);
        }

        private class VanillaState
        {
            public long Seen;
            public readonly Dictionary<string, string> Exported = new Dictionary<string, string>();
            public readonly Dictionary<string, string> Reimport = new Dictionary<string, string>();
        }

        private static VanillaState ReadVanillaState(string saveName)
        {
            string path = GetVanillaStatePath(saveName);
            if (!File.Exists(path)) return null;
            var vanillaState = new VanillaState();
            foreach (string raw in File.ReadAllLines(path))
            {
                string[] fields = raw.Split('|');
                if (fields[0] == "seen" && fields.Length > 1) long.TryParse(fields[1], out vanillaState.Seen);
                else if (fields[0] == "X" && fields.Length > 2) vanillaState.Exported[fields[1]] = fields[2];
                else if (fields[0] == "R" && fields.Length > 2) vanillaState.Reimport[fields[1]] = fields[2];
            }
            return vanillaState;
        }

        // Written straight to disk: it describes files that are already on disk.
        private static void WriteVanillaState(string saveName, VanillaState vanillaState)
        {
            var builder = new StringBuilder();
            builder.Append("seen|").Append(vanillaState.Seen).Append('\n');
            foreach (var pair in vanillaState.Exported) builder.Append("X|").Append(pair.Key).Append('|').Append(pair.Value).Append('\n');
            foreach (var pair in vanillaState.Reimport) builder.Append("R|").Append(pair.Key).Append('|').Append(pair.Value).Append('\n');
            try { File.WriteAllText(GetVanillaStatePath(saveName), builder.ToString()); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[UNINSTALL] State file not written: {exception.Message}");
            }
        }

        private static long SlotTicks(string saveName)
        {
            try { return SaveGameSlots.GetTimestampForSlot(saveName).Ticks; }
            catch { return 0; }
        }

        // Export: which buildings the base game now holds, and under which key.
        private static void RecordVanillaExport(string saveName, List<VanillaRoomFacts> exported)
        {
            var vanillaState = ReadVanillaState(saveName) ?? new VanillaState();
            vanillaState.Exported.Clear();
            foreach (var vanillaRoomFacts in exported) vanillaState.Exported[vanillaRoomFacts.Id] = vanillaRoomFacts.ExportKey;
            WriteVanillaState(saveName, vanillaState);
        }

        // SI's own disk save (OnSaveCompleted): the slot as SI left it.
        public static void RecordSiDiskSave(string saveName)
        {
            if (string.IsNullOrEmpty(saveName)) return;
            var vanillaState = ReadVanillaState(saveName);
            if (vanillaState == null) return;
            long ticks = SlotTicks(saveName);
            if (ticks == 0 || ticks == vanillaState.Seen) return;
            vanillaState.Seen = ticks;
            WriteVanillaState(saveName, vanillaState);
        }

        // RestoreGame: was this save written without SI since the export?
        public static void CheckPlayedWithoutSi(string saveName)
        {
            if (string.IsNullOrEmpty(saveName)) return;
            var vanillaState = ReadVanillaState(saveName);
            if (vanillaState == null || vanillaState.Exported.Count == 0 || vanillaState.Seen == 0) return;
            long ticks = SlotTicks(saveName);
            if (ticks == 0 || ticks == vanillaState.Seen) return;

            ModLogger.Info($"[UNINSTALL] '{saveName}' was played without the mod since its export: {vanillaState.Exported.Count} buildings will be read back from the game's records.");

            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var returned = new List<KeyValuePair<string, string>>();
            foreach (var pair in vanillaState.Exported)
            {
                SetAsideSiFiles(saveName, pair.Key, stamp);
                vanillaState.Reimport[pair.Key] = pair.Value;
                returned.Add(pair);
            }
            vanillaState.Exported.Clear();
            vanillaState.Seen = ticks;
            WriteVanillaState(saveName, vanillaState);

            // Objects moved with Safehouse Customization+ go back under the region, where SI keeps them.
            ModExceptions.ReturnSafehouseCustomizationPlus(saveName, returned);
        }

        // The building's content entries and import marker, set aside so the next fill imports it again.
        private static readonly string[] s_ReturnSuffixes =
        {
            "_inactive_scene_gear.json", "_containers.json", "_placeables.json", "_spawn_placeables.json",
            "_interactive_v2.json", "_junk.json", "_legacy.json", "_legacy_backup.json"
        };

        // Buildings waiting to be set aside until ModData has loaded the save.
        private static readonly List<string> s_PendingSetAsideIds = new List<string>();
        private static string s_PendingSetAsideSave;
        private static string s_PendingSetAsideStamp;

        private static void SetAsideSiFiles(string saveName, string id, string stamp)
        {
            // Old files not yet imported into ModData are renamed, so they are never imported.
            foreach (string suffix in s_ReturnSuffixes)
            {
                string filePath = GetExportFilePath(saveName, id, suffix);
                try
                {
                    if (File.Exists(filePath)) File.Move(filePath, filePath + ".before_reinstall_" + stamp);
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[UNINSTALL] {id}: file not set aside ({Path.GetFileName(filePath)}) - {exception.Message}");
                }
            }

            if (SaveStore.Prepare()) SetAsideEntries(saveName, id, stamp);
            else
            {
                s_PendingSetAsideSave = saveName;
                s_PendingSetAsideStamp = stamp;
                s_PendingSetAsideIds.Add(id);
                ModLogger.Info($"[UNINSTALL] {id}: ModData is not loaded yet; its entries are set aside once it is.");
            }
        }

        // Called when ModData has loaded a save.
        private static void ApplyPendingSetAside(string saveName)
        {
            if (s_PendingSetAsideIds.Count == 0) return;
            if (saveName == s_PendingSetAsideSave)
                foreach (string id in s_PendingSetAsideIds) SetAsideEntries(saveName, id, s_PendingSetAsideStamp);
            s_PendingSetAsideIds.Clear();
        }

        // Each entry is copied to a file beside the data and cleared in ModData.
        private static void SetAsideEntries(string saveName, string id, string stamp)
        {
            foreach (string suffix in s_ReturnSuffixes)
            {
                string entryName = id + suffix;
                string text = SaveStore.Read(entryName);
                if (text == null) continue;
                try
                {
                    File.WriteAllText(GetExportFilePath(saveName, id, suffix) + ".before_reinstall_" + stamp, text);
                    SaveStore.Delete(entryName);
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[UNINSTALL] {id}: entry not set aside ({entryName}) - {exception.Message}");
                }
            }
        }

        // ProbeLegacySave: the base game's record for a building played without SI.
        public static bool TryTakeReimportKey(SeamlessInteriorInstance instance, out string key)
        {
            key = null;
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return false;
            var vanillaState = ReadVanillaState(saveName);
            return vanillaState != null && vanillaState.Reimport.TryGetValue(instance.Config.ResolvedInstanceId, out key) && !string.IsNullOrEmpty(key);
        }
    }
}
