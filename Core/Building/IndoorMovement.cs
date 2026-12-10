using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class IndoorMovement
    {
        // Indoor player capsule: a vanilla interior gives a 0.3 m capsule and 60 degree slope limit, so clones use it instead of the outdoor 0.5 m / 45 degrees.

        private static bool s_IndoorCapsuleApplied;
        private static bool s_ReportedIndoorCapsule;
        private static CharacterController s_PlayerCapsule;

        // Checked every frame inside, because a ForceOutdoorEnvironment (a clone build) puts the outdoor capsule back.
        internal static void TickIndoorPlayerCapsule()
        {
            bool inside = PlayerLocation.PlayerInteriorId != null;
            if (!inside && !s_IndoorCapsuleApplied) return;

            GlobalParameters globalParameters = GameManager.GetGlobalParameters();
            PlayerMovement movement = GameManager.GetPlayerMovementComponent();
            CharacterController capsule = GetPlayerCapsule();
            if (globalParameters == null || movement == null || capsule == null) return;

            // On leaving, the values the scene's own Start set.
            bool indoorValues = inside;
            if (!inside)
            {
                Weather weather = GameManager.GetWeatherComponent();
                indoorValues = weather != null && weather.IsIndoorScene();
            }

            float radius = indoorValues ? globalParameters.m_PlayerRadiusIndoors : globalParameters.m_PlayerRadiusOutdoors;
            float slope = indoorValues ? movement.m_MaxSlopeIndoors : movement.m_MaxSlopeOutdoors;
            if (capsule.radius != radius) capsule.radius = radius;
            if (capsule.slopeLimit != slope) capsule.slopeLimit = slope;

            if (inside == s_IndoorCapsuleApplied) return;
            s_IndoorCapsuleApplied = inside;
            SwapNearPlaneDefault(globalParameters, indoorValues);

            if (!s_ReportedIndoorCapsule || ModLogger.IsVerbose)
            {
                s_ReportedIndoorCapsule = true;
                ModLogger.Info($"[INDOOR-MOVEMENT] Player capsule set to {(inside ? "indoor" : "outdoor")} values: radius {radius}, slope limit {slope}");
            }
        }

        private static CharacterController GetPlayerCapsule()
        {
            if (s_PlayerCapsule == null)
            {
                GameObject player = GameManager.GetPlayerObject();
                s_PlayerCapsule = player != null ? player.GetComponent<CharacterController>() : null;
            }
            return s_PlayerCapsule;
        }

        // The camera's near plane follows the smaller capsule as in a vanilla interior.
        // Only the other environment's default is swapped, so an active SetNearPlaneOverride stays.
        private static void SwapNearPlaneDefault(GlobalParameters globalParameters, bool indoor)
        {
            vp_FPSCamera camera = GameManager.GetVpFPSCamera();
            if (camera == null) return;

            float from = indoor ? globalParameters.m_NearClipPlaneOutdoors : globalParameters.m_NearClipPlaneIndoors;
            float end = indoor ? globalParameters.m_NearClipPlaneIndoors : globalParameters.m_NearClipPlaneOutdoors;
            if (Mathf.Approximately(camera.m_NearClipPlane, from)) camera.m_NearClipPlane = end;
        }
    }
}
