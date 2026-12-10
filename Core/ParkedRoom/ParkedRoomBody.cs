using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class ParkedRoomBody
    {
        // Gives the player the game's indoor body (capsule radius, slope limit and near clip) in a parked room, and hands back only what this code set.

        private static bool s_ParkedRoomBodyInForce = false;
        private static bool s_ParkedRoomBodyFaulted = false;

        public static void TickParkedRoomBody()
        {
            if (s_ParkedRoomBodyFaulted) return;
            try
            {
                SeamlessInteriorInstance wanted = SeamlessInteriorsMod.s_IsPlayerInsideClone ? SeamlessInteriorsMod.ResolveOccupiedInstance() : null;
                if (wanted != null && (wanted.Config == null || !wanted.Config.IsParked)) wanted = null;

                // Almost every tick outdoors: nothing in force and nothing wanted.
                if (wanted == null && !s_ParkedRoomBodyInForce) return;

                Transform player = GameManager.GetPlayerTransform();
                GlobalParameters parameters = GameManager.GetGlobalParameters();
                PlayerMovement movement = GameManager.GetPlayerMovementComponent();
                if (player == null || parameters == null || movement == null) return;
                CharacterController body = player.GetComponent<CharacterController>();
                if (body == null) return;

                bool indoors = wanted != null;
                float radius = indoors ? parameters.m_PlayerRadiusIndoors : parameters.m_PlayerRadiusOutdoors;
                float slope = indoors ? movement.m_MaxSlopeIndoors : movement.m_MaxSlopeOutdoors;

                // A parameter nobody filled in must not collapse the body to a line.
                if (radius < 0.05f || slope < 1f) return;

                bool moved = !Mathf.Approximately(body.radius, radius) || !Mathf.Approximately(body.slopeLimit, slope);
                if (moved)
                {
                    float oldRadius = body.radius, oldSlope = body.slopeLimit;
                    body.radius = radius;
                    body.slopeLimit = slope;
                    // Once per change of state, not per tick: the second pass finds nothing moved.
                    if (indoors != s_ParkedRoomBodyInForce)
                        ModLogger.Info($"[PARKED-BODY] The player's body was set to the game's {(indoors ? "indoor" : "outdoor")} size: width {oldRadius * 200f:F0} -> {radius * 200f:F0} cm, slope limit {oldSlope:F0} -> {slope:F0} degrees.");
                }

                vp_FPSCamera eye = GameManager.GetVpFPSCamera();
                float nearIn = parameters.m_NearClipPlaneIndoors, nearOut = parameters.m_NearClipPlaneOutdoors;
                if (eye != null && nearIn > 0.001f && nearOut > 0.001f)
                {
                    float nearNow = eye.GetNearPlaneOverride();
                    float nearFrom = indoors ? nearOut : nearIn, nearTo = indoors ? nearIn : nearOut;
                    if (Mathf.Abs(nearNow - nearFrom) < 0.0005f && Mathf.Abs(nearNow - nearTo) > 0.0005f)
                    {
                        eye.SetNearPlaneOverride(nearTo);
                        ModLogger.Info($"[PARKED-BODY] The camera's near clip was set to the game's {(indoors ? "indoor" : "outdoor")} value: {nearFrom:F2} -> {nearTo:F2} m.");
                    }
                }

                s_ParkedRoomBodyInForce = indoors;
            }
            catch (System.Exception exception)
            {
                s_ParkedRoomBodyFaulted = true;
                ModLogger.ErrorOnce("[PARKED-BODY] The player's indoor body could not be set, and will not be tried again this session", exception);
            }
        }
    }
}
