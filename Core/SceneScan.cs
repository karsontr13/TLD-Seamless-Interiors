using System.Collections.Generic;
using UnityEngine;

// The measurement lives on the mod class.
using Probe = SeamlessInteriors.SeamlessInteriorsMod.PerfProbe;

namespace SeamlessInteriors
{
    // One scan of the loaded scenes shared by every building, in place of a scan per building.
    internal static class SceneScan
    {
        private static int s_BatchDepth;
        private static bool s_LoadPhase;

        private static Il2Cpp.GearItem[] s_Gear;
        private static Il2CppTLD.Placement.Placeable[] s_Placeables;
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

        // The scans below share a single shape: reuse the cached array inside a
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
}
