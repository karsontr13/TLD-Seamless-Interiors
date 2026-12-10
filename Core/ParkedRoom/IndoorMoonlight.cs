using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class IndoorMoonlight
    {
        // The moonlight through a room's windows is dimmed for the player's own cameras only: lowered in onPreCull, put back in onPostRender.
        // The window cameras draw the outdoors and keep the moon's full strength.

        // The intensity is read and written straight in the engine, resolved once, because the property calls leave garbage every frame.
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate float LightFloatGetter(System.IntPtr light);
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void LightFloatSetter(System.IntPtr light, float value);

        private static Camera.CameraCallback s_IndoorMoonlightPreCull, s_IndoorMoonlightPostRender;
        private static bool s_IndoorMoonlightHooked, s_IndoorMoonlightDimmed, s_IndoorMoonlightFaulted;
        private static Light s_IndoorMoonlight;
        private static float s_IndoorMoonlightOutdoorIntensity;

        internal static void BeginIndoorMoonlight()
        {
            EndIndoorMoonlight();
            if (s_IndoorMoonlightFaulted) return;
            try
            {
                var weatherSystem = GameManager.GetUniStorm();
                s_IndoorMoonlight = weatherSystem != null ? weatherSystem.m_MoonLight : null;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INDOOR-MOONLIGHT] BeginIndoorMoonlight failed", exception); s_IndoorMoonlight = null; }
            if (!ModServices.LiveObjectCheck.IsAlive(s_IndoorMoonlight)) { s_IndoorMoonlight = null; return; }

            if (s_IndoorMoonlightPreCull == null)
            {
                s_IndoorMoonlightPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnIndoorMoonlightPreCull));
                s_IndoorMoonlightPostRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnIndoorMoonlightPostRender));
            }
            Camera.onPreCull += s_IndoorMoonlightPreCull;
            Camera.onPostRender += s_IndoorMoonlightPostRender;
            s_IndoorMoonlightHooked = true;
        }

        internal static void EndIndoorMoonlight()
        {
            if (s_IndoorMoonlightHooked)
            {
                Camera.onPreCull -= s_IndoorMoonlightPreCull;
                Camera.onPostRender -= s_IndoorMoonlightPostRender;
                s_IndoorMoonlightHooked = false;
            }
            RestoreIndoorMoonlight();
            s_IndoorMoonlight = null;
        }

        private static void OnIndoorMoonlightPreCull(Camera camera)
        {
            try
            {
                // A window camera draws the outdoors: it gets the moon at full strength.
                if (ParkedRoomShadow.IsWindowPortalCamera(camera)) { RestoreIndoorMoonlight(); return; }
                if (s_IndoorMoonlightDimmed || !ModServices.LiveObjectCheck.IsAlive(s_IndoorMoonlight)) return;
                float share = SeamlessInteriorsMod.IndoorMoonlightShare;
                if (share >= 1f) return;
                s_IndoorMoonlightOutdoorIntensity = GetLightIntensityDirect(s_IndoorMoonlight);
                SetLightIntensityDirect(s_IndoorMoonlight, s_IndoorMoonlightOutdoorIntensity * share);
                s_IndoorMoonlightDimmed = true;
            }
            catch (System.Exception exception) { FaultIndoorMoonlight(exception); }
        }

        private static void OnIndoorMoonlightPostRender(Camera camera)
        {
            try { RestoreIndoorMoonlight(); }
            catch (System.Exception exception) { FaultIndoorMoonlight(exception); }
        }

        // Also called at the top of every portal tick, so the game's own lighting code never reads the dimmed value.
        internal static void RestoreIndoorMoonlight()
        {
            if (!s_IndoorMoonlightDimmed) return;
            s_IndoorMoonlightDimmed = false;
            if (ModServices.LiveObjectCheck.IsAlive(s_IndoorMoonlight)) SetLightIntensityDirect(s_IndoorMoonlight, s_IndoorMoonlightOutdoorIntensity);
        }

        private static LightFloatGetter s_GetLightIntensityNative;
        private static LightFloatSetter s_SetLightIntensityNative;
        private static bool s_LightIntensityCallsResolved;

        private static void ResolveLightIntensityCalls()
        {
            if (s_LightIntensityCallsResolved) return;
            s_LightIntensityCallsResolved = true;
            try { s_GetLightIntensityNative = Il2CppInterop.Runtime.IL2CPP.ResolveICall<LightFloatGetter>("UnityEngine.Light::get_intensity"); } catch (System.Exception exception) { ModLogger.ErrorOnce("[INDOOR-MOONLIGHT] ResolveLightIntensityCalls failed", exception); s_GetLightIntensityNative = null; }
            try { s_SetLightIntensityNative = Il2CppInterop.Runtime.IL2CPP.ResolveICall<LightFloatSetter>("UnityEngine.Light::set_intensity"); } catch (System.Exception exception) { ModLogger.ErrorOnce("[INDOOR-MOONLIGHT] ResolveLightIntensityCalls failed", exception); s_SetLightIntensityNative = null; }
        }

        private static float GetLightIntensityDirect(Light light)
        {
            ResolveLightIntensityCalls();
            return s_GetLightIntensityNative != null ? s_GetLightIntensityNative(light.Pointer) : light.intensity;
        }

        private static void SetLightIntensityDirect(Light light, float intensity)
        {
            ResolveLightIntensityCalls();
            if (s_SetLightIntensityNative != null) s_SetLightIntensityNative(light.Pointer, intensity);
            else light.intensity = intensity;
        }

        // Off first, said once, and never tried again this session: a callback that throws does so for every camera of every frame.
        private static void FaultIndoorMoonlight(System.Exception exception)
        {
            if (s_IndoorMoonlightFaulted) return;
            s_IndoorMoonlightFaulted = true;
            try { EndIndoorMoonlight(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[INDOOR-MOONLIGHT] EndIndoorMoonlight failed", cleanupException); }
            ModLogger.Warning($"[INDOOR-MOONLIGHT] Dimming the moonlight inside rooms failed and is switched off until the game is restarted: {exception.Message}");
        }
    }
}
