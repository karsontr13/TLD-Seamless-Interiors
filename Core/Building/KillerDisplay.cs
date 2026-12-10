using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class KillerDisplay
    {
        private readonly InteriorRegistry interiorRegistry;

        internal KillerDisplay(InteriorRegistry interiorRegistry)
        {
            this.interiorRegistry = interiorRegistry;
        }

        // Developer display of the snow killers.
        internal void RegisterPreferences(MelonPreferences_Category category)
        {
            s_PrefShowSnowKillers = category.CreateEntry<bool>(
                "ShowSnowKillers",
                false,
                "Show Snow Killers",
                "Developer display: draws every snow killer the game holds in the region as a see-through box, live: green in force, yellow listed but off, red held out by the mod. Off for play."
            );
        }

        // Developer display: every snow killer drawn as a see-through box coloured green (in force), yellow (in the game's list but inactive) or red (held out by the mod); off by default.
        private static readonly Color KILLER_COLOR_ACTIVE = new Color(0f, 1f, 0f, 0.25f);
        private static readonly Color KILLER_COLOR_IDLE = new Color(1f, 1f, 0f, 0.25f);
        private static readonly Color KILLER_COLOR_HELD_OUT = new Color(1f, 0f, 0f, 0.25f);

        private MelonPreferences_Entry<bool> s_PrefShowSnowKillers;
        private readonly List<GameObject> s_KillerDisplayBoxes = new List<GameObject>();
        private Material s_KillerMaterialActive, s_KillerMaterialIdle, s_KillerMaterialHeldOut;

        internal void TickSnowKillerDisplay()
        {
            bool wanted = s_PrefShowSnowKillers != null && s_PrefShowSnowKillers.Value;
            if (!wanted)
            {
                if (s_KillerDisplayBoxes.Count > 0) ClearSnowKillerDisplay();
                return;
            }

            try
            {
                var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();
                Camera main = GameManager.GetMainCamera();
                if (uniStorm == null || uniStorm.m_WeatherParticleManager == null || main == null) { HideKillerBoxesFrom(0); return; }

                // Each material is checked, because a region load can unload assets nothing in the scene uses; they are also kept from unloading.
                if (s_KillerMaterialActive == null || s_KillerMaterialIdle == null || s_KillerMaterialHeldOut == null)
                {
                    s_KillerMaterialActive = MakeKillerMaterial(KILLER_COLOR_ACTIVE);
                    s_KillerMaterialIdle = MakeKillerMaterial(KILLER_COLOR_IDLE);
                    s_KillerMaterialHeldOut = MakeKillerMaterial(KILLER_COLOR_HELD_OUT);
                }
                Vector3 cameraPosition = main.transform.position;

                var killers = uniStorm.m_WeatherParticleManager.m_AllParticleKillers;
                int shown = 0;
                for (int index = 0; index < killers.Count; index++)
                {
                    var particleKillerInstance = killers[index];
                    PlaceKillerBox(ref shown, particleKillerInstance.m_Bounds, particleKillerInstance.ShouldBeActive(cameraPosition) ? s_KillerMaterialActive : s_KillerMaterialIdle);
                }

                // The mod takes a room's killers out of the game's list while the player is outside; draw those too.
                foreach (var instance in interiorRegistry.ActiveInteriors.Values)
                {
                    if (instance == null || instance.CustomKillers == null || instance.CustomKillers.Count == 0) continue;
                    if (killers.Contains(instance.CustomKillers[0])) continue;
                    foreach (var particleKiller in instance.CustomKillers) PlaceKillerBox(ref shown, particleKiller.m_Bounds, s_KillerMaterialHeldOut);
                }
                HideKillerBoxesFrom(shown);
            }
            catch (System.Exception exception)
            {
                // A developer display must never take the frame down with it: switch it off.
                ModLogger.ErrorOnce("[KILLER-DISPLAY] Snow killer display switched off after an error", exception);
                s_PrefShowSnowKillers.Value = false;
                ClearSnowKillerDisplay();
            }
        }

        private static Material MakeKillerMaterial(Color color)
        {
            var material = new Material(Shader.Find("Sprites/Default"));
            material.color = color;
            material.renderQueue = 3500;
            material.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            return material;
        }

        private void PlaceKillerBox(ref int shown, Bounds bounds, Material material)
        {
            GameObject box = shown < s_KillerDisplayBoxes.Count ? s_KillerDisplayBoxes[shown] : null;
            if (box == null)
            {
                box = GameObject.CreatePrimitive(PrimitiveType.Cube);
                box.name = "SI_SnowKillerDisplay";
                Object.Destroy(box.GetComponent<Collider>());
                Object.DontDestroyOnLoad(box);
                var meshRenderer = box.GetComponent<MeshRenderer>();
                meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
                if (shown < s_KillerDisplayBoxes.Count) s_KillerDisplayBoxes[shown] = box;
                else s_KillerDisplayBoxes.Add(box);
            }
            var renderer = box.GetComponent<MeshRenderer>();
            if (renderer.sharedMaterial != material) renderer.sharedMaterial = material;
            if (!box.activeSelf) box.SetActive(true);
            box.transform.SetPositionAndRotation(bounds.center, Quaternion.identity);
            box.transform.localScale = bounds.size;
            shown++;
        }

        private void HideKillerBoxesFrom(int first)
        {
            for (int index = first; index < s_KillerDisplayBoxes.Count; index++)
            {
                var box = s_KillerDisplayBoxes[index];
                if (box != null && box.activeSelf) box.SetActive(false);
            }
        }

        private void ClearSnowKillerDisplay()
        {
            foreach (var box in s_KillerDisplayBoxes)
                if (box != null) Object.Destroy(box);
            s_KillerDisplayBoxes.Clear();
        }
    }
}
