using HarmonyLib;
using Il2Cpp;

namespace SeamlessInteriors
{
    // The portal clip must see the field of view that is actually rendered: planes are captured right after vp_FPSCamera.LateUpdate applies the zoom, and the tick uses those of the previous frame.
    [HarmonyPatch(typeof(Il2Cpp.vp_FPSCamera), nameof(Il2Cpp.vp_FPSCamera.LateUpdate))]
    public class PortalFrustumCapturePatch
    {
        public static void Postfix()
        {
            SeamlessInteriorsMod.CaptureMainCameraFrustumLate();
            // The wall cameras need this frame's lens, after the zoom, and the planes just captured.
            SeamlessInteriorsMod.TickWallCameras();
            // The single windows seen from outside, for the same reason and for the eye's place.
            SeamlessInteriorsMod.DrawOutsideInViewsLate();
            // The same for the views into rooms from outside; the mod's tick handed out the slots.
            SeamlessInteriorsMod.TickOutsideInWallCameras();
        }
    }
}
