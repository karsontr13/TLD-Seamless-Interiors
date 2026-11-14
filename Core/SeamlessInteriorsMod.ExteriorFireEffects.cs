using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // What one building's shell offers for the exterior fire effects, and which fire feeds which
    // chimney. Everything in here points into the region scene the shell lives in, so the whole
    // object is thrown away together with the shell.
    public class ExteriorFireEffect
    {
        public GameObject Shell;

        public readonly List<Il2Cpp.Chimney> Chimneys = new List<Il2Cpp.Chimney>();

        // Remaining burn time of the longest-burning fire behind each chimney, by chimney index.
        public float[] ChimneyMinutes = new float[0];

        // Every fire inside the clone, and the index into Chimneys it smokes through
        // (-1: the building has no chimney). Kept in step by index.
        public readonly List<Il2Cpp.Fire> Fires = new List<Il2Cpp.Fire>();
        public readonly List<int> FireChimney = new List<int>();

        // Chimneys Chimney.FindByGuid has found, by guid.
        public readonly Dictionary<string, int> ChimneyByGuid = new Dictionary<string, int>();

        public readonly List<WindowGlassSlot> Windows = new List<WindowGlassSlot>();

        // Spot lights in front of the ground-floor windows that throw the glow onto the snow, and how
        // much of it each one gets (a bay of windows throws more than a single narrow pane).
        public readonly List<Light> GroundLights = new List<Light>();
        public readonly List<float> GroundLightWeights = new List<float>();
        public bool GroundLightsOn;

        public float NextFireRescan;
        public bool SummaryLogged;

        public float GlowTarget;
        public float GlowLevel;
        public float AppliedLevel;
        public bool GlowApplied;
        public float LastGlowUpdate = -1f;
        public float NextGlowApply;
        public float FlickerSeed;

        public bool Failed;
    }

    // One window glass material slot on one shell renderer.
    public class WindowGlassSlot
    {
        public Renderer Renderer;
        public int MaterialIndex;
        public string MaterialName;
        public Color BaseColor;
        public float BaseEmissive;

        // Only for glass whose material ships without an emissive texture (see CollectWindowGlassSlots).
        public Texture EmissiveTexture;

        public MaterialPropertyBlock Block;
    }

    // One window pane of a shell: centre and outward direction in the shell root's local space, pane
    // size in metres. Plain floats on purpose - this is static data, built before Unity is up.
    public struct WindowSpot
    {
        public float X, Y, Z, NormalX, NormalZ, Width, Height;

        public WindowSpot(float positionX, float positionY, float positionZ, float normalX, float normalZ, float width, float height)
        {
            X = positionX; Y = positionY; Z = positionZ; NormalX = normalX; NormalZ = normalZ; Width = width; Height = height;
        }
    }

    public partial class SeamlessInteriorsMod
    {
        // ─── EXTERIOR FIRE EFFECTS: CHIMNEY SMOKE, WINDOW GLOW, GLOW ON THE GROUND ───
        //
        // CHIMNEY SMOKE. The building shells carry Tech/SmokeControl: a Chimney with an
        // FX_SmokeChimneyA SmokeTrail under it. Chimney.Update runs the smoke on its own - it counts
        // m_LifetimeGameMinutes down in game time, keeps the trail on while that is above zero and
        // fades it out over the last half hour. The interior stove's Fire names the chimney it
        // belongs to (m_ChimneyGuid), and vanilla hands the fire's remaining burn time to that chimney
        // when the player walks out through the loading screen (FireManager.SerializeChimneyData /
        // DeserializeChimneyData). That hand-over is skipped whenever the scene did not change, and
        // this mod never changes the scene, so the chimneys stayed cold. The same number is written
        // here directly, once a second, for as long as a fire burns.
        //
        // WINDOW GLOW. Wintermute lights Grey Mother's windows with TodMaterial: from dusk the glass
        // slot's _Color goes from grey to warm orange and its emissive strength comes up, and at dawn
        // both go back. The component is still on the sandbox shells of the Trapper's Cabin and Grey
        // Mother's house, switched off by m_StoryOnly - and switching it on would light the windows
        // every night whether anybody is home or not. So its colour and strength are applied here
        // instead, only between dusk and dawn and only while a fire burns inside, through a
        // MaterialPropertyBlock on the glass slot: no material is copied or replaced, and an empty
        // block puts the original look back exactly.
        //
        // GLOW ON THE GROUND. This one is not from the game: Wintermute's Grey Mother's house has no
        // light near it at all (the story scene was checked - the only things around the house are the
        // TodMaterial, the chimney and set dressing). A spot light sits just outside each ground-floor
        // window, tilted down onto the snow, and follows the window glow - same night curve, same fire,
        // same flicker. The window positions cannot be read at runtime (the shell meshes are not
        // readable), so they were taken offline from each shell mesh's window glass submesh and live
        // in s_ShellWindows. Neighbouring panes share one light, and the lights only switch on while
        // the player is close enough to see them.
        //
        // None of the effects saves anything. They follow the fires, whose state the mod already saves
        // and restores - including in closed clones, where FrozenTime.cs keeps their burn time running.

        private const float EXTERIOR_EFFECTS_TICK_INTERVAL = 1f;
        private const float EXTERIOR_EFFECTS_FIRE_RESCAN_INTERVAL = 60f;

        // TodMaterial's night colour on the Wintermute house, and the emissive strength it derives
        // from that colour (the average of the three channels).
        private const float GLOW_NIGHT_R = 1f;
        private const float GLOW_NIGHT_G = 0.5306f;
        private const float GLOW_NIGHT_B = 0.1176f;
        private const float GLOW_NIGHT_EMISSIVE = (GLOW_NIGHT_R + GLOW_NIGHT_G + GLOW_NIGHT_B) / 3f;

        // A dying fire dims the windows over the same last half hour in which SmokeTrail fades the
        // chimney smoke out (its m_SourceFireFadeStart).
        private const float GLOW_FIRE_FADE_MINUTES = 30f;

        private const float GLOW_FADE_SECONDS = 2.5f;
        private const float GLOW_APPLY_INTERVAL = 0.05f;

        // Very slight: firelight behind the glass, not a lamp shorting out.
        private const float GLOW_FLICKER_AMPLITUDE = 0.07f;
        private const float GLOW_FLICKER_DISTANCE = 400f;

        private const string WINDOW_GLASS_PREFIX = "STR_WindowGlassMix";

        // Ground glow. Windows higher than this above the shell root are upstairs: the stoves are all
        // on the ground floor, and a light from up there would land far out on the snow.
        private const float GROUND_GLOW_MAXIMUM_WINDOW_HEIGHT = 4.5f;
        private const float GROUND_GLOW_MERGE_DISTANCE = 1.8f;
        private const float GROUND_GLOW_OUTSET = 0.35f;
        private const float GROUND_GLOW_DROP = 0.2f;
        private const float GROUND_GLOW_TILT_DEGREES = 40f;
        private const float GROUND_GLOW_SPOT_ANGLE = 110f;
        private const float GROUND_GLOW_INNER_ANGLE = 45f;
        private const float GROUND_GLOW_RANGE = 8f;
        private const float GROUND_GLOW_INTENSITY = 1.4f;
        private const float GROUND_GLOW_R = 1f;
        private const float GROUND_GLOW_G = 0.6f;
        private const float GROUND_GLOW_B = 0.28f;
        private const float GROUND_GLOW_DISTANCE = 90f;
        private const string GROUND_GLOW_OBJECT_NAME = "SeamlessInteriors_WindowGroundGlow";

        private const float EXTERIOR_EFFECTS_PREVIEW_RADIUS = 250f;
        private const float EXTERIOR_EFFECTS_PREVIEW_SMOKE_MINUTES = 60f;

        private static float s_NextExteriorEffectsTick = 0f;
        private static float s_ExteriorEffectsNight = 0f;
        private static bool s_ExteriorEffectsGlowActive = false;
        private static SeamlessInteriorInstance s_ExteriorEffectsPreview = null;

        private static int s_GlowColorId = -1;
        private static int s_GlowEmissiveStrengthId;
        private static int s_GlowEmissiveTextureId;
        private static int s_GroundGlowMask = 0;

        // Window panes of the supported shells, keyed by ExteriorShellPrefabName: centre and outward
        // direction in the shell root's local space, pane width and height. Read out of each shell
        // mesh's STR_WindowGlassMix submesh (triangles clustered into panes, the winding giving the
        // outside) from the game's asset bundles.
        private static readonly Dictionary<string, WindowSpot[]> s_ShellWindows = new Dictionary<string, WindowSpot[]>
        {
            // Trapper's Cabin
            {
                "STRSPAWN_CabinAExterior_Prefab", new[]
                {
                    new WindowSpot(4.017f, 2.808f, 0.014f, 0.445f, 0.896f, 0.68f, 1.24f),
                    new WindowSpot(-5.775f, 2.702f, 3.641f, -0.895f, 0.445f, 0.47f, 0.87f),
                    new WindowSpot(5.467f, 2.842f, -3.174f, 0.895f, -0.445f, 0.64f, 1.24f),
                    new WindowSpot(2.513f, 2.773f, -4.15f, -0.445f, -0.896f, 0.64f, 1.24f),
                    new WindowSpot(-0.134f, 2.711f, 2.154f, 0.445f, 0.896f, 0.64f, 1.24f),
                    new WindowSpot(-4.737f, 2.603f, 0.892f, -0.895f, 0.445f, 0.64f, 1.24f),
                    new WindowSpot(5.431f, 5.598f, -3.201f, 0.895f, -0.445f, 0.47f, 0.87f),
                }
            },
            // Camp Office
            {
                "STRSPAWN_CampOffice_Prefab", new[]
                {
                    new WindowSpot(0.073f, 2.539f, -3.293f, 1f, 0f, 0.98f, 0.55f),
                    new WindowSpot(3.467f, 2.738f, -2.276f, 0f, -1f, 0.97f, 1.04f),
                    new WindowSpot(4.871f, 6.339f, 0.396f, 1f, 0f, 0.97f, 1.04f),
                    new WindowSpot(-4.899f, 6.339f, 0.335f, -1f, 0f, 0.97f, 1.04f),
                    new WindowSpot(0.636f, 2.722f, 3.105f, 0f, 1f, 0.97f, 1.04f),
                    new WindowSpot(4.871f, 2.738f, -0.731f, 1f, 0f, 0.97f, 1.04f),
                    new WindowSpot(-3.666f, 2.72f, 3.103f, 0f, 1f, 0.97f, 1.04f),
                    new WindowSpot(-4.909f, 2.738f, 1.449f, -1f, 0f, 0.97f, 1.04f),
                }
            },
            // Pleasant Valley farmhouse
            {
                "STRSPAWN_FarmHouseA_Prefab", new[]
                {
                    new WindowSpot(-4.348f, 6.82f, 8.352f, -1f, 0f, 0.77f, 1.68f),
                    new WindowSpot(-4.346f, 6.793f, 3.009f, -1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(-4.339f, 2.63f, 5.532f, -1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(-4.339f, 2.63f, 8.471f, -1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(-8.897f, 6.812f, -0.729f, -1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(-8.889f, 2.649f, -0.733f, -1f, 0f, 0.7f, 1.62f),
                    // The bay's two slanted side panes. The table had them facing the wall's way
                    // (-1, 0) and 0.54 m wide, which is a 0.70 m pane seen at 39 degrees; read from
                    // the glass itself on 2026-09-19, centers unchanged. See ShellWindows.cs.
                    new WindowSpot(-9.82f, 2.63f, -3.165f, -0.774f, 0.634f, 0.7f, 1.62f),
                    new WindowSpot(-9.811f, 2.63f, -5.385f, -0.776f, -0.63f, 0.7f, 1.62f),
                    new WindowSpot(-10.196f, 2.635f, -4.263f, -1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(-5.357f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(-4.369f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(-0.506f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(0.481f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(4.38f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(5.367f, 6.793f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(-5.358f, 2.641f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(-4.37f, 2.641f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(4.377f, 2.666f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(5.365f, 2.666f, -7.167f, 0f, -1f, 0.7f, 1.62f),
                    new WindowSpot(4.339f, 6.793f, 3.009f, 1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(4.339f, 6.793f, 8.371f, 1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(8.905f, 2.649f, -0.733f, 1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(8.908f, 6.812f, -0.729f, 1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(4.339f, 2.63f, 2.636f, 1f, 0f, 0.7f, 1.62f),
                    new WindowSpot(8.905f, 2.63f, -5.459f, 1f, 0f, 0.71f, 1.62f),
                    new WindowSpot(0.514f, 2.641f, 10.243f, 0f, 1f, 0.7f, 1.62f),
                    new WindowSpot(-0.473f, 2.641f, 10.243f, 0f, 1f, 0.7f, 1.62f),
                }
            },
            // Grey Mother's house
            {
                "STR_GreyMothersHouse_Prefab", new[]
                {
                    new WindowSpot(7.621f, 3.034f, -0.299f, 1f, 0f, 0.97f, 2.2f),
                    new WindowSpot(0.05f, 4.125f, -2.206f, 0f, -1f, 1.33f, 0.53f),
                    new WindowSpot(-6.701f, 7.552f, -0.3f, -1f, 0f, 0.75f, 1.43f),
                    new WindowSpot(6.711f, 7.58f, 3.43f, 1f, 0f, 0.75f, 1.43f),
                    new WindowSpot(-4.128f, 3.03f, -2.182f, 0f, -1f, 0.98f, 2.2f),
                    new WindowSpot(-3.786f, 3.03f, 5.344f, 0f, 1f, 0.98f, 2.2f),
                    new WindowSpot(4.23f, 3.034f, -2.182f, 0f, -1f, 0.97f, 2.2f),
                    new WindowSpot(3.855f, 3.034f, 5.344f, 0f, 1f, 0.97f, 2.2f),
                    new WindowSpot(-7.524f, 3.034f, 3.446f, -1f, 0f, 0.97f, 2.2f),
                    new WindowSpot(-0.003f, 7.616f, -4.442f, 0f, -1f, 0.81f, 1.43f),
                    new WindowSpot(-4.225f, 7.552f, -2.176f, 0f, -1f, 0.75f, 1.43f),
                    new WindowSpot(-3.234f, 7.552f, 5.147f, 0f, 1f, 0.75f, 1.43f),
                    new WindowSpot(4.2f, 7.552f, -2.176f, 0f, -1f, 0.75f, 1.43f),
                    new WindowSpot(3.407f, 7.552f, 5.147f, 0f, 1f, 0.75f, 1.43f),
                }
            },

        };

        // Called from OnUpdate every frame.
        public static void TickExteriorFireEffects(Vector3 playerPosition)
        {
            bool smoke = IsChimneySmokeEnabled;
            bool glow = IsWindowGlowEnabled;
            bool ground = IsWindowGroundGlowEnabled;

            if (!smoke && !glow && !ground && s_ExteriorEffectsPreview == null)
            {
                // All switched off: take down whatever glow is still on, once.
                if (s_ExteriorEffectsGlowActive) ClearAllWindowGlow();
                return;
            }

            // A load is switching the clones on and off behind a black screen.
            if (s_ScreenHeldBlack || IsAnyCloningActive()) return;

            float now = Time.realtimeSinceStartup;
            bool slowTick = now >= s_NextExteriorEffectsTick;
            if (slowTick)
            {
                s_NextExteriorEffectsTick = now + EXTERIOR_EFFECTS_TICK_INTERVAL;
                s_ExteriorEffectsNight = ComputeNightFactor();
            }

            // Building a cache scans the shell and the whole clone. Right after a load every building
            // needs one, so they are spread over consecutive frames instead of all landing in the first.
            bool builtThisFrame = false;

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted || instance.InteriorPersisted) continue;
                if (instance.MasterInterior == null || instance.ExteriorShell == null) continue;

                ExteriorFireEffect effects = instance.ExteriorEffects;
                if (effects == null || !ReferenceEquals(effects.Shell, instance.ExteriorShell))
                {
                    if (builtThisFrame) continue;
                    builtThisFrame = true;
                    effects = GetExteriorFireEffect(instance);
                }
                if (effects.Failed) continue;

                try
                {
                    if (slowTick) EvaluateExteriorFires(instance, effects, now, smoke, glow || ground);
                    UpdateWindowGlow(instance, effects, playerPosition, now);
                }
                catch (System.Exception exception)
                {
                    // Every frame from here on would throw the same way: stop this building only.
                    effects.Failed = true;
                    ModLogger.Warning($"[EXT-FX] {instance.Config.ResolvedInstanceId}: exterior effects stopped: {exception.Message}");
                    try { ClearWindowGlow(effects); } catch { }
                }
            }
        }

        // The region is going away, and with it every chimney, shell renderer and light the effects touched.
        public static void ForgetExteriorFireEffects()
        {
            s_ExteriorEffectsPreview = null;
            s_ExteriorEffectsGlowActive = false;
        }

        private static ExteriorFireEffect GetExteriorFireEffect(SeamlessInteriorInstance instance)
        {
            ExteriorFireEffect effects = instance.ExteriorEffects;
            if (effects != null && ReferenceEquals(effects.Shell, instance.ExteriorShell)) return effects;

            effects = BuildExteriorFireEffect(instance);
            instance.ExteriorEffects = effects;
            return effects;
        }

        private static ExteriorFireEffect BuildExteriorFireEffect(SeamlessInteriorInstance instance)
        {
            string id = instance.Config.ResolvedInstanceId;
            var effects = new ExteriorFireEffect
            {
                Shell = instance.ExteriorShell,
                // Neighbouring buildings must not flicker in step.
                FlickerSeed = (id.GetHashCode() & 0xFFFF) * 0.001f,
            };

            try
            {
                foreach (var chimney in effects.Shell.GetComponentsInChildren<Il2Cpp.Chimney>(true))
                    if (chimney != null) effects.Chimneys.Add(chimney);
                effects.ChimneyMinutes = new float[effects.Chimneys.Count];

                CollectWindowGlassSlots(effects, id);
                CreateWindowGroundLights(instance, effects);
                RescanExteriorEffectFires(instance, effects, Time.realtimeSinceStartup);
            }
            catch (System.Exception exception)
            {
                effects.Failed = true;
                ModLogger.Warning($"[EXT-FX] {id}: chimney and window scan failed: {exception.Message}");
            }

            return effects;
        }

        private static void RescanExteriorEffectFires(SeamlessInteriorInstance instance, ExteriorFireEffect effects, float now)
        {
            effects.NextFireRescan = now + EXTERIOR_EFFECTS_FIRE_RESCAN_INTERVAL;
            effects.Fires.Clear();
            effects.FireChimney.Clear();

            string id = instance.Config.ResolvedInstanceId;
            int viaGuid = 0, viaDistance = 0;

            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
            {
                if (fire == null) continue;

                bool linked;
                int chimney = ResolveFireChimney(effects, fire, id, out linked);
                effects.Fires.Add(fire);
                effects.FireChimney.Add(chimney);

                if (chimney < 0) continue;
                if (linked) viaGuid++; else viaDistance++;
            }

            // One line per building per load, and only for buildings with a fire at all - the lake
            // cabins and the trailers have none.
            if (effects.Fires.Count > 0 && !effects.SummaryLogged)
            {
                effects.SummaryLogged = true;
                ModLogger.Info($"[EXT-FX] {id}: {effects.Fires.Count} fires, {effects.Chimneys.Count} chimneys ({viaGuid} fires to their own chimney, {viaDistance} fires bound to the nearest chimney), {effects.Windows.Count} window glass slots, {effects.GroundLights.Count} ground lights.");
            }
        }

        private static int ResolveFireChimney(ExteriorFireEffect effects, Il2Cpp.Fire fire, string id, out bool linked)
        {
            linked = false;
            if (effects.Chimneys.Count == 0) return -1;

            // The chimney this stove was built for. Chimney.FindByGuid is the lookup the game's own
            // chimney restore makes with this very guid.
            string guid = fire.m_ChimneyGuid;
            if (!string.IsNullOrEmpty(guid))
            {
                int cached;
                if (!effects.ChimneyByGuid.TryGetValue(guid, out cached))
                {
                    cached = IndexOfChimney(effects, Il2Cpp.Chimney.FindByGuid(guid));

                    // Only a hit is remembered. A miss is asked again at the next rescan, in case the
                    // lookup ran before the region had registered its chimneys.
                    if (cached >= 0) effects.ChimneyByGuid[guid] = cached;
                    else if (s_DebugBounds)
                        ModLogger.Info($"[CHIMNEY] {id}: chimney '{guid}' is not on this building's shell, using the nearest chimney.");
                }

                if (cached >= 0)
                {
                    linked = true;
                    return cached;
                }
            }

            // Every fire smokes, not only the linked ones: a metal stove without a chimney of its own
            // uses the building's nearest one.
            return NearestChimney(effects, fire.transform.position);
        }

        private static int IndexOfChimney(ExteriorFireEffect effects, Il2Cpp.Chimney chimney)
        {
            if (chimney == null) return -1;

            int wanted = chimney.GetInstanceID();
            for (int chimneyIndex = 0; chimneyIndex < effects.Chimneys.Count; chimneyIndex++)
                if (effects.Chimneys[chimneyIndex] != null && effects.Chimneys[chimneyIndex].GetInstanceID() == wanted) return chimneyIndex;

            return -1;
        }

        private static int NearestChimney(ExteriorFireEffect effects, Vector3 position)
        {
            int best = -1;
            float bestDistance = float.MaxValue;

            for (int chimneyIndex = 0; chimneyIndex < effects.Chimneys.Count; chimneyIndex++)
            {
                if (effects.Chimneys[chimneyIndex] == null) continue;

                Vector3 smokePosition = ChimneySmokePosition(effects.Chimneys[chimneyIndex]);
                float deltaX = smokePosition.x - position.x, deltaZ = smokePosition.z - position.z;
                float squaredDistance = deltaX * deltaX + deltaZ * deltaZ;
                if (squaredDistance < bestDistance)
                {
                    bestDistance = squaredDistance;
                    best = chimneyIndex;
                }
            }

            return best;
        }

        // Two chimneys of one building can share the building's origin (the camp office's
        // SmokeControlUp and SmokeControlDown both sit there); where the smoke leaves the roof is
        // the trail's own position.
        private static Vector3 ChimneySmokePosition(Il2Cpp.Chimney chimney)
        {
            Il2Cpp.SmokeTrail trail = chimney.m_SmokeTrail;
            return trail != null ? trail.transform.position : chimney.transform.position;
        }

        private static void EvaluateExteriorFires(SeamlessInteriorInstance instance, ExteriorFireEffect effects, float now, bool smoke, bool glow)
        {
            if (now >= effects.NextFireRescan) RescanExteriorEffectFires(instance, effects, now);

            bool preview = ReferenceEquals(s_ExteriorEffectsPreview, instance);

            for (int chimneyIndex = 0; chimneyIndex < effects.ChimneyMinutes.Length; chimneyIndex++) effects.ChimneyMinutes[chimneyIndex] = 0f;

            // The fire with the most life left decides all the effects.
            float strongest = 0f;
            for (int index = 0; index < effects.Fires.Count; index++)
            {
                Il2Cpp.Fire fire = effects.Fires[index];
                if (fire == null || !IsFireStillAlive(fire)) continue;

                float minutes = fire.GetRemainingLifeTimeSeconds() / 60f;
                float strength = ClampEffectFraction(minutes / GLOW_FIRE_FADE_MINUTES);
                if (strength > strongest) strongest = strength;

                int chimneyIndex = effects.FireChimney[index];
                if (chimneyIndex >= 0 && minutes > effects.ChimneyMinutes[chimneyIndex]) effects.ChimneyMinutes[chimneyIndex] = minutes;
            }

            if (smoke || preview)
            {
                for (int chimneyIndex = 0; chimneyIndex < effects.Chimneys.Count; chimneyIndex++)
                {
                    Il2Cpp.Chimney chimney = effects.Chimneys[chimneyIndex];
                    if (chimney == null) continue;

                    float minutes = effects.ChimneyMinutes[chimneyIndex];
                    if (preview && minutes < EXTERIOR_EFFECTS_PREVIEW_SMOKE_MINUTES) minutes = EXTERIOR_EFFECTS_PREVIEW_SMOKE_MINUTES;

                    // Nothing burns behind this chimney: it is left to wind its own smoke down.
                    if (minutes > 0f) chimney.m_LifetimeGameMinutes = minutes;
                }
            }

            effects.GlowTarget = preview ? 1f : (glow ? s_ExteriorEffectsNight * strongest : 0f);
        }

        // 0 in daylight, 1 at night: TodMaterial's curve - in over dusk, out over dawn.
        private static float ComputeNightFactor()
        {
            TimeOfDay timeOfDay = GameManager.GetTimeOfDayComponent();
            if (timeOfDay == null) return 0f;

            if (timeOfDay.IsDusk()) return ClampEffectFraction(timeOfDay.GetProgressDusk());
            if (timeOfDay.IsDawn()) return 1f - ClampEffectFraction(timeOfDay.GetProgressDawn());
            return timeOfDay.IsNight() ? 1f : 0f;
        }

        private static void CollectWindowGlassSlots(ExteriorFireEffect effects, string id)
        {
            EnsureGlowPropertyIds();

            foreach (var renderer in effects.Shell.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer == null) continue;

                Material[] materials = renderer.sharedMaterials;
                if (materials == null) continue;

                for (int innerIndex = 0; innerIndex < materials.Length; innerIndex++)
                {
                    Material material = materials[innerIndex];
                    if (material == null) continue;

                    string name = material.name;
                    if (name == null || !name.StartsWith(WINDOW_GLASS_PREFIX, System.StringComparison.Ordinal)) continue;

                    // The see-through "Alpha" panes (the farmhouse porch, burned glass) use a transparent
                    // shader and are not the building's windows.
                    if (name.IndexOf("Alpha", System.StringComparison.Ordinal) >= 0) continue;

                    if (!material.HasProperty(s_GlowColorId) || !material.HasProperty(s_GlowEmissiveStrengthId))
                    {
                        if (s_DebugBounds)
                            ModLogger.Info($"[WINDOW] {id}: '{name}' glass has no color/emission property, skipped.");
                        continue;
                    }

                    var slot = new WindowGlassSlot
                    {
                        Renderer = renderer,
                        MaterialIndex = innerIndex,
                        MaterialName = name,
                        BaseColor = material.GetColor(s_GlowColorId),
                        BaseEmissive = material.GetFloat(s_GlowEmissiveStrengthId),
                        Block = new MaterialPropertyBlock(),
                    };

                    // The Trapper's Cabin and Grey Mother's glass carry an emissive texture; the camp
                    // office and farmhouse glass leave it empty, which gives the strength nothing to
                    // light. They get their own glass texture - the one the other two use there.
                    if (material.HasProperty(s_GlowEmissiveTextureId) && material.GetTexture(s_GlowEmissiveTextureId) == null)
                        slot.EmissiveTexture = material.mainTexture;

                    effects.Windows.Add(slot);
                }
            }
        }

        private static void EnsureGlowPropertyIds()
        {
            if (s_GlowColorId != -1) return;

            s_GlowColorId = Shader.PropertyToID("_Color");
            s_GlowEmissiveStrengthId = Shader.PropertyToID("_EmissiveStrength");
            s_GlowEmissiveTextureId = Shader.PropertyToID("_Emissive");
        }

        private class WindowGroup
        {
            public float X, Y, Z, NormalX, NormalZ, Area;
            public int Count;
        }

        private static void CreateWindowGroundLights(SeamlessInteriorInstance instance, ExteriorFireEffect effects)
        {
            WindowSpot[] spots;
            string shellName = instance.Config.ExteriorShellPrefabName;
            if (string.IsNullOrEmpty(shellName) || !s_ShellWindows.TryGetValue(shellName, out spots)) return;

            Transform shellTransform = effects.Shell.transform;

            // Lights left on this shell by an earlier build of its cache.
            for (int index = shellTransform.childCount - 1; index >= 0; index--)
            {
                Transform child = shellTransform.GetChild(index);
                if (child != null && child.name == GROUND_GLOW_OBJECT_NAME) UnityEngine.Object.Destroy(child.gameObject);
            }

            int mask = GroundGlowCullingMask();
            double tilt = GROUND_GLOW_TILT_DEGREES * System.Math.PI / 180.0;
            float cos = (float)System.Math.Cos(tilt), sin = (float)System.Math.Sin(tilt);

            foreach (WindowGroup group in GroupGroundFloorWindows(spots))
            {
                // The shell hides itself while the player is inside, which takes these lights with it.
                var gameObject = new GameObject(GROUND_GLOW_OBJECT_NAME);
                gameObject.transform.SetParent(shellTransform, false);
                gameObject.transform.localPosition = new Vector3(
                    group.X + group.NormalX * GROUND_GLOW_OUTSET,
                    group.Y - GROUND_GLOW_DROP,
                    group.Z + group.NormalZ * GROUND_GLOW_OUTSET);
                gameObject.transform.localRotation = Quaternion.LookRotation(new Vector3(group.NormalX * cos, -sin, group.NormalZ * cos), Vector3.up);

                Light light = gameObject.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = GROUND_GLOW_SPOT_ANGLE;
                light.innerSpotAngle = GROUND_GLOW_INNER_ANGLE;
                light.range = GROUND_GLOW_RANGE;
                light.color = new Color(GROUND_GLOW_R, GROUND_GLOW_G, GROUND_GLOW_B, 1f);
                light.intensity = 0f;
                light.bounceIntensity = 0f;
                light.shadows = LightShadows.None;
                light.renderMode = LightRenderMode.Auto;
                light.cullingMask = mask;
                light.enabled = false;

                effects.GroundLights.Add(light);
                effects.GroundLightWeights.Add(ClampEffectValue(group.Area, 0.7f, 1.5f));
            }
        }

        // Ground-floor panes only, and neighbouring panes on the same wall - a double window, a bay -
        // share one light.
        private static List<WindowGroup> GroupGroundFloorWindows(WindowSpot[] spots)
        {
            var groups = new List<WindowGroup>();

            foreach (WindowSpot windowSpot in spots)
            {
                if (windowSpot.Y > GROUND_GLOW_MAXIMUM_WINDOW_HEIGHT) continue;

                WindowGroup into = null;
                foreach (WindowGroup windowGroup in groups)
                {
                    if (windowGroup.NormalX * windowSpot.NormalX + windowGroup.NormalZ * windowSpot.NormalZ < 0.95f || System.Math.Abs(windowGroup.Y - windowSpot.Y) > 1f) continue;

                    float deltaX = windowGroup.X - windowSpot.X, deltaZ = windowGroup.Z - windowSpot.Z;
                    if (deltaX * deltaX + deltaZ * deltaZ > GROUND_GLOW_MERGE_DISTANCE * GROUND_GLOW_MERGE_DISTANCE) continue;

                    into = windowGroup;
                    break;
                }

                float area = windowSpot.Width * windowSpot.Height;
                if (into == null)
                {
                    groups.Add(new WindowGroup { X = windowSpot.X, Y = windowSpot.Y, Z = windowSpot.Z, NormalX = windowSpot.NormalX, NormalZ = windowSpot.NormalZ, Area = area, Count = 1 });
                    continue;
                }

                into.X = (into.X * into.Count + windowSpot.X) / (into.Count + 1);
                into.Y = (into.Y * into.Count + windowSpot.Y) / (into.Count + 1);
                into.Z = (into.Z * into.Count + windowSpot.Z) / (into.Count + 1);
                into.Area += area;
                into.Count++;
            }

            return groups;
        }

        // Everything the window light can fall on - snow, terrain, buildings, props, animals - but not
        // the interface or the first-person weapon view.
        private static int GroundGlowCullingMask()
        {
            if (s_GroundGlowMask != 0) return s_GroundGlowMask;

            int mask = ~0;
            foreach (string layer in new[] { "UI", "Weapon", "InspectGear" })
            {
                int index = LayerMask.NameToLayer(layer);
                if (index >= 0) mask &= ~(1 << index);
            }

            s_GroundGlowMask = mask;
            return mask;
        }

        private static void UpdateWindowGlow(SeamlessInteriorInstance instance, ExteriorFireEffect effects, Vector3 playerPosition, float now)
        {
            if (effects.Windows.Count == 0 && effects.GroundLights.Count == 0) return;

            float deltaTime = effects.LastGlowUpdate < 0f ? 0f : now - effects.LastGlowUpdate;
            effects.LastGlowUpdate = now;
            if (deltaTime > 0.25f) deltaTime = 0.25f;

            effects.GlowLevel = MoveEffectValueTowards(effects.GlowLevel, effects.GlowTarget, deltaTime / GLOW_FADE_SECONDS);

            if (effects.GlowLevel <= 0f)
            {
                if (effects.GlowApplied) ClearWindowGlow(effects);
                return;
            }

            // The player is inside this very building, which switches the shell off: nothing to see.
            if (!effects.Shell.activeInHierarchy) return;

            if (now < effects.NextGlowApply) return;
            effects.NextGlowApply = now + GLOW_APPLY_INTERVAL;

            bool preview = ReferenceEquals(s_ExteriorEffectsPreview, instance);

            Vector3 anchor = instance.Config.FallbackPosition;
            float playerOffsetX = playerPosition.x - anchor.x, playerOffsetY = playerPosition.y - anchor.y, playerOffsetZ = playerPosition.z - anchor.z;
            float distSq = playerOffsetX * playerOffsetX + playerOffsetY * playerOffsetY + playerOffsetZ * playerOffsetZ;

            bool windows = effects.Windows.Count > 0 && (IsWindowGlowEnabled || preview);
            bool groundLights = effects.GroundLights.Count > 0 && (IsWindowGroundGlowEnabled || preview)
                                && distSq <= GROUND_GLOW_DISTANCE * GROUND_GLOW_DISTANCE;
            bool flicker = IsWindowGlowFlickerEnabled && distSq <= GLOW_FLICKER_DISTANCE * GLOW_FLICKER_DISTANCE;

            // Too far away to see a flicker: only follow real changes in brightness.
            if (!flicker && effects.GlowApplied && groundLights == effects.GroundLightsOn
                && System.Math.Abs(effects.AppliedLevel - effects.GlowLevel) < 0.01f) return;

            float glowLevel = effects.GlowLevel;
            float flickerScale = flicker ? 1f + GLOW_FLICKER_AMPLITUDE * FlickerWave(now, effects.FlickerSeed) : 1f;

            if (windows)
            {
                float emissive = GLOW_NIGHT_EMISSIVE * WindowGlowStrength * glowLevel * flickerScale;

                for (int index = 0; index < effects.Windows.Count; index++)
                {
                    WindowGlassSlot slot = effects.Windows[index];
                    if (slot.Renderer == null) continue;

                    MaterialPropertyBlock block = slot.Block;
                    block.Clear();
                    block.SetColor(s_GlowColorId, new Color(
                        LerpEffectValue(slot.BaseColor.r, GLOW_NIGHT_R, glowLevel),
                        LerpEffectValue(slot.BaseColor.g, GLOW_NIGHT_G, glowLevel),
                        LerpEffectValue(slot.BaseColor.b, GLOW_NIGHT_B, glowLevel),
                        slot.BaseColor.a));
                    block.SetFloat(s_GlowEmissiveStrengthId, slot.BaseEmissive + emissive);
                    if (slot.EmissiveTexture != null) block.SetTexture(s_GlowEmissiveTextureId, slot.EmissiveTexture);

                    slot.Renderer.SetPropertyBlock(block, slot.MaterialIndex);
                }
            }

            if (groundLights)
            {
                float intensity = GROUND_GLOW_INTENSITY * WindowGroundGlowStrength * glowLevel * flickerScale;
                for (int index = 0; index < effects.GroundLights.Count; index++)
                {
                    Light light = effects.GroundLights[index];
                    if (light != null) light.intensity = intensity * effects.GroundLightWeights[index];
                }
            }
            SetGroundLights(effects, groundLights);

            effects.GlowApplied = true;
            effects.AppliedLevel = glowLevel;
            s_ExteriorEffectsGlowActive = true;
        }

        private static void SetGroundLights(ExteriorFireEffect effects, bool on)
        {
            if (effects.GroundLightsOn == on) return;

            for (int index = 0; index < effects.GroundLights.Count; index++)
                if (effects.GroundLights[index] != null) effects.GroundLights[index].enabled = on;

            effects.GroundLightsOn = on;
        }

        private static void ClearWindowGlow(ExteriorFireEffect effects)
        {
            for (int index = 0; index < effects.Windows.Count; index++)
            {
                WindowGlassSlot slot = effects.Windows[index];
                if (slot.Renderer == null) continue;

                // An empty block: no overrides left, the glass draws from its own material again.
                slot.Block.Clear();
                slot.Renderer.SetPropertyBlock(slot.Block, slot.MaterialIndex);
            }

            SetGroundLights(effects, false);

            effects.GlowApplied = false;
            effects.AppliedLevel = 0f;
        }

        private static void ClearAllWindowGlow()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                ExteriorFireEffect effects = instance != null ? instance.ExteriorEffects : null;
                if (effects == null) continue;

                effects.GlowLevel = 0f;
                effects.GlowTarget = 0f;
                if (!effects.GlowApplied) continue;

                try { ClearWindowGlow(effects); } catch { }
            }

            s_ExteriorEffectsGlowActive = false;
        }

        // Three sines at unrelated rates: smooth, never visibly repeating, always within [-1, 1].
        private static float FlickerWave(float time, float seed)
        {
            double wave = 0.55 * System.Math.Sin(time * 2.3 + seed)
                     + 0.30 * System.Math.Sin(time * 5.3 + seed * 1.7)
                     + 0.15 * System.Math.Sin(time * 11.9 + seed * 2.9);
            return (float)wave;
        }

        // Plain managed maths: this runs every frame for every glowing window.
        private static float ClampEffectFraction(float inputValue) { return inputValue < 0f ? 0f : (inputValue > 1f ? 1f : inputValue); }

        private static float ClampEffectValue(float inputValue, float minimum, float maximum) { return inputValue < minimum ? minimum : (inputValue > maximum ? maximum : inputValue); }

        private static float LerpEffectValue(float startValue, float endValue, float blendFactor) { return startValue + (endValue - startValue) * blendFactor; }

        private static float MoveEffectValueTowards(float current, float target, float maximumDelta)
        {
            if (current < target) return current + maximumDelta >= target ? target : current + maximumDelta;
            return current - maximumDelta <= target ? target : current - maximumDelta;
        }

        // ─── SHIFT+F9: PREVIEW ───
        //
        // Lights the nearest building's windows, ground and chimney regardless of fire and time of day
        // and writes what the shell offers to the log - so the look can be checked without lighting a
        // stove and waiting for dusk. A second press turns it off.
        public static void ToggleExteriorEffectsPreview()
        {
            if (s_ExteriorEffectsPreview != null)
            {
                SeamlessInteriorInstance previous = s_ExteriorEffectsPreview;
                s_ExteriorEffectsPreview = null;

                // The preview smoke has no fire behind it: stop it now rather than let the hour run out.
                ExteriorFireEffect previewEffects = previous.ExteriorEffects;
                if (previewEffects != null && !previewEffects.Failed)
                {
                    for (int chimneyIndex = 0; chimneyIndex < previewEffects.Chimneys.Count; chimneyIndex++)
                        if (previewEffects.Chimneys[chimneyIndex] != null && previewEffects.ChimneyMinutes[chimneyIndex] <= 0f)
                            previewEffects.Chimneys[chimneyIndex].m_LifetimeGameMinutes = 0f;
                }

                s_LightingModeMessage = "Dis efekt onizlemesi kapandi";
                s_LightingModeMessageTimer = 3f;
                ModLogger.Info($"[EXT-FX] Preview turned off ({previous.Config.ResolvedInstanceId}).");
                return;
            }

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return;
            Vector3 position = playerTransform.position;

            SeamlessInteriorInstance nearest = null;
            float nearestDistance = EXTERIOR_EFFECTS_PREVIEW_RADIUS * EXTERIOR_EFFECTS_PREVIEW_RADIUS;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || !instance.RunCompleted || instance.InteriorPersisted) continue;
                if (instance.MasterInterior == null || instance.ExteriorShell == null) continue;

                Vector3 anchor = instance.Config.FallbackPosition;
                float deltaX = position.x - anchor.x, deltaY = position.y - anchor.y, deltaZ = position.z - anchor.z;
                float squaredDistance = deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ;
                if (squaredDistance < nearestDistance)
                {
                    nearestDistance = squaredDistance;
                    nearest = instance;
                }
            }

            if (nearest == null)
            {
                s_LightingModeMessage = "No building with an exterior shell nearby";
                s_LightingModeMessageTimer = 3f;
                return;
            }

            ExteriorFireEffect effects = GetExteriorFireEffect(nearest);
            DumpExteriorFireEffect(nearest, effects);

            s_ExteriorEffectsPreview = nearest;
            s_NextExteriorEffectsTick = 0f; // apply on the next frame, not up to a second later

            s_LightingModeMessage = $"Exterior effect preview: {nearest.Config.ResolvedInstanceId}\n(chimney, window and ground glow forced on, see the log)";
            s_LightingModeMessageTimer = 4f;
        }

        private static void DumpExteriorFireEffect(SeamlessInteriorInstance instance, ExteriorFireEffect effects)
        {
            string id = instance.Config.ResolvedInstanceId;

            if (effects.Failed || effects.Shell == null)
            {
                ModLogger.Info($"[EXT-FX] {id} diagnosis: scan failed, exterior effects are off for this building.");
                return;
            }

            ModLogger.Info($"[EXT-FX] {id} diagnosis: shell='{effects.Shell.name}' active={effects.Shell.activeInHierarchy} night={ComputeNightFactor():F2} smoke={IsChimneySmokeEnabled} glow={IsWindowGlowEnabled} ground={IsWindowGroundGlowEnabled} flicker={IsWindowGlowFlickerEnabled} strength={WindowGlowStrength:F2}/{WindowGroundGlowStrength:F2}");

            for (int chimneyIndex = 0; chimneyIndex < effects.Chimneys.Count; chimneyIndex++)
            {
                Il2Cpp.Chimney chimney = effects.Chimneys[chimneyIndex];
                if (chimney == null)
                {
                    ModLogger.Info($"[EXT-FX]   chimney {chimneyIndex}: gone now");
                    continue;
                }

                Vector3 smokePosition = ChimneySmokePosition(chimney);
                ModLogger.Info($"[EXT-FX]   chimney {chimneyIndex}: '{chimney.name}' smoke=({smokePosition.x:F1}, {smokePosition.y:F1}, {smokePosition.z:F1}) remaining={chimney.m_LifetimeGameMinutes:F1} min");
            }
            if (effects.Chimneys.Count == 0) ModLogger.Info("[EXT-FX]   no chimney on this shell");

            for (int index = 0; index < effects.Fires.Count; index++)
            {
                Il2Cpp.Fire fire = effects.Fires[index];
                if (fire == null) continue;

                int chimneyIndex = effects.FireChimney[index];
                ModLogger.Info($"[EXT-FX]   fire {index}: '{fire.transform.parent?.name}' guid='{fire.m_ChimneyGuid}' burning={IsFireStillAlive(fire)} remaining={fire.GetRemainingLifeTimeSeconds() / 60f:F1} min -> {(chimneyIndex >= 0 ? "baca " + chimneyIndex : "baca yok")}");
            }
            if (effects.Fires.Count == 0) ModLogger.Info("[EXT-FX]   no fire in the clone");

            foreach (WindowGlassSlot slot in effects.Windows)
            {
                string owner = slot.Renderer != null ? slot.Renderer.name : "(none)";
                Color baseColor = slot.BaseColor;
                ModLogger.Info($"[EXT-FX]   window: '{owner}' slot {slot.MaterialIndex} '{slot.MaterialName}' color=({baseColor.r:F2}, {baseColor.g:F2}, {baseColor.b:F2}) emission={slot.BaseEmissive:F2} emissionTexture={(slot.EmissiveTexture != null ? "eklendi" : "materyalde var")}");
            }
            if (effects.Windows.Count == 0) ModLogger.Info("[EXT-FX]   no window glass slot found");

            for (int index = 0; index < effects.GroundLights.Count; index++)
            {
                Light light = effects.GroundLights[index];
                if (light == null) continue;

                Vector3 lightPosition = light.transform.position;
                ModLogger.Info($"[EXT-FX]   ground light {index}: position=({lightPosition.x:F1}, {lightPosition.y:F1}, {lightPosition.z:F1}) weight={effects.GroundLightWeights[index]:F2}");
            }
            if (effects.GroundLights.Count == 0) ModLogger.Info("[EXT-FX]   no window position for this shell, no ground light added");
        }
    }
}
