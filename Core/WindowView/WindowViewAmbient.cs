using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowViewAmbient
    {
        // The view out of a window is lit by the outdoors in either interior lighting mode: the outdoor ambient is put in force in onPreCull for window cameras and the room's restored in onPostRender.

        private static Camera.CameraCallback s_ViewAmbientPreCull;
        private static Camera.CameraCallback s_ViewAmbientPostRender;
        private static bool s_ViewAmbientHooked;
        private static bool s_ViewAmbientFaulted;

        internal static void BeginWindowViewAmbient()
        {
            EndWindowViewAmbient();
            if (s_ViewAmbientFaulted) return;

            if (s_ViewAmbientPreCull == null)
            {
                s_ViewAmbientPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnViewAmbientPreCull));
                s_ViewAmbientPostRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnViewAmbientPostRender));
            }
            Camera.onPreCull += s_ViewAmbientPreCull;
            Camera.onPostRender += s_ViewAmbientPostRender;
            s_ViewAmbientHooked = true;
        }

        internal static void EndWindowViewAmbient()
        {
            if (s_ViewAmbientHooked)
            {
                Camera.onPreCull -= s_ViewAmbientPreCull;
                Camera.onPostRender -= s_ViewAmbientPostRender;
                s_ViewAmbientHooked = false;
            }
            RestoreWindowViewAmbient();
        }

        private static void OnViewAmbientPreCull(Camera camera)
        {
            try
            {
                if (!ParkedRoomShadow.IsWindowPortalCamera(camera)) return;
                ClonedInteriorLightingGuard.BeginExteriorAmbientForViewOut();
            }
            catch (System.Exception exception) { FaultWindowViewAmbient(exception); }
        }

        private static void OnViewAmbientPostRender(Camera camera)
        {
            try
            {
                if (!ParkedRoomShadow.IsWindowPortalCamera(camera)) return;
                ClonedInteriorLightingGuard.EndExteriorAmbientForViewOut();
            }
            catch (System.Exception exception) { FaultWindowViewAmbient(exception); }
        }

        // Also called at the top of every portal tick: a camera switched off between its two
        // callbacks must not leave the room on the outdoor ambient in the player's own view.
        internal static void RestoreWindowViewAmbient()
        {
            ClonedInteriorLightingGuard.EndExteriorAmbientForViewOut();
        }

        // Off first, said once, and never tried again this session: a callback that throws does
        // so for every camera of every frame.
        private static void FaultWindowViewAmbient(System.Exception exception)
        {
            if (s_ViewAmbientFaulted) return;
            s_ViewAmbientFaulted = true;
            try { EndWindowViewAmbient(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-AMBIENT] EndWindowViewAmbient failed", cleanupException); }
            ModLogger.Warning($"[WINDOW-AMBIENT] Giving the window views the outdoor ambient light failed and is switched off until the game is restarted: {exception.Message}");
        }
    }
}
