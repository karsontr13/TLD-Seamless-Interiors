using System.Collections.Generic;

namespace SeamlessInteriors
{
    internal static class FireFiles
    {
        // Each building's fires are kept in its own file, in the game's own record format, so a building
        // that is not built in a session keeps its fires; the game's save only holds the fires that exist.

        private const string FIRE_FILE_SUFFIX = "_fires.json";

        private static string GetFireEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, FIRE_FILE_SUFFIX);
        }

        public static void SaveAllFireStates()
        {
            int written = 0;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (SaveFireState(instance)) written++;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[FIRE-FILE] Fire states written for {written} buildings.");
        }

        // Written only once the clone's fires carry the saved state, so a save made during a load cannot record them unlit.
        private static bool SaveFireState(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null || !instance.RunCompleted || !instance.FiresRestored) return false;

            string entryName = GetFireEntryName(instance);
            var records = new List<string>();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
            {
                if (fire == null || fire.gameObject == null) continue;
                string key = RoomFireSave.GetFireKey(fire);
                if (string.IsNullOrEmpty(key)) continue;

                // Fire.Serialize reads m_HeatSource unchecked, and only Awake sets it (PrepareFiresForSave).
                if (fire.m_HeatSource == null) fire.m_HeatSource = fire.GetComponent<Il2Cpp.HeatSource>();
                if (fire.m_HeatSource == null) continue;

                string payload;
                try { payload = fire.Serialize(); }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[FIRE-FILE] {instance.Config.ResolvedInstanceId}: '{fire.gameObject.name}' could not be saved", exception);
                    continue;
                }
                if (string.IsNullOrEmpty(payload)) continue;

                records.Add("{" + RoomFireSave.FIRE_REC_PAYLOAD + SaveText.EscapeJson(payload) + RoomFireSave.FIRE_REC_GUID + key + "\"}");
            }

            return ModServices.Saves.Write(entryName, "[\n" + string.Join(",\n", records) + "\n]");
        }

        private const string REGION_FIRE_FALLBACK_SUFFIX = "_fires_fallback.json";

        // The game's fire records as first seen in this save, kept per region: a building never built since has no fire
        // file of its own, and the game's later saves hold only the fires of built buildings.
        internal static void KeepRegionFireFallback(string region, string blob)
        {
            if (string.IsNullOrEmpty(region) || string.IsNullOrEmpty(blob)) return;
            string entryName = region + REGION_FIRE_FALLBACK_SUFFIX;
            if (ModServices.Saves.Exists(entryName)) return;
            if (ModServices.Saves.Write(entryName, blob))
                ModLogger.Info($"[FIRE-FILE] {region}: the game's fire records were kept for the buildings that have no fire file yet.");
        }

        internal static Dictionary<string, string> ReadRegionFireFallback(string region)
        {
            if (string.IsNullOrEmpty(region)) return null;
            string entryName = region + REGION_FIRE_FALLBACK_SUFFIX;
            string text = ModServices.Saves.Read(entryName);
            if (text == null) return null;

            try { return RoomFireSave.ParseBurningFireRecords(text); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[FIRE-FILE] {region}: the kept fire records could not be read, the game's save is used instead", exception);
                SaveData.KeepUnreadableEntry(entryName);
                return null;
            }
        }

        // The building's own fire records, or null when it has no file yet (a save made before this file existed).
        internal static Dictionary<string, string> ReadBurningFireRecords(SeamlessInteriorInstance instance)
        {
            string text = ModServices.Saves.Read(GetFireEntryName(instance));
            if (text == null) return null;

            try { return RoomFireSave.ParseBurningFireRecords(text); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[FIRE-FILE] {instance.Config.ResolvedInstanceId}: the fire file could not be read, the game's save is used instead", exception);
                SaveData.KeepUnreadableEntry(GetFireEntryName(instance));
                return null;
            }
        }
    }
}
