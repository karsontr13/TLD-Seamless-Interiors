using System.Collections.Generic;
using UnityEngine;

// The measurement lives on the mod class.
using Probe = SeamlessInteriors.SeamlessInteriorsMod.PerfProbe;

namespace SeamlessInteriors
{
    // Every walk of a clone's contents goes through here instead of GetComponentsInChildren at the call site, so costs can be measured and cached in one place.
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
}
