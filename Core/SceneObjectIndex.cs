using System.Collections.Generic;
using UnityEngine;

// The measurement lives on the mod class.
using Probe = SeamlessInteriors.SeamlessInteriorsMod.PerfProbe;

namespace SeamlessInteriors
{
    internal static class SceneObjectIndex
    {
        private static Dictionary<string, List<GameObject>> s_ByName;

        public static void Invalidate()
        {
            s_ByName = null;
        }

        public static void BuildAhead()
        {
            Index();
        }

        private static Dictionary<string, List<GameObject>> Index()
        {
            if (s_ByName != null) return s_ByName;

            long buildStart = Probe.Begin();
            var map = new Dictionary<string, List<GameObject>>(4096);
            var all = UnityEngine.Object.FindObjectsOfType<GameObject>();

            for (int index = 0; index < all.Length; index++)
            {
                GameObject gameObject = all[index];
                if (gameObject == null) continue;

                string objectName = gameObject.name;
                List<GameObject> list;
                if (!map.TryGetValue(objectName, out list))
                {
                    list = new List<GameObject>(1);
                    map[objectName] = list;
                }
                list.Add(gameObject);
            }

            s_ByName = map;
            Probe.Step("scene-name-index", buildStart);
            return map;
        }

        public static void CollectByPrefix(string prefix, List<GameObject> results)
        {
            if (string.IsNullOrEmpty(prefix) || results == null) return;

            var map = Index();

            // Exact match first: the common case, a single dictionary lookup.
            List<GameObject> exact;
            if (map.TryGetValue(prefix, out exact))
            {
                for (int index = 0; index < exact.Count; index++)
                    if (exact[index] != null) results.Add(exact[index]);
            }

            // Then a prefix sweep for suffixes like "(Clone)" - over the UNIQUE names
            // only, not over every object.
            foreach (var pair in map)
            {
                if (pair.Key.Length <= prefix.Length) continue;   // exact match handled above
                if (!pair.Key.StartsWith(prefix)) continue;

                var list = pair.Value;
                for (int innerIndex = 0; innerIndex < list.Count; innerIndex++)
                    if (list[innerIndex] != null) results.Add(list[innerIndex]);
            }
        }

        public static void CollectByContainsBoth(string firstFragment, string secondFragment, List<GameObject> results)
        {
            if (string.IsNullOrEmpty(firstFragment) || results == null) return;

            var map = Index();
            foreach (var pair in map)
            {
                if (pair.Key.IndexOf(firstFragment, System.StringComparison.Ordinal) < 0) continue;
                if (!string.IsNullOrEmpty(secondFragment) && pair.Key.IndexOf(secondFragment, System.StringComparison.Ordinal) < 0) continue;

                var list = pair.Value;
                for (int innerIndex = 0; innerIndex < list.Count; innerIndex++)
                    if (list[innerIndex] != null) results.Add(list[innerIndex]);
            }
        }
    }
}
