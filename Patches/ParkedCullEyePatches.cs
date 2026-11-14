using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    // The second half of the parked cull eye (see ParkedCullEye.cs): swaps the camera argument of the frustum methods, whose planes and shadow-volume corners do not come from the redirected camera fields; the prefixes do nothing unless the stand-in eye is in force.
    internal static class ParkedCullEyeSwap
    {
        internal static void Apply(ref Camera camera)
        {
            if (!SeamlessInteriorsMod.ParkedCullEyeInForce) return;

            Camera eye = SeamlessInteriorsMod.ParkedCullEyeCamera;
            if (eye == null || camera == null) return;

            Camera main = GameManager.GetMainCamera();
            if (main == null) return;

            // The Camera handed to a patch is a fresh wrapper every call, so identity is compared by instance id; anything not the player's camera is left alone.
            if (camera.GetInstanceID() != main.GetInstanceID()) return;

            // Bring the stand-in up to date at the moment the game asks for the frustum, since the game moves FPSCamera late in the frame.
            SeamlessInteriorsMod.SyncParkedCullEye(main);
            camera = eye;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.MainCameraFrustrum), nameof(Il2Cpp.MainCameraFrustrum.RecalculateFrustumPlanes), new System.Type[] { typeof(Camera) })]
    public class ParkedCullEyeCapturePlanesPatch
    {
        public static void Prefix(ref Camera c)
        {
            ParkedCullEyeSwap.Apply(ref c);
        }
    }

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

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.MainCameraFrustrum), nameof(Il2Cpp.MainCameraFrustrum.RecalculateFrustumCorners),
        new System.Type[] { typeof(Camera), typeof(Il2CppStructArray<Vector3>), typeof(float) },
        new ArgumentType[] { ArgumentType.Normal, ArgumentType.Ref, ArgumentType.Normal })]
    public class ParkedCullEyeFrustumCornersPatch
    {
        public static void Prefix(ref Camera c)
        {
            ParkedCullEyeSwap.Apply(ref c);
        }
    }

    // Leaving for the main menu: the stand-in eye is let go before the scene starts coming down, on both of the game's routes to the menu.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.DoExitToMainMenu))]
    public class ParkedCullEyeExitToMenuPatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.SuspendParkedCullEyeForSceneExit();
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GameManager), nameof(Il2Cpp.GameManager.LoadMainMenu))]
    public class ParkedCullEyeLoadMainMenuPatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.SuspendParkedCullEyeForSceneExit();
        }
    }

    // Wildlife and anything else asking whether a position is on screen: Utils.PositionIsOnscreen is asked about (pos + ParkOffset) with the real camera, which is the same as asking the stand-in eye about pos.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.PositionIsOnscreen), new System.Type[] { typeof(Vector3), typeof(float) })]
    public class ParkedCullEyePositionOnScreenPatch
    {
        public static void Prefix(ref Vector3 pos)
        {
            if (!SeamlessInteriorsMod.ParkedCullEyeInForce) return;
            pos += SeamlessInteriorsMod.ParkedCullEyeOffset;
        }
    }
}
