using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class ParkedCullEye
    {
        // The game culls trees for FPSCamera only, so in a parked room a stand-in eye at the portals' position is used for the cull, with the frustum patches swapped; released when the player is outside.

        private static GameObject s_ParkedCullEyeObject;
        private static Camera s_ParkedCullEyeCamera;
        private static Vector3 s_ParkedCullEyeOffset;

        // What each instance pointed at before it was redirected, keyed by instance id and filled as they are met.
        private static readonly Dictionary<int, RenderObjectInstance> s_ParkedCullEyeInstances = new Dictionary<int, RenderObjectInstance>();
        private static readonly Dictionary<int, Transform> s_ParkedCullEyeSavedTransforms = new Dictionary<int, Transform>();
        private static readonly Dictionary<int, Camera> s_ParkedCullEyeSavedCameras = new Dictionary<int, Camera>();

        // Read by the MainCameraFrustrum patches. Null whenever the stand-in is not in force.
        internal static Camera ParkedCullEyeCamera => s_ParkedCullEyeCamera;

        // A plain managed flag for the patches to test first, since comparing a UnityEngine.Object to null calls into the engine.
        internal static bool ParkedCullEyeInForce;

        // The displacement from the stand-in eye up to the player's real camera. Only meaningful
        // while ParkedCullEyeCamera is not null.
        internal static Vector3 ParkedCullEyeOffset => s_ParkedCullEyeOffset;

        // Release the stand-in eye at the game's exit-to-menu calls, before anything is destroyed, and keep it suspended until the next scene.
        private static bool s_ParkedCullEyeSuspended;

        internal static void SuspendParkedCullEyeForSceneExit()
        {
            s_ParkedCullEyeSuspended = true;
            if (s_ParkedCullEyeObject != null) ReleaseParkedCullEye();
            ParkedWeather.ReleaseParkedRoomFog();
        }

        internal static void ResumeParkedCullEye()
        {
            s_ParkedCullEyeSuspended = false;
        }

        public static void TickParkedCullEye()
        {
            if (s_ParkedCullEyeSuspended)
            {
                if (s_ParkedCullEyeObject != null) ReleaseParkedCullEye();
                return;
            }

            SeamlessInteriorInstance wanted = PlayerLocation.IsPlayerInside ? IndoorState.ResolveOccupiedInstance() : null;
            if (wanted != null && (wanted.Config == null || !wanted.Config.IsParked)) wanted = null;

            Camera main = (wanted == null) ? null : GameManager.GetMainCamera();
            if (wanted == null || main == null)
            {
                if (s_ParkedCullEyeObject != null) ReleaseParkedCullEye();
                return;
            }

            s_ParkedCullEyeOffset = wanted.Config.ParkOffset;

            if (s_ParkedCullEyeObject == null)
            {
                s_ParkedCullEyeObject = new GameObject("SeamlessInteriors_ParkedCullEye");
                // A region unload must not destroy this under the instances still pointing at it.
                // The release below is what removes it.
                Object.DontDestroyOnLoad(s_ParkedCullEyeObject);

                s_ParkedCullEyeCamera = s_ParkedCullEyeObject.AddComponent<Camera>();
                s_ParkedCullEyeCamera.enabled = false;
                s_ParkedCullEyeCamera.CopyFrom(main);
                // CopyFrom also copies render targets, matrices and jitter; the cull needs a plain frustum and this camera must never draw.
                s_ParkedCullEyeCamera.enabled = false;
                s_ParkedCullEyeCamera.targetTexture = null;
                s_ParkedCullEyeCamera.ResetProjectionMatrix();
                s_ParkedCullEyeCamera.ResetCullingMatrix();

                if (SeamlessInteriorsMod.s_PrefVerboseLogging != null && SeamlessInteriorsMod.s_PrefVerboseLogging.Value)
                    ModLogger.Info($"[PARK-EYE] Player is inside a room kept {s_ParkedCullEyeOffset.magnitude:F0} m above its building: a stand-in viewpoint was set up at ground level so trees and rocks show correctly in the view out of the windows.");
            }

            SyncParkedCullEye(main);
            ParkedCullEyeInForce = true;

            var instances = RenderObjectInstance.s_RenderObjectInstanceList;
            if (instances == null) return;

            int eyeId = s_ParkedCullEyeCamera.GetInstanceID();
            for (int index = 0; index < instances.Count; index++)
            {
                var roi = instances[index];
                if (roi == null) continue;

                var current = roi.m_CameraComponent;
                if (current != null && current.GetInstanceID() == eyeId) continue;

                int unityId = roi.GetInstanceID();
                if (!s_ParkedCullEyeInstances.ContainsKey(unityId))
                {
                    s_ParkedCullEyeInstances[unityId] = roi;
                    s_ParkedCullEyeSavedTransforms[unityId] = roi.m_Camera;
                    s_ParkedCullEyeSavedCameras[unityId] = roi.m_CameraComponent;
                }

                roi.m_Camera = s_ParkedCullEyeObject.transform;
                roi.m_CameraComponent = s_ParkedCullEyeCamera;
            }
        }

        // Called from the tick and from the frustum patches, since the game moves FPSCamera late in the frame.
        internal static void SyncParkedCullEye(Camera main)
        {
            if (s_ParkedCullEyeObject == null || s_ParkedCullEyeCamera == null || main == null) return;

            Transform source = main.transform;
            s_ParkedCullEyeObject.transform.SetPositionAndRotation(source.position - s_ParkedCullEyeOffset, source.rotation);
            s_ParkedCullEyeCamera.fieldOfView = main.fieldOfView;
            s_ParkedCullEyeCamera.aspect = main.aspect;
            // The far plane follows FPSCamera's, which the game changes with the weather.
            if (s_ParkedCullEyeCamera.farClipPlane != main.farClipPlane) s_ParkedCullEyeCamera.farClipPlane = main.farClipPlane;
            if (s_ParkedCullEyeCamera.nearClipPlane != main.nearClipPlane) s_ParkedCullEyeCamera.nearClipPlane = main.nearClipPlane;
            if (s_ParkedCullEyeCamera.enabled) s_ParkedCullEyeCamera.enabled = false;
        }

        // Each step stands alone, for the reason TeardownOutsideInPortals gives: one failure must
        // not leave an instance pointing at a camera that is about to be destroyed.
        private static void ReleaseParkedCullEye()
        {
            // Out of force first, so the frustum patches stop swapping before anything is restored.
            ParkedCullEyeInForce = false;
            Camera eye = s_ParkedCullEyeCamera;
            s_ParkedCullEyeCamera = null;

            Camera main = GameManager.GetMainCamera();

            foreach (var pair in s_ParkedCullEyeInstances)
            {
                var roi = pair.Value;
                // Unity's overloaded == is what detects an instance destroyed with its scene.
                if (roi == null) continue;

                try
                {
                    Transform savedTransform;
                    Camera savedCamera;
                    s_ParkedCullEyeSavedTransforms.TryGetValue(pair.Key, out savedTransform);
                    s_ParkedCullEyeSavedCameras.TryGetValue(pair.Key, out savedCamera);

                    // Whatever was saved may itself be gone by now. The real camera is the only
                    // safe thing to fall back to; the stand-in is about to be destroyed.
                    if (savedCamera == null) savedCamera = main;
                    if (savedTransform == null && savedCamera != null) savedTransform = savedCamera.transform;

                    roi.m_Camera = savedTransform;
                    roi.m_CameraComponent = savedCamera;
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce("[PARK-EYE] One object's camera could not be restored", exception);
                }
            }

            s_ParkedCullEyeInstances.Clear();
            s_ParkedCullEyeSavedTransforms.Clear();
            s_ParkedCullEyeSavedCameras.Clear();

            if (s_ParkedCullEyeObject != null) Object.Destroy(s_ParkedCullEyeObject);
            s_ParkedCullEyeObject = null;

            if (eye != null && SeamlessInteriorsMod.s_PrefVerboseLogging != null && SeamlessInteriorsMod.s_PrefVerboseLogging.Value)
                ModLogger.Info("[PARK-EYE] Stand-in viewpoint removed; the game decides what to draw from the player's own camera again.");
        }
    }
}
