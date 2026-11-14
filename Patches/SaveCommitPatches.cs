using Il2Cpp;

namespace SeamlessInteriors
{
    // The game's save reached the disk: note the slot's timestamp for VanillaReturn.cs.
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.OnSaveCompleted))]
    public class RecordDiskSavePatch
    {
        public static void Postfix(string name)
        {
            try
            {
                if (!string.IsNullOrEmpty(name) && name == SaveGameSystem.m_CurrentSaveName)
                    SeamlessInteriorsMod.RecordSiDiskSave(name);
            }
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-COMMIT] Recording the disk save failed: {exception.Message}"); }
        }
    }

    // A save restored: was it played without the mod since its uninstall export?
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.RestoreGame))]
    public class CheckPlayedWithoutModPatch
    {
        public static void Prefix(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return;
                ModLogger.Info($"[SAVE-COMMIT] RestoreGame '{name}' (ModData ready: {SaveStore.Prepare()}).");
                SeamlessInteriorsMod.CheckPlayedWithoutSi(name);
            }
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-COMMIT] The played-without-mod check failed: {exception.Message}"); }
        }
    }
}
