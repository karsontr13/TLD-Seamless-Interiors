using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace SeamlessInteriors
{
    internal static class ParkedWeather
    {
        // A parked room has no fog of its own: only the player's post-process fog pass is switched off, because the window cameras run their own copy.
        private static PostProcessLayer s_ParkedFogLayer;
        private static bool s_ParkedFogSavedEnabled;

        internal static void TickParkedRoomFog(Camera main)
        {
            if (!ParkedCullEye.ParkedCullEyeInForce || main == null)
            {
                ReleaseParkedRoomFog();
                return;
            }

            if (s_ParkedFogLayer == null)
            {
                var layer = main.GetComponent<PostProcessLayer>();
                if (layer == null || layer.fog == null) return;
                s_ParkedFogLayer = layer;
                s_ParkedFogSavedEnabled = layer.fog.enabled;
            }

            // Re-applied every frame rather than once: the game could write it back, and a read of a
            // managed bool field is cheap.
            if (s_ParkedFogLayer.fog.enabled) s_ParkedFogLayer.fog.enabled = false;
            HookParkedSheetFog();
        }

        // The window sheets take built-in fog by distance, so RenderSettings.fog is off while FPSCamera paints a parked room and restored before the window cameras paint.
        private static Camera.CameraCallback s_SheetFogPreCull, s_SheetFogPostRender;
        private static bool s_SheetFogHooked, s_SheetFogOff, s_SheetFogWas;

        private static void HookParkedSheetFog()
        {
            if (s_SheetFogHooked) return;
            if (s_SheetFogPreCull == null)
            {
                s_SheetFogPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnSheetFogPreCull));
                s_SheetFogPostRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnSheetFogPostRender));
            }
            Camera.onPreCull += s_SheetFogPreCull;
            Camera.onPostRender += s_SheetFogPostRender;
            s_SheetFogHooked = true;
        }

        private static void UnhookParkedSheetFog()
        {
            if (!s_SheetFogHooked) return;
            Camera.onPreCull -= s_SheetFogPreCull;
            Camera.onPostRender -= s_SheetFogPostRender;
            s_SheetFogHooked = false;
            if (s_SheetFogOff) { RenderSettings.fog = s_SheetFogWas; s_SheetFogOff = false; }
        }

        private static void OnSheetFogPreCull(Camera camera)
        {
            try
            {
                if (!ParkedCullEye.ParkedCullEyeInForce || s_SheetFogOff || !ModServices.LiveObjectCheck.IsAlive(camera)) return;
                // By pointer: Unity's == and != leave garbage, and this runs for every camera (NoGarbageMath.cs).
                var main = GameManager.GetMainCamera();
                if (!ModServices.LiveObjectCheck.IsAlive(main) || camera.Pointer != main.Pointer) return;
                s_SheetFogWas = RenderSettings.fog;
                RenderSettings.fog = false;
                s_SheetFogOff = true;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[PARK-FOG] The window sheets' fog could not be switched off", exception); }
        }

        private static void OnSheetFogPostRender(Camera camera)
        {
            if (!s_SheetFogOff) return;
            try
            {
                // By pointer: Unity's != leaves garbage, and this runs for every camera (NoGarbageMath.cs).
                var main = GameManager.GetMainCamera();
                bool isMain = ModServices.LiveObjectCheck.IsAlive(camera) ? ModServices.LiveObjectCheck.IsAlive(main) && camera.Pointer == main.Pointer : !ModServices.LiveObjectCheck.IsAlive(main);
                if (!isMain) return;
                RenderSettings.fog = s_SheetFogWas;
                s_SheetFogOff = false;
            }
            catch (System.Exception exception) { s_SheetFogOff = false; ModLogger.ErrorOnce("[PARK-FOG] The fog could not be switched back on after the player's camera", exception); }
        }

        // Snow is born at the ground: the falling and blowing snow emitters are moved down by ParkOffset each LateUpdate and put back with the stand-in eye.
        private static bool s_ParkedSnowEmittersMoved;

        internal static void TickParkedSnowEmitters()
        {
            var weather = GameManager.GetWeatherComponent();
            if (!ModServices.LiveObjectCheck.IsAlive(weather)) return;
            GameObject falling = weather.m_FallingSnow;
            GameObject blowing = weather.m_BlowingSnow;
            Transform player = GameManager.GetPlayerTransform();
            Camera main = GameManager.GetMainCamera();

            // Unity's null tests and Vector3 operators leave garbage every frame: LiveObjectCheck.IsAlive and NoGarbageMath.cs.
            bool fallingAlive = ModServices.LiveObjectCheck.IsAlive(falling), blowingAlive = ModServices.LiveObjectCheck.IsAlive(blowing), playerAlive = ModServices.LiveObjectCheck.IsAlive(player);
            if (!ParkedCullEye.ParkedCullEyeInForce || !ModServices.LiveObjectCheck.IsAlive(main) || !playerAlive)
            {
                ReleaseParkedFlakeSize();
                if (!s_ParkedSnowEmittersMoved) return;
                s_ParkedSnowEmittersMoved = false;
                if (fallingAlive) falling.transform.localPosition = Vector3.zero;
                if (blowingAlive && playerAlive) blowing.transform.position = player.position;
                return;
            }

            Vector3 down = ParkedCullEye.ParkedCullEyeOffset;
            if (fallingAlive) falling.transform.position = NoGarbageMath.Sub(main.transform.position, down);
            if (blowingAlive) blowing.transform.position = NoGarbageMath.Sub(player.position, down);
            s_ParkedSnowEmittersMoved = true;
            TickParkedFlakeSize();
        }

        // In a parked room the falling flakes are born at half size, only while the stand-in eye is in force.
        private const float PARKED_FLAKE_SIZE_SCALE = 0.5f;
        private static float s_ParkedFlakeGameSize = -1f, s_ParkedFlakeApplied = -1f;

        private static void TickParkedFlakeSize()
        {
            var particleSystem = FallingSnowSystem();
            if (!ModServices.LiveObjectCheck.IsAlive(particleSystem)) return;
            var main = particleSystem.main;
            float now = main.startSize.constant;
            // Anything but our own value is the game's (a weather change may set it): take it as the size to halve.
            if (!NoGarbageMath.Approximately(now, s_ParkedFlakeApplied)) s_ParkedFlakeGameSize = now;
            float want = s_ParkedFlakeGameSize * PARKED_FLAKE_SIZE_SCALE;
            if (!NoGarbageMath.Approximately(now, want)) main.startSize = new ParticleSystem.MinMaxCurve(want);
            s_ParkedFlakeApplied = want;
        }

        private static void ReleaseParkedFlakeSize()
        {
            if (s_ParkedFlakeGameSize < 0f) return;
            var particleSystem = FallingSnowSystem();
            if (particleSystem != null)
            {
                var main = particleSystem.main;
                if (Mathf.Approximately(main.startSize.constant, s_ParkedFlakeApplied)) main.startSize = new ParticleSystem.MinMaxCurve(s_ParkedFlakeGameSize);
            }
            s_ParkedFlakeGameSize = -1f; s_ParkedFlakeApplied = -1f;
        }

        private static ParticleSystem FallingSnowSystem()
        {
            var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();
            return ModServices.LiveObjectCheck.IsAlive(uniStorm) && uniStorm.m_WeatherParticleManager != null ? uniStorm.m_WeatherParticleManager.m_FallingSnowSystem : null;
        }

        // The snow planes are switched off in a parked room and return to the game's IsEnabled state when the room is left.
        private static SnowPlaneManager s_SnowPlanes;
        private static bool s_SnowPlanesHidden;

        internal static void TickParkedSnowPlanes()
        {
            if (!ParkedCullEye.ParkedCullEyeInForce)
            {
                if (!s_SnowPlanesHidden) return;
                s_SnowPlanesHidden = false;
                if (s_SnowPlanes != null && s_SnowPlanes.m_MeshRenderer != null)
                    s_SnowPlanes.m_MeshRenderer.enabled = s_SnowPlanes.IsEnabled;
                return;
            }

            if (!ModServices.LiveObjectCheck.IsAlive(s_SnowPlanes))
            {
                s_SnowPlanes = Object.FindObjectOfType<SnowPlaneManager>();
                if (!ModServices.LiveObjectCheck.IsAlive(s_SnowPlanes)) return;
            }

            var renderer = s_SnowPlanes.m_MeshRenderer;
            if (!ModServices.LiveObjectCheck.IsAlive(renderer)) return;
            if (renderer.enabled) renderer.enabled = false;
            s_SnowPlanesHidden = true;
        }

        // How far forward the snow box starts: the depth along the gaze of the nearest on-screen room window glass less 0.3 m, or 0 when none.
        internal static float NearestWindowGlassAlongGaze(Camera main)
        {
            if (!ModServices.LiveObjectCheck.IsAlive(main) || WindowPortals.s_WindowPortalOpenings.Count == 0) return 0f;
            Vector3 eye = main.transform.position, gaze = main.transform.forward;
            bool flags = WallCameras.s_WallCamerasActive && WallCameras.s_WallMemberOnScreen.Count == WindowPortals.s_WindowPortalOpenings.Count;
            float nearest = float.MaxValue;
            for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++)
            {
                Vector3 glass = WindowPortals.s_WindowPortalOpenings[index].GlassCenter;
                if (!(flags && WallCameras.s_WallMemberOnScreen[index]))
                {
                    // A window alone on its own camera has no wall flag: its glass's middle decides.
                    Vector3 viewportPoint = main.WorldToViewportPoint(glass);
                    if (viewportPoint.z <= 0f || viewportPoint.x < 0f || viewportPoint.x > 1f || viewportPoint.y < 0f || viewportPoint.y > 1f) continue;
                }
                float depthAlongGaze = NoGarbageMath.Dot(NoGarbageMath.Sub(glass, eye), gaze);   // on the fields (NoGarbageMath.cs)
                if (depthAlongGaze > 0f && depthAlongGaze < nearest) nearest = depthAlongGaze;
            }
            return nearest == float.MaxValue ? 0f : System.Math.Max(0f, nearest - 0.3f);
        }

        internal static void ReleaseParkedRoomFog()
        {
            UnhookParkedSheetFog();
            if (object.ReferenceEquals(s_ParkedFogLayer, null)) return;
            var layer = s_ParkedFogLayer;
            s_ParkedFogLayer = null;
            // Destroyed with its scene: nothing to restore, and the next FPSCamera starts with its own.
            if (layer == null) return;
            try { layer.fog.enabled = s_ParkedFogSavedEnabled; }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[PARK-FOG] The camera's fog could not be switched back on", exception);
            }
        }
    }
}
