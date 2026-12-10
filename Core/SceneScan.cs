using System.Collections.Generic;
using UnityEngine;

// The measurement lives on the mod class.
using Probe = SeamlessInteriors.PerfProbe;

namespace SeamlessInteriors
{
    // One scan of the loaded scenes shared by every building, in place of a scan per building.
    internal sealed class SceneScan
    {
        private readonly SceneObjectIndex sceneObjectIndex;

        internal SceneScan(SceneObjectIndex sceneObjectIndex)
        {
            this.sceneObjectIndex = sceneObjectIndex;
        }

        private int s_BatchDepth;
        private bool s_LoadPhase;

        private Il2Cpp.GearItem[] s_Gear;
        private Il2CppTLD.Placement.Placeable[] s_Placeables;
        private Il2Cpp.Container[] s_Containers;

        private Renderer[] s_Renderers;

        // Set for one exit pass: the loose objects a physics query found around the building
        // stand in for the whole scene (see QuickExitSearch).
        private Il2Cpp.GearItem[] s_LocalGear;
        private Il2CppTLD.Placement.Placeable[] s_LocalPlaceables;

        public void SetLocal(Il2Cpp.GearItem[] gear, Il2CppTLD.Placement.Placeable[] placeables)
        {
            s_LocalGear = gear;
            s_LocalPlaceables = placeables;
        }

        /// <summary>Starts a mutation-free read block (e.g. the save flow).</summary>
        public void Begin()
        {
            s_BatchDepth++;
        }

        public void End()
        {
            if (s_BatchDepth > 0) s_BatchDepth--;
            if (s_BatchDepth == 0) InvalidateVolatile();
        }

        public void SetLoadPhase(bool active)
        {
            if (s_LoadPhase == active) return;
            s_LoadPhase = active;

            // Drop the stale snapshot both when the window opens and when it closes.
            s_Renderers = null;

            // The name index is only needed during loading and holds tens of thousands
            // of entries; give the memory back once the window closes.
            if (!active) sceneObjectIndex.Invalidate();
        }

        public bool InLoadPhase { get { return s_LoadPhase; } }

        public void InvalidateVolatile()
        {
            s_Gear = null;
            s_Placeables = null;
            s_Containers = null;
        }

        public void InvalidateAll()
        {
            SetLocal(null, null);
            InvalidateVolatile();
            s_Renderers = null;
            s_BatchDepth = 0;
            s_LoadPhase = false;
            sceneObjectIndex.Invalidate();
        }

        // The scans below share a single shape: reuse the cached array inside a
        // batch scope, otherwise scan fresh.
        public Il2Cpp.GearItem[] GearAll()
        {
            if (s_LocalGear != null) return s_LocalGear;
            if (s_BatchDepth > 0 && s_Gear != null) return s_Gear;
            long perf = Probe.Begin();
            var gearItems = UnityEngine.Object.FindObjectsOfType<Il2Cpp.GearItem>(true);
            Probe.Scanned(PerfScan.SceneGear, gearItems.Length, perf);
            if (s_BatchDepth > 0) s_Gear = gearItems;
            return gearItems;
        }

        public Il2CppTLD.Placement.Placeable[] PlaceablesAll()
        {
            if (s_LocalPlaceables != null) return s_LocalPlaceables;
            if (s_BatchDepth > 0 && s_Placeables != null) return s_Placeables;
            long perf = Probe.Begin();
            var placeables = UnityEngine.Object.FindObjectsOfType<Il2CppTLD.Placement.Placeable>(true);
            Probe.Scanned(PerfScan.ScenePlaceables, placeables.Length, perf);
            if (s_BatchDepth > 0) s_Placeables = placeables;
            return placeables;
        }

        public Il2Cpp.Container[] ContainersAll()
        {
            if (s_BatchDepth > 0 && s_Containers != null) return s_Containers;
            long perf = Probe.Begin();
            var containers = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Container>(true);
            Probe.Scanned(PerfScan.SceneContainers, containers.Length, perf);
            if (s_BatchDepth > 0) s_Containers = containers;
            return containers;
        }

        /// <summary>Active Renderers (also shared during the load window).</summary>
        public Renderer[] RenderersActive()
        {
            bool shared = s_LoadPhase || s_BatchDepth > 0;
            if (shared && s_Renderers != null) return s_Renderers;

            long perf = Probe.Begin();
            var renderers = UnityEngine.Object.FindObjectsOfType<Renderer>();
            Probe.Scanned(PerfScan.SceneRenderers, renderers.Length, perf);
            if (shared) s_Renderers = renderers;
            return renderers;
        }
    }
}
