using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    // Decals are culled against MainCameraFrustrum's planes, which in a parked room are the stand-in eye's on the ground, so every decal
    // in the room was skipped. While the decal buffer is built, the planes are the player's own camera's; the eye's are put back after.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.DynamicDecalsManager), nameof(Il2Cpp.DynamicDecalsManager.PrepareCommandBuffer))]
    public class ParkedCullEyeDecalPlanesPatch
    {
        private const int FRUSTUM_PLANE_COUNT = 6;
        private static readonly Plane[] s_StandInEyePlanes = new Plane[FRUSTUM_PLANE_COUNT];
        private static bool s_PlanesSwapped;

        public static void Prefix(Camera __0)
        {
            s_PlanesSwapped = false;
            if (!SeamlessInteriorsMod.ParkedCullEyeInForce || (object)__0 == null) return;
            Il2CppStructArray<Plane> planes = MainCameraFrustrum.m_CapturePlanes;
            if (planes == null || planes.Length != FRUSTUM_PLANE_COUNT) return;
            for (int index = 0; index < FRUSTUM_PLANE_COUNT; index++) s_StandInEyePlanes[index] = planes[index];
            GeometryUtility.CalculateFrustumPlanes(__0, planes);
            s_PlanesSwapped = true;
        }

        public static void Postfix()
        {
            if (!s_PlanesSwapped) return;
            s_PlanesSwapped = false;
            Il2CppStructArray<Plane> planes = MainCameraFrustrum.m_CapturePlanes;
            if (planes == null || planes.Length != FRUSTUM_PLANE_COUNT) return;
            for (int index = 0; index < FRUSTUM_PLANE_COUNT; index++) planes[index] = s_StandInEyePlanes[index];
        }
    }
}
