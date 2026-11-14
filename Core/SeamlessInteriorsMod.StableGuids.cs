using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A template placeable whose guid was handed out at runtime (SC+ makes fire barrels decorations)
        // gets a new random guid every load; the save then no longer knows it and switches it off.
        // Such guids are replaced by one built from the building and the object's template spot.
        public const string StableGuidMarker = "#stable-guids-1";

        private static readonly HashSet<int> s_StableGuidChecked = new HashSet<int>();
        private static readonly HashSet<string> s_StableGuids = new HashSet<string>();

        // Run before anything is moved: at clone build and again at hydration, for late additions.
        public static int StabilizeRuntimeGuids(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return 0;

            Transform interiorTransform = instance.MasterInterior.transform;
            var used = new HashSet<string>();
            int changed = 0;

            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (!s_StableGuidChecked.Add(placeable.GetInstanceID())) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid) || IsSpawnedPlaceable(instance, placeable)) continue;

                var objectGuid = placeable.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null || !objectGuid.RuntimeRegistered || objectGuid.GetPDID() != placeable.m_Guid) continue;

                Vector3 localPosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
                string key = $"{instance.Config.ResolvedInstanceId}|{CleanGearName(placeable.gameObject.name)}|{localPosition.x:F2}|{localPosition.y:F2}|{localPosition.z:F2}";
                string guid = GuidFromKey(key);
                for (int suffix = 1; !used.Add(guid); suffix++) guid = GuidFromKey(key + "#" + suffix);

                string old = placeable.m_Guid;
                try { Il2CppTLD.PDID.PdidTable.RuntimeAddOrReplace(objectGuid, guid); }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[STABLE-GUID] {instance.Config.ResolvedInstanceId}: could not change the guid of '{placeable.gameObject.name}': {exception.Message}");
                    continue;
                }
                placeable.m_Guid = guid;
                s_StableGuids.Add(guid);
                changed++;

                if (s_DebugBounds)
                    ModLogger.Info($"[STABLE-GUID] {instance.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' {old} -> {guid}");
            }

            if (changed > 0)
                ModLogger.Info($"[STABLE-GUID] {instance.Config.ResolvedInstanceId}: {changed} guids handed out at runtime were replaced with stable ones.");
            return changed;
        }

        public static bool HasStableGuid(Il2CppTLD.Placement.Placeable placeable)
        {
            return placeable != null && !string.IsNullOrEmpty(placeable.m_Guid) && s_StableGuids.Contains(placeable.m_Guid);
        }

        private static string GuidFromKey(string key)
        {
            using (var hashAlgorithm = System.Security.Cryptography.MD5.Create())
                return new System.Guid(hashAlgorithm.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).ToString();
        }
    }
}
