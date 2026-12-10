using Il2Cpp;
using MelonLoader;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class FireDiagnostics
    {
        // Fire diagnostics (temporary, verbose only): dumps the fire state on both sides of the restore and the blob to a file; writes nothing the mod reads back.

        public static void DumpFireState(string phase)
        {
            if (!ModLogger.IsVerbose) return;

            try
            {
                var builder = new StringBuilder();
                builder.Append($"[FIRE-DIAG:{phase}] ");

                int managerTotal = 0, managerDead = 0;
                try
                {
                    var all = VanillaView.RealFires();
                    if (all != null)
                    {
                        managerTotal = all.Count;
                        for (int index = 0; index < all.Count; index++)
                            if (all[index] == null) managerDead++;
                    }
                }
                catch (System.Exception exception) { builder.Append($"(m_Fires could not be read: {exception.Message}) "); }

                builder.Append($"FireManager.m_Fires={managerTotal} (dead={managerDead})");
                ModLogger.Info(builder.ToString());

                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance == null || instance.MasterInterior == null) continue;

                    var fires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true);
                    foreach (var fire in fires)
                    {
                        if (fire == null || fire.gameObject == null) continue;
                        ModLogger.Info($"[FIRE-DIAG:{phase}]   {DescribeFire(instance, fire)}");
                    }
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[FIRE-DIAG:{phase}] Dump failed", exception);
            }
        }

        private static string DescribeFire(SeamlessInteriorInstance instance, Il2Cpp.Fire fire)
        {
            string instanceId = instance.Config.ResolvedInstanceId;
            string name = "?";
            string guid = "(none)";
            string burning = "?", life = "?", elapsed = "?", state = "?", registered = "?";
            string activeSelf = "?", parent = "?";

            try { name = fire.gameObject.name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.gameObject.name failed", exception); }

            try
            {
                var objectGuid = fire.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) objectGuid = fire.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (!string.IsNullOrEmpty(ModServices.ModGuidRegistry.ModGuid(objectGuid))) guid = ModServices.ModGuidRegistry.ModGuid(objectGuid);
                else if (objectGuid != null && !string.IsNullOrEmpty(objectGuid.PDID)) guid = "PDID:" + objectGuid.PDID;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] Reading the fire's guid failed", exception); }

            try { burning = fire.IsBurning().ToString(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.IsBurning failed", exception); }
            try { life = fire.GetRemainingLifeTimeSeconds().ToString("F1"); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.GetRemainingLifeTimeSeconds failed", exception); }
            try { elapsed = fire.m_ElapsedOnTODSeconds.ToString("F1"); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.m_ElapsedOnTODSeconds.ToString failed", exception); }
            try { state = fire.m_FireState.ToString(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.m_FireState.ToString failed", exception); }
            try { registered = VanillaView.RealFires().Contains(fire).ToString(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] RealFires failed", exception); }
            try { activeSelf = fire.gameObject.activeSelf.ToString(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.gameObject.activeSelf.ToString failed", exception); }
            try { parent = fire.transform.parent != null ? fire.transform.parent.name : "ROOT"; } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.transform.parent failed", exception); }

            Vector3 position = Vector3.zero;
            try { position = fire.transform.position; } catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-DIAG] fire.transform.position failed", exception); }

            return $"{instanceId} '{name}' parent={parent} pos=({position.x:F2},{position.y:F2},{position.z:F2}) " +
                   $"guid={guid} burning={burning} remainingLifeSeconds={life} elapsed={elapsed} " +
                   $"state={state} registered={registered} active={activeSelf}";
        }

        // Writes the fire blob to one file per side, overwritten each time, so each record can be read against the dump.
        public static void DumpFireBlob(string blob, string tag)
        {
            if (!ModLogger.IsVerbose) return;
            if (string.IsNullOrEmpty(blob)) return;

            try
            {
                string path = Path.Combine(ModServices.ModPaths.DataDirectory(), FIRE_DUMP_PREFIX + tag + ".txt");

                File.WriteAllText(path, blob);
                ModLogger.Info($"[FIRE-DIAG] Fire data written to file ({blob.Length} characters): {path}");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-DIAG] Fire data could not be written", exception);
            }
        }

        private const string FIRE_DUMP_PREFIX = "_ates_dokumu_";

        // Sweeps the timestamped dumps of earlier versions once at startup; only the old file name shape is touched.
        public static void CleanUpOldFireDumps()
        {
            int removed = 0;

            try
            {
                foreach (string path in Directory.GetFiles(ModServices.ModPaths.DataDirectory(), FIRE_DUMP_PREFIX + "*.txt"))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!name.StartsWith(FIRE_DUMP_PREFIX, System.StringComparison.OrdinalIgnoreCase)) continue;
                    if (!char.IsDigit(name[name.Length - 1])) continue;

                    try { File.Delete(path); removed++; }
                    catch (System.Exception exception)
                    {
                        ModLogger.ErrorOnce($"[FIRE-DIAG] Old dump '{Path.GetFileName(path)}' could not be deleted", exception);
                    }
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-DIAG] Old dumps could not be cleaned up", exception);
                return;
            }

            if (removed > 0)
                ModLogger.Info($"[FIRE-DIAG] {removed} old fire dumps cleaned up.");
        }
    }
}
