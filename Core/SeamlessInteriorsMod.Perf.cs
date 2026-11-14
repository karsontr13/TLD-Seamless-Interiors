using System.Collections.Generic;
using UnityEngine;

// The measurement lives on the mod class; the helpers here are top level.
using Probe = SeamlessInteriors.SeamlessInteriorsMod.PerfProbe;

namespace SeamlessInteriors
{
    // ─────────────────────────────────────────────────────────────────────────
    // PERFORMANCE INFRASTRUCTURE
    //
    // The mod manages 15+ cloned interiors at once. In an earlier version each
    // instance scanned the ENTIRE scene independently while doing its own work:
    // FindObjectsOfType 15 times, the GameObject list 15 times, and raycasts sorted
    // through LINQ, allocating fresh arrays every frame.
    //
    // The helpers here reduce those repetitions to one pass:
    //   SceneScan        — shared FindObjectsOfType results (scope based)
    //   SceneObjectIndex — name -> GameObject index (for the shell lookup)
    //   PlayerRefs       — "is this transform the player's" without strings
    //   ModPaths         — computes the save folder path once
    //   JsonWriteCache   — skips rewriting JSON files whose content did not change
    //   RayScan          — LINQ-free, allocation-free raycast scanner
    // ─────────────────────────────────────────────────────────────────────────

    internal static class SceneScan
    {
        private static int s_BatchDepth;
        private static bool s_LoadPhase;

        private static Il2Cpp.GearItem[] s_Gear;
        private static Il2CppTLD.Placement.Placeable[] s_Placeables;
        private static Il2Cpp.ObjectGuid[] s_Guids;
        private static Il2Cpp.Container[] s_Containers;

        private static Renderer[] s_Renderers;

        // Set for one exit pass: the loose objects a physics query found around the building
        // stand in for the whole scene (see QuickExitSearch).
        private static Il2Cpp.GearItem[] s_LocalGear;
        private static Il2CppTLD.Placement.Placeable[] s_LocalPlaceables;

        public static void SetLocal(Il2Cpp.GearItem[] gear, Il2CppTLD.Placement.Placeable[] placeables)
        {
            s_LocalGear = gear;
            s_LocalPlaceables = placeables;
        }

        /// <summary>Starts a mutation-free read block (e.g. the save flow).</summary>
        public static void Begin()
        {
            s_BatchDepth++;
        }

        public static void End()
        {
            if (s_BatchDepth > 0) s_BatchDepth--;
            if (s_BatchDepth == 0) InvalidateVolatile();
        }

        public static void SetLoadPhase(bool active)
        {
            if (s_LoadPhase == active) return;
            s_LoadPhase = active;

            // Drop the stale snapshot both when the window opens and when it closes.
            s_Renderers = null;

            // The name index is only needed during loading and holds tens of thousands
            // of entries; give the memory back once the window closes.
            if (!active) SceneObjectIndex.Invalidate();
        }

        public static bool InLoadPhase { get { return s_LoadPhase; } }

        public static void InvalidateVolatile()
        {
            s_Gear = null;
            s_Placeables = null;
            s_Guids = null;
            s_Containers = null;
        }

        public static void InvalidateAll()
        {
            SetLocal(null, null);
            InvalidateVolatile();
            s_Renderers = null;
            s_BatchDepth = 0;
            s_LoadPhase = false;
            SceneObjectIndex.Invalidate();
        }

        // The four scans below share a single shape: reuse the cached array inside a
        // batch scope, otherwise scan fresh.
        public static Il2Cpp.GearItem[] GearAll()
        {
            if (s_LocalGear != null) return s_LocalGear;
            if (s_BatchDepth > 0 && s_Gear != null) return s_Gear;
            long perf = Probe.Begin();
            var gearItems = UnityEngine.Object.FindObjectsOfType<Il2Cpp.GearItem>(true);
            Probe.Scanned(Probe.Scan.SceneGear, gearItems.Length, perf);
            if (s_BatchDepth > 0) s_Gear = gearItems;
            return gearItems;
        }

        public static Il2CppTLD.Placement.Placeable[] PlaceablesAll()
        {
            if (s_LocalPlaceables != null) return s_LocalPlaceables;
            if (s_BatchDepth > 0 && s_Placeables != null) return s_Placeables;
            long perf = Probe.Begin();
            var placeables = UnityEngine.Object.FindObjectsOfType<Il2CppTLD.Placement.Placeable>(true);
            Probe.Scanned(Probe.Scan.ScenePlaceables, placeables.Length, perf);
            if (s_BatchDepth > 0) s_Placeables = placeables;
            return placeables;
        }

        public static Il2Cpp.ObjectGuid[] GuidsAll()
        {
            if (s_BatchDepth > 0 && s_Guids != null) return s_Guids;
            long perf = Probe.Begin();
            var objectGuids = UnityEngine.Object.FindObjectsOfType<Il2Cpp.ObjectGuid>(true);
            Probe.Scanned(Probe.Scan.SceneGuids, objectGuids.Length, perf);
            if (s_BatchDepth > 0) s_Guids = objectGuids;
            return objectGuids;
        }

