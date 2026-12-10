using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The lighting managers and lightmaps of a copied room.
    internal static class InteriorCloneLighting
    {
        internal static void ActivateDarkModeLightingManagers(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;

            Transform masterRoot = instance.MasterInterior.transform;
            int activated = 0;

            foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
            {
                if (interiorLightingManager == null || IsLegacyLightingManager(interiorLightingManager)) continue;
                if (Environment.EnableLightingManagerHierarchy(interiorLightingManager, masterRoot, instance))
                {
                    activated++;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: InteriorLightingManager '{interiorLightingManager.gameObject.name}' activated.");
                }
            }

            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null) continue;
                if (Environment.EnableLightingManagerHierarchy(darkLightingManager, masterRoot, instance))
                {
                    activated++;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: DarkLightingManager '{darkLightingManager.gameObject.name}' activated.");
                }
            }

            if (ModLogger.IsVerbose && activated == 0)
                ModLogger.Info($"[DARK-LIGHT] {instance.Config.ResolvedInstanceId}: no disabled lighting manager needed enabling (they were all on already).");

            // Bind the lighting managers to the clone's own ambient object (retried when ownership is taken, since Start may not have run yet).
            BindLightingManagersToOwnAmbient(instance);
        }

        // A legacy InteriorLightingManager sharing its object with a DarkLightingManager stays off
        // in vanilla; switched on it wrote ambient x3 and switched the fill lights off.
        private static bool IsLegacyLightingManager(InteriorLightingManager interiorLightingManager)
        {
            return interiorLightingManager.GetComponent<DarkLightingManager>() != null;
        }

        // DarkLightingManager records light positions at Start, before the clone was moved;
        // its distance fade would cull every light against the interior scene's coordinates.
        private static void RefreshDarkLightPositions(SeamlessInteriorInstance instance)
        {
            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null || !darkLightingManager.m_UseDistanceFade) continue;
                foreach (var list in new[] { darkLightingManager.m_ConstantLightList, darkLightingManager.m_ColouredLightList, darkLightingManager.m_NightLightList, darkLightingManager.m_NonTodLightList })
                {
                    if (list == null) continue;
                    for (int deepIndex = 0; deepIndex < list.Count; deepIndex++)
                    {
                        var lightDefinition = list[deepIndex];
                        if (lightDefinition == null || lightDefinition.m_Light == null) continue;
                        lightDefinition.m_Position = lightDefinition.m_Light.transform.position;
                        list[deepIndex] = lightDefinition;
                    }
                }
            }
        }

        public static bool BindLightingManagersToOwnAmbient(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return false;

            try { RefreshDarkLightPositions(instance); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LIGHT-BIND] {instance.Config.ResolvedInstanceId}", exception); }

            Transform masterTransform = instance.MasterInterior.transform;

            // The clone's own ambient source, if there is one.
            TodAmbientLight own = null;
            foreach (var ambientLight in instance.MasterInterior.GetComponentsInChildren<TodAmbientLight>(true))
            {
                if (ambientLight == null) continue;
                own = ambientLight;
                break;
            }

            bool darkMode = SeamlessInteriorsMod.IsDarkAtmosphereMode;

            int managers = 0;      // total managers under the clone
            int running = 0;       // actually receiving Update (active + enabled)
            int reactivated = 0;   // enabled by this call
            int rebound = 0;       // ambient source corrected
            int orphanBindings = 0;// source empty or outside the clone

            foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
            {
                if (interiorLightingManager == null || IsLegacyLightingManager(interiorLightingManager)) continue;
                managers++;

                // PrepareMasterInterior never runs again for persisted clones, so the
                // manager being enabled is guaranteed here.
                if (darkMode && Environment.EnableLightingManagerHierarchy(interiorLightingManager, masterTransform, instance)) reactivated++;
                if (interiorLightingManager.isActiveAndEnabled) running++;

                TodAmbientLight current = interiorLightingManager.m_AmbientLight;
                if (current != null && current.transform.IsChildOf(masterTransform)) continue;

                orphanBindings++;
                if (own == null) continue;

                interiorLightingManager.m_AmbientLight = own;
                rebound++;
            }

            foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
            {
                if (darkLightingManager == null) continue;
                managers++;

                if (darkMode && Environment.EnableLightingManagerHierarchy(darkLightingManager, masterTransform, instance)) reactivated++;
                if (darkLightingManager.isActiveAndEnabled) running++;

                TodAmbientLight current = darkLightingManager.m_AmbientLight;
                if (current != null && current.transform.IsChildOf(masterTransform)) continue;

                orphanBindings++;
                if (own == null) continue;

                darkLightingManager.m_AmbientLight = own;
                rebound++;
            }

            if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[LIGHT-BIND] {instance.Config.ResolvedInstanceId}: managers={managers} (running={running}, reactivated={reactivated}), bound outside the clone={orphanBindings}, rebound={rebound}, clone ambient object={(own != null ? own.gameObject.name : "none")}");
            }

            return own != null;
        }

        internal static readonly System.Collections.Generic.HashSet<string> s_DarkModeProtectedFromDestroy =
            new System.Collections.Generic.HashSet<string>
            {
                "InteriorLightingManager_Prefab",
                "DLM_AFHangar_LGT_Prefab",
                "DarkLightingManager_Prefab",
                "Daytime",
                "Daylight",
                "Midday",
                "AmbientLight",
                "Nighttime",
                "NightTime",
            };

        // True when a lighting manager uses this object or anything inside it (lights, particle effects, light shaft gimbles, or objects it names).
        internal static bool LightingManagersUse(Transform candidate, ref List<Transform> parts, SeamlessInteriorInstance instance)
        {
            if (parts == null)
            {
                parts = new List<Transform>();
                bool any = false;

                foreach (var interiorLightingManager in instance.MasterInterior.GetComponentsInChildren<InteriorLightingManager>(true))
                {
                    if (interiorLightingManager == null) continue;
                    any = true;
                    Environment.AddLightingPart(parts, interiorLightingManager.m_LightGroupParent);
                    Environment.AddLightingPart(parts, interiorLightingManager.m_LooseLightParent);
                    Environment.AddLightingPart(parts, interiorLightingManager.m_LooseLightMiddayParent);
                    Environment.AddLightingPart(parts, interiorLightingManager.m_FxParent);
                    Environment.AddLightingPart(parts, interiorLightingManager.m_LightShaftParent);
                }

                foreach (var interiorLightingGroup in instance.MasterInterior.GetComponentsInChildren<InteriorLightingGroup>(true))
                {
                    if (interiorLightingGroup == null || interiorLightingGroup.m_Objects == null) continue;
                    for (int innerIndex = 0; innerIndex < interiorLightingGroup.m_Objects.Count; innerIndex++) Environment.AddLightingPart(parts, interiorLightingGroup.m_Objects[innerIndex]);
                }

                foreach (var darkLightingManager in instance.MasterInterior.GetComponentsInChildren<DarkLightingManager>(true))
                {
                    if (darkLightingManager == null) continue;
                    any = true;
                    Environment.AddLightingPart(parts, darkLightingManager.m_ConstantLights);
                    Environment.AddLightingPart(parts, darkLightingManager.m_ColourizedLights);
                    Environment.AddLightingPart(parts, darkLightingManager.m_NightLights);
                    Environment.AddLightingPart(parts, darkLightingManager.m_Particles);
                    Environment.AddLightingPart(parts, darkLightingManager.m_Lightshafts);
                    if (darkLightingManager.m_FakeSky != null) parts.Add(darkLightingManager.m_FakeSky.transform);
                    if (darkLightingManager.m_GlowObjects != null)
                        for (int innerIndex = 0; innerIndex < darkLightingManager.m_GlowObjects.Count; innerIndex++)
                            if (darkLightingManager.m_GlowObjects[innerIndex] != null) parts.Add(darkLightingManager.m_GlowObjects[innerIndex].transform);
                }

                // No manager in the room: an empty list with nothing in it answers false below,
                // and the marker keeps the component searches from running.
                if (!any) parts.Clear();
                Environment.s_RoomHasLightingManager = any;
            }

            if (!Environment.s_RoomHasLightingManager) return false;

            for (int index = 0; index < parts.Count; index++)
            {
                Transform part = parts[index];
                if (part == null) continue;
                if (part.IsChildOf(candidate) || candidate.IsChildOf(part)) return true;
            }

            return candidate.GetComponentInChildren<Light>(true) != null
                || candidate.GetComponentInChildren<ParticleSystem>(true) != null
                || candidate.GetComponentInChildren<LightShaftGimble>(true) != null;
        }

        // Lightmap-stripped material copies keyed by source InstanceID, so renderers sharing a material share one copy and batching survives.
        private static readonly Dictionary<int, Material> s_StrippedMaterialCache = new Dictionary<int, Material>();

        internal static void PruneStrippedMaterialCache()
        {
            if (s_StrippedMaterialCache.Count == 0) return;

            var dead = new List<int>();
            foreach (var pair in s_StrippedMaterialCache)
                if (pair.Value == null) dead.Add(pair.Key);

            foreach (int unityId in dead) s_StrippedMaterialCache.Remove(unityId);
        }

        private static Material GetLightmapStrippedMaterial(Material source)
        {
            int unityId = source.GetInstanceID();

            Material cached;
            if (s_StrippedMaterialCache.TryGetValue(unityId, out cached) && cached != null)
                return cached;

            Material copy = UnityEngine.Object.Instantiate(source);
            copy.DisableKeyword("LIGHTMAP_ON");
            s_StrippedMaterialCache[unityId] = copy;
            return copy;
        }

        // Removes the interior's baked lighting so it is lit by the outside world instead.
        internal static void StripBakedLightmaps(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            // Every lightmapped renderer is recorded with its baked look and its stripped look; ApplyLightmapMode picks one, and recording happens once per clone.
            if (instance.LightmappedRenderers.Count > 0) { ApplyLightmapMode(instance, SeamlessInteriorsMod.IsDarkAtmosphereMode); return; }

            Renderer[] allRenderersAfter = ModServices.InteriorScan.Renderers(instance.MasterInterior);
            foreach (var renderer in allRenderersAfter)
            {
                if (renderer == null) continue;
                int index = renderer.lightmapIndex;
                if (index < 0 || index >= 65534) continue;

                Material[] materials = renderer.sharedMaterials;
                Material[] stripped = new Material[materials.Length];
                bool swap = false;
                for (int innerIndex = 0; innerIndex < materials.Length; innerIndex++)
                {
                    stripped[innerIndex] = materials[innerIndex];
                    if (materials[innerIndex] != null && materials[innerIndex].IsKeywordEnabled("LIGHTMAP_ON"))
                    {
                        stripped[innerIndex] = GetLightmapStrippedMaterial(materials[innerIndex]);
                        swap = true;
                    }
                }

                instance.LightmappedRenderers.Add(new LightmappedRenderer
                {
                    Renderer = renderer, Index = index, Baked = materials, Stripped = swap ? stripped : null
                });
            }

            ApplyLightmapMode(instance, SeamlessInteriorsMod.IsDarkAtmosphereMode);
        }

        internal static void ApplyLightmapMode(SeamlessInteriorInstance instance, bool dark)
        {
            foreach (var lightmappedRenderer in instance.LightmappedRenderers)
            {
                Renderer renderer = lightmappedRenderer.Renderer;
                if (renderer == null) continue;
                renderer.lightmapIndex = dark ? lightmappedRenderer.Index : -1;
                if (lightmappedRenderer.Stripped == null) continue;

                // Slot by slot, and only where our own material still sits: window/frost code may
                // have put its own material on a slot since, and that one is left alone.
                Material[] current = renderer.sharedMaterials;
                Material[] from = dark ? lightmappedRenderer.Stripped : lightmappedRenderer.Baked;
                Material[] targetMaterials = dark ? lightmappedRenderer.Baked : lightmappedRenderer.Stripped;
                bool changed = false;
                for (int innerIndex = 0; innerIndex < current.Length && innerIndex < from.Length; innerIndex++)
                {
                    if (current[innerIndex] == from[innerIndex] && from[innerIndex] != targetMaterials[innerIndex]) { current[innerIndex] = targetMaterials[innerIndex]; changed = true; }
                }
                if (changed) renderer.sharedMaterials = current;
            }
        }
    }
}
