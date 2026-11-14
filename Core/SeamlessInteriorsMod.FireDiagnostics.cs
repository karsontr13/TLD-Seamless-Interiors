using Il2Cpp;
using MelonLoader;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─────────────────────────────────────────────────────────────────────
        // FIRE DIAGNOSTICS - temporary, verbose-only
        //
        // WHY THIS EXISTS: "the stove in the camp office is out after a save/load" has
        // survived one fix already. The timing defect that fix addressed was real - the
        // restore used to consume the fire blob three frames into a ten second region
        // clone, so every building but the first got nothing - but the symptom outlived
        // it, and the log proved why the fix could not have been the whole story:
        //
        //   [FIRE-RESTORE] 6.00 sn beklendi, 0 klon ates objesi FireManager'a kaydedildi
        //
        // Zero. The clone fires register themselves when the clone is activated, so the
        // restore was already running with every fire present, against a full 17 KB blob,
        // and the fire still came back out.
        //
        // That leaves three possibilities, and no amount of reading the code from the
        // outside separates them:
        //   1. the fire is not in the blob    -> the SAVE side drops it;
        //   2. it is in the blob but Deserialize cannot match it to the clone's object;
        //   3. it is restored correctly and something afterwards puts it out.
        //
        // So this dumps the fire state on both sides of the restore, and the blob itself
        // to a file, which tells all three apart in a single run.
        //
        // All of it is behind s_DebugBounds (Verbose Logging / F7) and writes nothing the
        // mod reads back. It is meant to be deleted once the cause is known.
        // ─────────────────────────────────────────────────────────────────────

        public static void DumpFireState(string phase)
        {
            if (!s_DebugBounds) return;

            try
            {
                var builder = new StringBuilder();
                builder.Append($"[FIRE-DIAG:{phase}] ");

                int managerTotal = 0, managerDead = 0;
                try
                {
                    var all = RealFires();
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

                foreach (var instance in ActiveInteriors.Values)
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
                ModLogger.Warning($"[FIRE-DIAG:{phase}] Dump failed: {exception.Message}");
            }
        }

        private static string DescribeFire(SeamlessInteriorInstance instance, Il2Cpp.Fire fire)
        {
            string id = instance.Config.ResolvedInstanceId;
            string name = "?";
            string guid = "(none)";
            string burning = "?", life = "?", elapsed = "?", state = "?", registered = "?";
            string activeSelf = "?", parent = "?";

            try { name = fire.gameObject.name; } catch { }

            try
            {
                var objectGuid = fire.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) objectGuid = fire.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (!string.IsNullOrEmpty(ModGuid(objectGuid))) guid = ModGuid(objectGuid);
                else if (objectGuid != null && !string.IsNullOrEmpty(objectGuid.PDID)) guid = "PDID:" + objectGuid.PDID;
            }
            catch { }

            try { burning = fire.IsBurning().ToString(); } catch { }
            try { life = fire.GetRemainingLifeTimeSeconds().ToString("F1"); } catch { }
            try { elapsed = fire.m_ElapsedOnTODSeconds.ToString("F1"); } catch { }
            try { state = fire.m_FireState.ToString(); } catch { }
            try { registered = RealFires().Contains(fire).ToString(); } catch { }
            try { activeSelf = fire.gameObject.activeSelf.ToString(); } catch { }
            try { parent = fire.transform.parent != null ? fire.transform.parent.name : "ROOT"; } catch { }

            Vector3 position = Vector3.zero;
            try { position = fire.transform.position; } catch { }

            return $"{id} '{name}' parent={parent} pos=({position.x:F2},{position.y:F2},{position.z:F2}) " +
                   $"guid={guid} yaniyor={burning} kalanOmur={life}sn elapsed={elapsed} " +
                   $"state={state} registered={registered} active={activeSelf}";
        }

        // The blob itself, so the records can be read against the dump above: does a record
        // for this stove exist at all, and if it does, what guid / position does it carry?
        //
        // ONE FILE PER SIDE, OVERWRITTEN.
        //
        // The name used to carry the time of day, which meant a new file on every single
        // save and every single load - hundreds of them piling up in the data directory
        // over a playthrough, all but the last two of no use to anybody. The question this
        // answers ("what did the game write for the fire THIS time?") is only ever asked
        // of the most recent one, so the previous answer is simply replaced.
        public static void DumpFireBlob(string blob, string tag)
        {
            if (!s_DebugBounds) return;
            if (string.IsNullOrEmpty(blob)) return;

            try
            {
                string path = Path.Combine(ModPaths.DataDirectory(), FIRE_DUMP_PREFIX + tag + ".txt");

                File.WriteAllText(path, blob);
                ModLogger.Info($"[FIRE-DIAG] Fire data written to file ({blob.Length} characters): {path}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[FIRE-DIAG] Fire data could not be written: {exception.Message}");
            }
        }

        private const string FIRE_DUMP_PREFIX = "_ates_dokumu_";

        // The timestamped dumps written by earlier versions, swept once at startup so the
        // data directory cleans itself up instead of needing the player to do it by hand.
        // Only the old shape is touched: "_ates_dokumu_<tag>_<HHmmss>.txt" ends in a digit,
        // the two files written now ("..._kayit.txt", "..._yukleme.txt") never do.
        public static void CleanUpOldFireDumps()
        {
            int removed = 0;

            try
            {
                foreach (string path in Directory.GetFiles(ModPaths.DataDirectory(), FIRE_DUMP_PREFIX + "*.txt"))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!name.StartsWith(FIRE_DUMP_PREFIX, System.StringComparison.OrdinalIgnoreCase)) continue;
                    if (!char.IsDigit(name[name.Length - 1])) continue;

                    try { File.Delete(path); removed++; }
                    catch (System.Exception exception)
                    {
                        ModLogger.Warning($"[FIRE-DIAG] Old dump '{Path.GetFileName(path)}' could not be deleted: {exception.Message}");
                    }
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[FIRE-DIAG] Old dumps could not be cleaned up: {exception.Message}");
                return;
            }

            if (removed > 0)
                ModLogger.Info($"[FIRE-DIAG] {removed} old fire dumps cleaned up.");
        }
    }
}
