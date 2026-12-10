using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.MainCameraFrustrum), nameof(Il2Cpp.MainCameraFrustrum.RecalculateFrustumPlanes),
        new System.Type[] { typeof(Camera), typeof(Il2CppStructArray<Plane>), typeof(float) },
        new ArgumentType[] { ArgumentType.Normal, ArgumentType.Ref, ArgumentType.Normal })]
    public class ParkedCullEyeFrustumPlanesPatch
    {
        public static void Prefix(ref Camera c)
        {
            ParkedCullEyeSwap.Apply(ref c);
        }
    }
}
