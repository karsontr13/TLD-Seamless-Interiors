using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class ParkedViewDistance
    {
        private readonly LiveObjectCheck liveObjectCheck;

        internal ParkedViewDistance(LiveObjectCheck liveObjectCheck)
        {
            this.liveObjectCheck = liveObjectCheck;
        }

        // In a parked room the window cameras draw the outside, so the player's camera draws only as far as the room reaches.
        // Set in Camera.onPreCull and put back in onPostRender: the window cameras and the cull eye copy the player's camera.
        private const float PARKED_VIEW_SHORTEST_DISTANCE = 60f;
        private const float PARKED_VIEW_ROOM_MARGIN = 10f;
        private const int CAMERA_LAYER_COUNT = 32;

        private Camera.CameraCallback s_ParkedViewPreCull, s_ParkedViewPostRender;
        private bool s_ParkedViewHooked, s_ParkedViewLimited, s_ParkedViewFaulted;
        private Camera s_ParkedViewCamera;
        private float s_ParkedViewDistance;
        private Il2CppStructArray<float> s_ParkedViewLimits, s_ParkedViewOwnLimits;
        private bool s_ParkedViewOwnSpherical;

        internal void BeginLimitingParkedViewDistance(SeamlessInteriorInstance instance)
        {
            EndLimitingParkedViewDistance();
            if (s_ParkedViewFaulted || instance == null || instance.MasterInterior == null || instance.Config == null || !instance.Config.IsParked) return;
            Camera main = GameManager.GetMainCamera();
            if (main == null) return;

            float roomReach;
            if (!TryMeasureRoomReach(instance.MasterInterior, out roomReach)) return;
            s_ParkedViewCamera = main;
            s_ParkedViewDistance = Mathf.Max(PARKED_VIEW_SHORTEST_DISTANCE, roomReach + PARKED_VIEW_ROOM_MARGIN);
            if (s_ParkedViewLimits == null) s_ParkedViewLimits = new Il2CppStructArray<float>((long)CAMERA_LAYER_COUNT);
            for (int layer = 0; layer < CAMERA_LAYER_COUNT; layer++) s_ParkedViewLimits[layer] = s_ParkedViewDistance;

            if (s_ParkedViewPreCull == null)
            {
                s_ParkedViewPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnParkedViewPreCull));
                s_ParkedViewPostRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnParkedViewPostRender));
            }
            Camera.onPreCull += s_ParkedViewPreCull;
            Camera.onPostRender += s_ParkedViewPostRender;
            s_ParkedViewHooked = true;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PARKED-VIEW] {instance.Config.ResolvedInstanceId}: the player's camera draws {s_ParkedViewDistance:F0} m while in this room, which is {roomReach:F0} m corner to corner.");
        }

        // Corner to corner of everything drawn in the room: no two points of it are farther apart.
        private static bool TryMeasureRoomReach(GameObject room, out float roomReach)
        {
            roomReach = 0f;
            bool any = false;
            Bounds roomBounds = new Bounds();
            foreach (var meshRenderer in room.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (meshRenderer == null || !meshRenderer.enabled) continue;
                if (!any) { roomBounds = meshRenderer.bounds; any = true; }
                else roomBounds.Encapsulate(meshRenderer.bounds);
            }
            if (any) roomReach = roomBounds.size.magnitude;
            return any;
        }

        internal void EndLimitingParkedViewDistance()
        {
            if (s_ParkedViewHooked)
            {
                Camera.onPreCull -= s_ParkedViewPreCull;
                Camera.onPostRender -= s_ParkedViewPostRender;
                s_ParkedViewHooked = false;
            }
            RestoreParkedViewDistance();
            s_ParkedViewCamera = null;
        }

        private bool IsParkedViewCamera(Camera camera)
        {
            // By native object, as IsWindowPortalCamera does: "== null" and GetInstanceID leave garbage.
            return liveObjectCheck.IsAlive(camera) && liveObjectCheck.IsAlive(s_ParkedViewCamera) && camera.Pointer == s_ParkedViewCamera.Pointer;
        }

        private void OnParkedViewPreCull(Camera camera)
        {
            try
            {
                if (s_ParkedViewLimited || !IsParkedViewCamera(camera)) return;
                // The camera's own limits are read once: reading them allocates.
                if (s_ParkedViewOwnLimits == null)
                {
                    s_ParkedViewOwnLimits = camera.layerCullDistances;
                    s_ParkedViewOwnSpherical = camera.layerCullSpherical;
                }
                camera.layerCullDistances = s_ParkedViewLimits;
                camera.layerCullSpherical = true;
                s_ParkedViewLimited = true;
            }
            catch (System.Exception exception) { FaultParkedViewDistance(exception); }
        }

        private void OnParkedViewPostRender(Camera camera)
        {
            try
            {
                if (!s_ParkedViewLimited || !IsParkedViewCamera(camera)) return;
                RestoreParkedViewDistance();
            }
            catch (System.Exception exception) { FaultParkedViewDistance(exception); }
        }

        // Also called at the top of every portal tick, for a frame whose post-render callback never came.
        internal void RestoreParkedViewDistance()
        {
            if (!s_ParkedViewLimited) return;
            s_ParkedViewLimited = false;
            if (!liveObjectCheck.IsAlive(s_ParkedViewCamera)) return;
            s_ParkedViewCamera.layerCullDistances = s_ParkedViewOwnLimits;
            s_ParkedViewCamera.layerCullSpherical = s_ParkedViewOwnSpherical;
        }

        private void FaultParkedViewDistance(System.Exception exception)
        {
            s_ParkedViewFaulted = true;
            try { EndLimitingParkedViewDistance(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[PARKED-VIEW] EndLimitingParkedViewDistance failed", cleanupException); }
            ModLogger.Warning($"[PARKED-VIEW] Turned off after an error: {exception.Message}");
        }
    }
}
