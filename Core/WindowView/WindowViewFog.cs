using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace SeamlessInteriors
{
    internal sealed class WindowViewFog
    {
        private readonly LiveObjectCheck liveObjectCheck;

        internal WindowViewFog(LiveObjectCheck liveObjectCheck)
        {
            this.liveObjectCheck = liveObjectCheck;
        }

        // A window's view is fogged like the player's: deferred rendering, then the game's own fog shader pass run from a command buffer, counted from the glass for wall cameras and never with a bent projection.
        private const int WINDOW_FOG_PASS_SKY_EXCLUDED = 1;

        private Material s_WindowFogMaterial;
        private Mesh s_WindowFogTriangle;
        private CommandBuffer[] s_WindowFogBuffers = new CommandBuffer[0];
        private int[] s_WindowFogBufferOn = new int[0];   // instance id of the camera holding the slot's buffer, 0: none
        private static readonly int s_ProjectionParamsId = Shader.PropertyToID("_ProjectionParams");
        private static readonly int s_WindowFogCopyId = Shader.PropertyToID("_SIWindowFogCopy");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int s_FogColorId = Shader.PropertyToID("_FogColor");
        private static readonly int s_FogParamsId = Shader.PropertyToID("_FogParams");
        private static readonly int s_ViewportScaleId = Shader.PropertyToID("_RenderViewportScaleFactor");
        private bool s_WindowFogFailed;
        private int s_WindowFogUpdatedFrame = -1;

        // Deferred, as the player's camera, with the game's fog pass on top; fogStartsAt is the view depth the pass counts from (0 = the camera's near plane).
        internal void UseWindowViewFogPass(Camera camera, int slot, Camera main, float fogStartsAt = 0f, bool wallCamera = false)
        {
            if (!liveObjectCheck.IsAlive(camera)) return;   // every frame: no Unity "==" and no Matrix4x4.identity, both leave garbage (NoGarbageMath.cs)
            if (camera.renderingPath != RenderingPath.DeferredShading)
            {
                camera.renderingPath = RenderingPath.DeferredShading;
                camera.allowMSAA = false;
            }
            if (!EnsureWindowFogMaterial(main)) return;

            if (slot >= s_WindowFogBuffers.Length)
            {
                System.Array.Resize(ref s_WindowFogBuffers, slot + 1);
                System.Array.Resize(ref s_WindowFogBufferOn, slot + 1);
            }
            if (s_WindowFogBuffers[slot] == null) s_WindowFogBuffers[slot] = new CommandBuffer();
            CommandBuffer buffer = s_WindowFogBuffers[slot];

            // Remembered by the camera's instance id, not a flag: a slot's camera is made anew after a
            // region load, without the buffer, and a flag would then never attach it.
            int unityId = camera.GetInstanceID();
            if (s_WindowFogBufferOn[slot] != unityId)
            {
                camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, buffer);
                s_WindowFogBufferOn[slot] = unityId;
            }

            int frame = Time.frameCount;
            if (s_WindowFogUpdatedFrame != frame)
            {
                s_WindowFogUpdatedFrame = frame;
                s_WindowFogMaterial.SetColor(s_FogColorId, RenderSettings.fogColor);
                s_WindowFogMaterial.SetVector(s_FogParamsId, new Vector4(RenderSettings.fogDensity, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance, 0f));
                s_WindowFogMaterial.SetFloat(s_ViewportScaleId, 1f);
            }

            var target = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            buffer.Clear();
            buffer.GetTemporaryRT(s_WindowFogCopyId, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR);
            buffer.Blit(target, new RenderTargetIdentifier(s_WindowFogCopyId));
            buffer.SetGlobalTexture(s_MainTexId, new RenderTargetIdentifier(s_WindowFogCopyId));
            buffer.SetRenderTarget(target);
            // A wall camera's own near is where its view starts, at its windows (StartingAtTheWindows), so
            // the fog is counted from the player's near, as it was before the view started there.
            bool fromWall = fogStartsAt > 0f || (wallCamera && camera.nearClipPlane != main.nearClipPlane);
            if (fromWall)
            {
                float far = camera.farClipPlane;
                buffer.SetGlobalVector(s_ProjectionParamsId, new Vector4(1f, main.nearClipPlane + fogStartsAt, far, 1f / far));
            }
            buffer.DrawMesh(s_WindowFogTriangle, NoGarbageMath.Identity(), s_WindowFogMaterial, 0, WINDOW_FOG_PASS_SKY_EXCLUDED);
            if (fromWall) buffer.SetupCameraProperties(camera);
            buffer.ReleaseTemporaryRT(s_WindowFogCopyId);
        }

        // The player's world-drawing command buffers (blowing snow, decals, ambient occlusion, distance-field shadows) are shared with window cameras; SharePlayerBuffers turns it off live.
        private bool SharePlayerBuffers = true;

        private static readonly CameraEvent[] s_SharedBufferEvents =
            { CameraEvent.BeforeLighting, CameraEvent.BeforeReflections, CameraEvent.BeforeImageEffectsOpaque, CameraEvent.BeforeForwardAlpha, CameraEvent.AfterForwardAlpha };
        private readonly List<CommandBuffer> s_PlayerShared = new List<CommandBuffer>();
        private readonly List<CameraEvent> s_PlayerSharedEvents = new List<CameraEvent>();
        private int s_PlayerSharedFrame = -1;
        private int s_PlayerSharedCount = -1;
        private const int SHARED_BUFFER_RESCAN_FRAMES = 30;
        private int s_PlayerSharedVersion;
        private int[] s_SharedOnCamera = new int[0];
        private int[] s_SharedOnVersion = new int[0];
        private List<CommandBuffer>[] s_SharedHeld = new List<CommandBuffer>[0];
        private List<CameraEvent>[] s_SharedHeldEvents = new List<CameraEvent>[0];

        // Not shared: the snow patch height maps buffer, which would write the persistent textures from the parked room's view.
        private static bool IsSharedPlayerBuffer(string name)
        {
            if (name == "SnowPatchHeightMapCommandBuffer") return false;
            if (name == "SCRIPT_EnvironmentSystems") return true;   // draws the aurora bands in the sky
            return name == "Snow_Blowing" || name == "Distance Field Shadows" || name == "Deferred Ambient Occlusion"
                || name.StartsWith("SnowPatch") || name.StartsWith("ScreenSpaceDecal");
        }

        internal void SharePlayerBuffersWith(Camera camera, int slot, Camera main)
        {
            if (!liveObjectCheck.IsAlive(camera) || !liveObjectCheck.IsAlive(main)) return;
            // Looked at again only when the player's camera may have changed (buffer count change or every SHARED_BUFFER_RESCAN_FRAMES), comparing buffers by native pointer (m_Ptr).
            int frame = Time.frameCount;
            int count = main.commandBufferCount;
            if (s_PlayerSharedFrame != frame && (count != s_PlayerSharedCount || frame - s_PlayerSharedFrame >= SHARED_BUFFER_RESCAN_FRAMES || frame < s_PlayerSharedFrame))
            {
                s_PlayerSharedFrame = frame;
                s_PlayerSharedCount = count;
                int before = s_PlayerShared.Count;
                bool changed = false;
                var found = new List<CommandBuffer>();
                var foundEvents = new List<CameraEvent>();
                if (SharePlayerBuffers)
                {
                    foreach (var cameraEvent in s_SharedBufferEvents)
                    {
                        var buffers = main.GetCommandBuffers(cameraEvent);
                        for (int bufferIndex = 0; bufferIndex < buffers.Length; bufferIndex++)
                            if (buffers[bufferIndex] != null && IsSharedPlayerBuffer(buffers[bufferIndex].name)) { found.Add(buffers[bufferIndex]); foundEvents.Add(cameraEvent); }
                    }
                }
                if (found.Count != before) changed = true;
                else for (int index = 0; index < found.Count; index++) if (found[index].m_Ptr != s_PlayerShared[index].m_Ptr || foundEvents[index] != s_PlayerSharedEvents[index]) { changed = true; break; }
                if (changed)
                {
                    s_PlayerShared.Clear(); s_PlayerShared.AddRange(found);
                    s_PlayerSharedEvents.Clear(); s_PlayerSharedEvents.AddRange(foundEvents);
                    s_PlayerSharedVersion++;
                }
            }

            if (slot >= s_SharedOnCamera.Length)
            {
                System.Array.Resize(ref s_SharedOnCamera, slot + 1);
                System.Array.Resize(ref s_SharedOnVersion, slot + 1);
                System.Array.Resize(ref s_SharedHeld, slot + 1);
                System.Array.Resize(ref s_SharedHeldEvents, slot + 1);
            }
            int unityId = camera.GetInstanceID();
            if (s_SharedOnCamera[slot] == unityId && s_SharedOnVersion[slot] == s_PlayerSharedVersion) return;

            // A camera made anew after a region load holds nothing; the same camera gives back what it holds.
            if (s_SharedOnCamera[slot] == unityId && s_SharedHeld[slot] != null)
                for (int index = 0; index < s_SharedHeld[slot].Count; index++) camera.RemoveCommandBuffer(s_SharedHeldEvents[slot][index], s_SharedHeld[slot][index]);
            s_SharedHeld[slot] = new List<CommandBuffer>(s_PlayerShared);
            s_SharedHeldEvents[slot] = new List<CameraEvent>(s_PlayerSharedEvents);
            for (int index = 0; index < s_PlayerShared.Count; index++) camera.AddCommandBuffer(s_PlayerSharedEvents[index], s_PlayerShared[index]);
            s_SharedOnCamera[slot] = unityId;
            s_SharedOnVersion[slot] = s_PlayerSharedVersion;
        }

        private bool EnsureWindowFogMaterial(Camera main)
        {
            if (liveObjectCheck.IsAlive(s_WindowFogMaterial)) return true;   // asked every frame per camera
            if (s_WindowFogFailed || main == null) return false;

            var layer = main.GetComponent<PostProcessLayer>();
            Shader shader = layer != null && layer.m_Resources != null && layer.m_Resources.shaders != null ? layer.m_Resources.shaders.deferredFog : null;
            if (shader == null)
            {
                s_WindowFogFailed = true;
                ModLogger.Warning("[WINDOW-FOG] The player's fog shader was not found; window views have no fog.");
                return false;
            }

            s_WindowFogMaterial = new Material(shader);
            s_WindowFogMaterial.hideFlags |= HideFlags.DontUnloadUnusedAsset;

            // The post-processing stack's full-screen triangle: its vertex stage takes positions as
            // clip coordinates, so Graphics.Blit's quad would cover a quarter of the picture.
            s_WindowFogTriangle = new Mesh();
            s_WindowFogTriangle.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(-1f, 3f, 0f), new Vector3(3f, -1f, 0f) };
            s_WindowFogTriangle.triangles = new[] { 0, 1, 2 };
            s_WindowFogTriangle.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            s_WindowFogTriangle.hideFlags |= HideFlags.DontUnloadUnusedAsset;

            ModLogger.Info($"[WINDOW-FOG] Window views fog like the player's view: deferred, then '{shader.name}'.");
            return true;
        }
    }
}
