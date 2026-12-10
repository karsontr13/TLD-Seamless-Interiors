using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The buildings the mod has set up this session, by instance id, and which building an object belongs to.
    internal static class InteriorRegistry
    {
        internal static readonly Dictionary<string, SeamlessInteriorInstance> ActiveInteriors = new Dictionary<string, SeamlessInteriorInstance>();

        // The building whose clone is this object's root, or null.
        internal static SeamlessInteriorInstance FindInstanceOwning(Transform transform)
        {
            if (transform == null) return null;

            Transform root = transform.root;
            if (root == null) return null;

            int rootId = root.gameObject.GetInstanceID();

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null) continue;

                GameObject master = instance.MasterInterior;
                if (master == null) continue;

                if (master.GetInstanceID() == rootId) return instance;
            }

            return null;
        }

        // True when the object sits anywhere under a building's clone.
        internal static bool IsUnderAnyMasterInterior(Transform transform)
        {
            if (transform == null) return false;

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (transform.IsChildOf(instance.MasterInterior.transform)) return true;
            }
            return false;
        }
    }
}
