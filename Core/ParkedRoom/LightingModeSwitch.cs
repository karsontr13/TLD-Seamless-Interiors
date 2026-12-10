using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class LightingModeSwitch
    {
        // Both lighting modes are built into every clone; this switches between them, so F8 is live.
        // Outdoor mode used to destroy the dark-mode parts at build time, leaving F8 half applied.
        internal static void ApplyLightingMode(SeamlessInteriorInstance instance, bool dark)
        {
            if (instance == null || instance.MasterInterior == null) return;

            var darkOnlyObjects = instance.DarkOnlyObjects;
            for (int index = 0; index < darkOnlyObjects.Count; index++)
            {
                GameObject gameObject = darkOnlyObjects[index];
                if (gameObject == null) continue;
                bool want = dark && instance.DarkOnlyWasActive[index];
                if (gameObject.activeSelf != want) gameObject.SetActive(want);
            }

            foreach (var probe in instance.DarkOnlyProbes)
                if (probe != null) probe.enabled = dark;

            var lights = instance.BigPointLights;
            for (int index = 0; index < lights.Count; index++)
                if (lights[index] != null) lights[index].enabled = dark && instance.BigPointLightWasEnabled[index];

            if (dark)
            {
                InteriorCloneLighting.ActivateDarkModeLightingManagers(instance);
            }
            else
            {
                // Undo exactly what dark mode switched on, nothing the template had on itself.
                foreach (var behaviour in instance.DarkEnabledManagers) if (behaviour != null) behaviour.enabled = false;
                foreach (var gameObject in instance.DarkActivatedObjects) if (gameObject != null) gameObject.SetActive(false);
                instance.DarkEnabledManagers.Clear();
                instance.DarkActivatedObjects.Clear();
                InteriorProbes.RestoreInteriorProbes(instance);
            }

            InteriorCloneLighting.ApplyLightmapMode(instance, dark);
            instance.AppliedDarkMode = dark;
        }

        private static bool s_LightingModeSeen;
        private static bool s_LastLightingModeDark;

        // F8 only changes the preference; every built clone follows it here on the next frame.
        internal static void TickLightingModeSwitch()
        {
            bool dark = SeamlessInteriorsMod.IsDarkAtmosphereMode;
            if (s_LightingModeSeen && dark == s_LastLightingModeDark) return;
            s_LightingModeSeen = true;
            s_LastLightingModeDark = dark;

            int switched = 0;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted || instance.MasterInterior == null) continue;
                if (instance.AppliedDarkMode == dark) continue;
                try { ApplyLightingMode(instance, dark); switched++; }
                catch (System.Exception exception) { ModLogger.ErrorOnce($"[LIGHT-MODE] {instance.Config.ResolvedInstanceId}", exception); }
            }

            if (switched > 0)
                ModLogger.Info($"[LIGHT-MODE] {(dark ? "Dark Atmosphere" : "Outdoor Lighting")} applied at once to {switched} buildings.");
        }

        // The clone's own ambient, as the room was authored. In outdoor mode one that sits in a
        // dark-only part is ignored: that part used to be destroyed and nothing may read it now.
        internal static TodAmbientLight FindRoomAmbient(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return null;
            bool dark = SeamlessInteriorsMod.IsDarkAtmosphereMode;

            foreach (var ambientLight in instance.MasterInterior.GetComponentsInChildren<TodAmbientLight>(true))
            {
                if (ambientLight == null) continue;
                if (!dark && IsUnderDarkOnlyPart(instance, ambientLight.transform)) continue;
                return ambientLight;
            }
            return null;
        }

        private static bool IsUnderDarkOnlyPart(SeamlessInteriorInstance instance, Transform transform)
        {
            foreach (var gameObject in instance.DarkOnlyObjects)
                if (gameObject != null && transform.IsChildOf(gameObject.transform)) return true;
            return false;
        }
    }
}