        public static Il2Cpp.Container[] ContainersAll()
        {
            if (s_BatchDepth > 0 && s_Containers != null) return s_Containers;
            long perf = Probe.Begin();
            var containers = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Container>(true);
            Probe.Scanned(Probe.Scan.SceneContainers, containers.Length, perf);
            if (s_BatchDepth > 0) s_Containers = containers;
            return containers;
        }

        /// <summary>Active Renderers (also shared during the load window).</summary>
        public static Renderer[] RenderersActive()
        {
            bool shared = s_LoadPhase || s_BatchDepth > 0;
            if (shared && s_Renderers != null) return s_Renderers;

            long perf = Probe.Begin();
            var renderers = UnityEngine.Object.FindObjectsOfType<Renderer>();
            Probe.Scanned(Probe.Scan.SceneRenderers, renderers.Length, perf);
            if (shared) s_Renderers = renderers;
            return renderers;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // WHAT IS INSIDE ONE BUILDING
    //
    // Every "walk this clone's contents" in the mod goes through here instead of
    // calling GetComponentsInChildren at the call site. Two reasons:
    //
    //   1. MEASUREMENT. These walks are what scales with how full a base is - a
    //      thousand-day base is thousands of objects, and the same walk is done by
    //      the watchdog, the door, the save and the stray sweep. One funnel makes
    //      the report say which of them is spending the time.
    //
    //   2. ONE PLACE TO FIX. Caching the result per building is the actual
    //      optimisation; it can only be done once every caller reads from the same
    //      function. Today these are straight pass-throughs.
    //
    // The shape is deliberately the array GetComponentsInChildren returns, so no
    // call site has to change when the body behind it does.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class InteriorScan
    {
        public static Il2Cpp.GearItem[] Gear(GameObject master)
        {
            if (master == null) return s_NoGear;

            long perf = Probe.Begin();
            var gearItems = master.GetComponentsInChildren<Il2Cpp.GearItem>(true);
            Probe.Scanned(Probe.Scan.CloneGear, gearItems.Length, perf);
            return gearItems;
        }

        public static Il2CppTLD.Placement.Placeable[] Placeables(GameObject master)
        {
            if (master == null) return s_NoPlaceables;

            long perf = Probe.Begin();
            var placeables = master.GetComponentsInChildren<Il2CppTLD.Placement.Placeable>(true);
            Probe.Scanned(Probe.Scan.ClonePlaceables, placeables.Length, perf);
            return placeables;
        }

        /// <summary>Renderers under one object - a whole clone, or a single item.</summary>
        public static Renderer[] Renderers(GameObject root)
        {
            if (root == null) return s_NoRenderers;

            long perf = Probe.Begin();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            Probe.Scanned(Probe.Scan.CloneRenderers, renderers.Length, perf);
            return renderers;
        }

        /// <summary>Colliders under one object. Called per ITEM, so the call count matters as much as the time.</summary>
        public static Collider[] Colliders(GameObject gameObject)
        {
            if (gameObject == null) return s_NoColliders;

            long perf = Probe.Begin();
            var colliders = gameObject.GetComponentsInChildren<Collider>(true);
            Probe.Scanned(Probe.Scan.CloneColliders, colliders.Length, perf);
            return colliders;
        }

        /// <summary>Anything else a building is asked for: fires, cooking pots, junk tags, lighting managers.</summary>
        public static T[] Components<T>(GameObject root) where T : Component
        {
            if (root == null) return new T[0];

            long perf = Probe.Begin();
            T[] components = root.GetComponentsInChildren<T>(true);
            Probe.Scanned(Probe.Scan.CloneComponents, components != null ? components.Length : 0, perf);
            return components ?? new T[0];
        }

        private static readonly Il2Cpp.GearItem[] s_NoGear = new Il2Cpp.GearItem[0];
        private static readonly Il2CppTLD.Placement.Placeable[] s_NoPlaceables = new Il2CppTLD.Placement.Placeable[0];
        private static readonly Renderer[] s_NoRenderers = new Renderer[0];
        private static readonly Collider[] s_NoColliders = new Collider[0];
    }

    internal static class SceneObjectIndex
    {
        private static Dictionary<string, List<GameObject>> s_ByName;

        public static void Invalidate()
        {
            s_ByName = null;
        }

        private static Dictionary<string, List<GameObject>> Index()
        {
            if (s_ByName != null) return s_ByName;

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

    internal static class PlayerRefs
    {
        public const string PLAYER_ROOT_NAME = "CHARACTER_FPSPlayer";

        private static int s_PlayerRootId;
        private static float s_ResolvedAt = -999f;

        // Resolve interval. THE THROTTLE APPLIES IN BOTH CASES: without it, while there
        // is no player yet (id == 0) this method would make an interop call to
        // GameManager on every invocation - and it is called from loops over thousands
        // of objects. During that window the name test is used; the result is still correct.
        private const float RESOLVE_INTERVAL = 1f;

        public static void Reset()
        {
            s_PlayerRootId = 0;
            s_ResolvedAt = -999f;
        }

        private static void Resolve()
        {
            if (Time.time - s_ResolvedAt < RESOLVE_INTERVAL) return;
            s_ResolvedAt = Time.time;

            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (playerTransform == null) { s_PlayerRootId = 0; return; }

            Transform root = playerTransform.root;
            s_PlayerRootId = (root != null) ? root.GetInstanceID() : 0;
        }

        public static bool IsPlayerRoot(Transform root)
        {
            if (root == null) return false;

            Resolve();
            if (s_PlayerRootId != 0)
                return root.GetInstanceID() == s_PlayerRootId;

            // Cache could not be built (no player yet) - fall back to the name test.
            return root.name.IndexOf(PLAYER_ROOT_NAME, System.StringComparison.Ordinal) >= 0;
        }

        public static bool IsUnderPlayer(Transform transform)
        {
            if (transform == null) return false;
            return IsPlayerRoot(transform.root);
        }
    }

    internal static class ModPaths
    {
        private static string s_DataDirectory;

        public static string DataDirectory()
        {
            if (s_DataDirectory != null) return s_DataDirectory;

            string baseDirectory = System.IO.Path.GetDirectoryName(
                System.Reflection.Assembly.GetExecutingAssembly().Location);
            string direction = System.IO.Path.Combine(baseDirectory, "SeamlessInteriorsData");

            if (!System.IO.Directory.Exists(direction))
                System.IO.Directory.CreateDirectory(direction);

            s_DataDirectory = direction;
            return direction;
        }
    }


    // ─────────────────────────────────────────────────────────────────────────
    // FRAME TIME BUDGET
    //
    // Spreading work with a fixed "N items per frame" count only works when every
    // item costs the same. Restoring a building's contents is the opposite: one
    // GearItem might come out of a warm Addressables cache in under a millisecond
    // while the next one triggers a cold load and costs a hundred. A count of 15
    // measured 350 ms per frame on a real save - technically spread, and still a
    // freeze.
    //
    // Asking "have I used up my slice of this frame yet" instead makes the cost of
    // the individual item irrelevant. The first call in a new frame always answers
    // no, so at least one item is always processed and a loop can never stall.
    // ─────────────────────────────────────────────────────────────────────────
    internal static class FrameBudget
    {
        // Milliseconds of a frame the mod may spend on background restore work.
        //
        // Deliberately small. This is a floor, not a ceiling: the check can only be made
        // BETWEEN items, so one expensive item always overshoots it. Keeping the budget
        // well under a frame leaves room for that overshoot to still land inside one.
        public const float DEFAULT_MILLISECONDS = 2.5f;

        private static int s_Frame = -1;
        private static float s_StartedAt;

        public static bool Exceeded(float budgetMilliseconds = DEFAULT_MILLISECONDS)
        {
            int frame = Time.frameCount;
            if (frame != s_Frame)
            {
                s_Frame = frame;
                s_StartedAt = Time.realtimeSinceStartup;
                return false;
            }

            return (Time.realtimeSinceStartup - s_StartedAt) * 1000f >= budgetMilliseconds;
        }

        // Forget the current frame, so the next Exceeded() call starts a fresh slice.
        // Used right after a yield, where a new frame is guaranteed anyway.
        public static void Reset()
        {
            s_Frame = -1;
        }
    }

    internal static class RayScan
    {
        private const int INITIAL_CAPACITY = 64;
        private const int MAXIMUM_CAPACITY = 1024;

        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> s_Buffer;
        private static bool[] s_Consumed = new bool[INITIAL_CAPACITY];
        private static int s_Count;

        private static void EnsureCapacity(int capacity)
        {
            if (s_Buffer != null && s_Buffer.Length >= capacity) return;

            s_Buffer = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(capacity);
            if (s_Consumed.Length < capacity) s_Consumed = new bool[capacity];
        }

        public static int Cast(Vector3 origin, Vector3 direction, float maximumDistance,
                               int layerMask, QueryTriggerInteraction triggerInteraction)
        {
            EnsureCapacity(INITIAL_CAPACITY);

            while (true)
            {
                int count = Physics.RaycastNonAlloc(origin, direction, s_Buffer, maximumDistance, layerMask, triggerInteraction);

                if (count < s_Buffer.Length || s_Buffer.Length >= MAXIMUM_CAPACITY)
                {
                    if (count > s_Buffer.Length) count = s_Buffer.Length;
                    s_Count = count;

                    for (int innerIndex = 0; innerIndex < count; innerIndex++) s_Consumed[innerIndex] = false;
                    return count;
                }

                EnsureCapacity(s_Buffer.Length * 2);
            }
        }

        public static RaycastHit Get(int index)
        {
            return s_Buffer[index];
        }

        public static int NextClosest()
        {
            int best = -1;
            float bestDistance = float.MaxValue;

            for (int index = 0; index < s_Count; index++)
            {
                if (s_Consumed[index]) continue;

                float distance = s_Buffer[index].distance;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = index;
                }
            }

            if (best >= 0) s_Consumed[best] = true;
            return best;
        }
    }
}
