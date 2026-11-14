using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.WeatherParticle;
using UnityEngine;

namespace SeamlessInteriors
{
    // The game's snow lives in a box in front of the player's eye (WeatherParticleManager.m_Common); while the stand-in eye is in force the box is moved by -ParkOffset before each job is scheduled, guarded so the shift is applied once per frame.
    internal static class ParkedSnowBoxShift
    {
        internal static void Apply(WeatherParticleManager manager)
        {
            if (!SeamlessInteriorsMod.ParkedCullEyeInForce || manager == null) return;

            Camera main = GameManager.GetMainCamera();
            if (main == null) return;

            CommonVars common = manager.m_Common;
            if ((common.m_CamPos - main.transform.position).sqrMagnitude > 1f) return;

            Vector3 shiftOffset = -SeamlessInteriorsMod.ParkedCullEyeOffset;
            common.m_CamPos += shiftOffset;
            Matrix4x4 cameraMatrix = common.m_CameraMat;
            cameraMatrix.m03 += shiftOffset.x; cameraMatrix.m13 += shiftOffset.y; cameraMatrix.m23 += shiftOffset.z;
            // And pushed forward to the glass: the box starts at the nearest on-screen window glass (less 0.3 m), since a parked room shows no snow indoors.
            float push = SeamlessInteriorsMod.NearestWindowGlassAlongGaze(main);
            if (push > 0f)
            {
                Vector3 axis = new Vector3(cameraMatrix.m02, cameraMatrix.m12, cameraMatrix.m22).normalized;
                cameraMatrix.m03 += axis.x * push; cameraMatrix.m13 += axis.y * push; cameraMatrix.m23 += axis.z * push;
            }
            common.m_CameraMat = cameraMatrix;
            common.m_CameraInvMat = cameraMatrix.inverse;
            manager.m_Common = common;
        }
    }

    [HarmonyPatch(typeof(WeatherParticleManager), "ScheduleFallingSnowParticleJobs")]
    public class ParkedSnowBoxFallingPatch
    {
        public static void Prefix(WeatherParticleManager __instance) { ParkedSnowBoxShift.Apply(__instance); }
    }

    [HarmonyPatch(typeof(WeatherParticleManager), "ScheduleBlowingSnowParticleJobs")]
    public class ParkedSnowBoxBlowingPatch
    {
        public static void Prefix(WeatherParticleManager __instance) { ParkedSnowBoxShift.Apply(__instance); }
    }
}
