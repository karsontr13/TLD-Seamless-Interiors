using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    internal sealed class OutsideInDecals
    {
        private readonly LiveObjectCheck liveObjectCheck;

        internal OutsideInDecals(LiveObjectCheck liveObjectCheck)
        {
            this.liveObjectCheck = liveObjectCheck;
        }

        // The game builds its decal buffer for the player's camera only, so a view into a room showed no spray paint.
        // Each view camera gets a buffer of its own, filled by the game's own decal drawing just before the view is drawn.

        private const int DECAL_FRUSTUM_PLANE_COUNT = 6;
        private readonly Plane[] s_DecalPlayerPlanes = new Plane[DECAL_FRUSTUM_PLANE_COUNT];
        private CommandBuffer[] s_OutsideInDecalBuffers = new CommandBuffer[0];
        private System.IntPtr[] s_OutsideInDecalBufferCameras = new System.IntPtr[0];
        private bool[] s_OutsideInDecalBufferEmpty = new bool[0];
        private bool s_OutsideInDecalsFaulted;

        internal void DrawDecalsForViewIn(Camera camera, int slot)
        {
            if (s_OutsideInDecalsFaulted || !liveObjectCheck.IsAlive(camera)) return;
            try
            {
                FillViewDecalBuffer(camera, slot);
            }
            catch (System.Exception exception)
            {
                s_OutsideInDecalsFaulted = true;
                ModLogger.ErrorOnce("[VIEW-IN-DECALS] Drawing spray paint in the views into rooms failed and is switched off until the game is restarted", exception);
            }
        }

        // Fills the view camera's buffer with the game's decals, or empties it when there are none.
        private void FillViewDecalBuffer(Camera camera, int slot)
        {
            var decalsManager = GameManager.GetDynamicDecalsManager();
            if (!liveObjectCheck.IsAlive(decalsManager)) return;
            CommandBuffer buffer = OutsideInDecalBufferFor(camera, slot);

            var staticDecals = decalsManager.m_StaticDecals;
            var dynamicDecals = decalsManager.m_DynamicDecalProjectors;
            var fadingDecals = decalsManager.m_FadingDecalProjectors;
            int decalCount = (staticDecals != null ? staticDecals.Count : 0) + (dynamicDecals != null ? dynamicDecals.Count : 0) + (fadingDecals != null ? fadingDecals.Count : 0);
            if (decalCount == 0)
            {
                if (!s_OutsideInDecalBufferEmpty[slot]) { buffer.Clear(); s_OutsideInDecalBufferEmpty[slot] = true; }
                return;
            }

            Il2CppStructArray<Plane> planes = MainCameraFrustrum.m_CapturePlanes;
            if (planes == null || planes.Length != DECAL_FRUSTUM_PLANE_COUNT) return;
            CommandBuffer playerBuffer = decalsManager.m_MainCamCommandBuffer;
            for (int index = 0; index < DECAL_FRUSTUM_PLANE_COUNT; index++) s_DecalPlayerPlanes[index] = planes[index];
            try
            {
                // The game culls each decal against these planes and writes into this buffer: both are this view's for the call.
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
                decalsManager.m_MainCamCommandBuffer = buffer;
                buffer.Clear();
                int renderedCount = 0;
                if (staticDecals != null) renderedCount = decalsManager.RenderStaticScreenSpaceDecals(camera, staticDecals, renderedCount);
                if (dynamicDecals != null) renderedCount = decalsManager.RenderDynamicScreenSpaceDecals(camera, dynamicDecals, renderedCount);
                if (fadingDecals != null) renderedCount = decalsManager.RenderDynamicScreenSpaceDecals(camera, fadingDecals, renderedCount);
                // The first decal drawn takes a copy of the normals; the game lets it go the same way after its own decals.
                if (renderedCount > 0) buffer.ReleaseTemporaryRT(decalsManager.m_NormalsId);
                s_OutsideInDecalBufferEmpty[slot] = renderedCount == 0;
            }
            finally
            {
                decalsManager.m_MainCamCommandBuffer = playerBuffer;
                for (int index = 0; index < DECAL_FRUSTUM_PLANE_COUNT; index++) planes[index] = s_DecalPlayerPlanes[index];
            }
        }

        // The slot's buffer, added to its camera before the lighting like the game's own; a camera made anew gets it again.
        private CommandBuffer OutsideInDecalBufferFor(Camera camera, int slot)
        {
            if (slot >= s_OutsideInDecalBuffers.Length)
            {
                System.Array.Resize(ref s_OutsideInDecalBuffers, slot + 1);
                System.Array.Resize(ref s_OutsideInDecalBufferCameras, slot + 1);
                System.Array.Resize(ref s_OutsideInDecalBufferEmpty, slot + 1);
            }
            if (s_OutsideInDecalBuffers[slot] == null)
            {
                s_OutsideInDecalBuffers[slot] = new CommandBuffer();
                s_OutsideInDecalBuffers[slot].name = "SI_ViewInDecals" + slot;
                s_OutsideInDecalBufferEmpty[slot] = true;
            }
            if (s_OutsideInDecalBufferCameras[slot] != camera.Pointer)
            {
                camera.AddCommandBuffer(CameraEvent.BeforeLighting, s_OutsideInDecalBuffers[slot]);
                s_OutsideInDecalBufferCameras[slot] = camera.Pointer;
            }
            return s_OutsideInDecalBuffers[slot];
        }
    }
}
