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
}
