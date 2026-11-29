using System.Collections.Generic;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // TLD 2.58 removed ObjectGuid.m_Guid. The mod used it as its own id slot (empty in scenes),
        // so the value now lives here, keyed by the component's instance id.
        private static readonly Dictionary<int, ModGuidEntry> s_ModGuids = new Dictionary<int, ModGuidEntry>();

        private struct ModGuidEntry
        {
            internal Il2Cpp.ObjectGuid Owner;
            internal string Guid;
        }

        // What ObjectGuid.m_Guid held on 2.55: "" until the mod set it.
        internal static string ModGuid(Il2Cpp.ObjectGuid objectGuid)
        {
            if (objectGuid == null) return "";
            ModGuidEntry entry;
            return s_ModGuids.TryGetValue(objectGuid.GetInstanceID(), out entry) ? entry.Guid : "";
        }

        internal static void SetModGuid(Il2Cpp.ObjectGuid objectGuid, string guid)
        {
            if (objectGuid == null) return;
            if (string.IsNullOrEmpty(guid)) s_ModGuids.Remove(objectGuid.GetInstanceID());
            else s_ModGuids[objectGuid.GetInstanceID()] = new ModGuidEntry { Owner = objectGuid, Guid = guid };
        }

        // How many objects still in the game hold each of the asked ids. Only an object listed here can hold one.
        private static Dictionary<string, int> CountModGuidHolders(HashSet<string> guids)
        {
            var counts = new Dictionary<string, int>(guids.Count);
            foreach (ModGuidEntry entry in s_ModGuids.Values)
            {
                if (!guids.Contains(entry.Guid) || entry.Owner == null) continue;
                int count;
                counts.TryGetValue(entry.Guid, out count);
                counts[entry.Guid] = count + 1;
            }
            return counts;
        }
    }
}
