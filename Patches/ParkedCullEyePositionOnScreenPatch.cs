using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Wildlife and anything else asking whether a position is on screen: Utils.PositionIsOnscreen is asked about (pos + ParkOffset) with the real camera, which is the same as asking the stand-in eye about pos.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.PositionIsOnscreen), new System.Type[] { typeof(Vector3), typeof(float) })]
    public class ParkedCullEyePositionOnScreenPatch
    {
        public static void Prefix(ref Vector3 pos)
        {
            if (!ParkedCullEye.ParkedCullEyeInForce) return;
            pos += ParkedCullEye.ParkedCullEyeOffset;
        }
    }
}
