using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // The views tell the game's temporal antialiasing how they move: the game's motion pass is run twice on the view camera's depth, once for the previous frame's player camera and once for this frame's, and the difference is drawn into the motion texture.

        internal static bool ViewMotionForTaa = true;

        private class ViewMotion
        {
            public Camera Camera;
            public CommandBuffer Buffer;
            public RenderTexture Earlier, Now;      // Earlier ends up holding half of (earlier minus now)
            public Material Show, Minus;
            public Matrix4x4 PlayerView, PlayerViewBefore;
            public int Frame = -10, SheetFrame = -10;
            public bool HasBefore, Ready;
            public float LensX, LensY;               // the player's lens the motion was measured with
            public readonly List<Renderer> Sheets = new List<Renderer>();
        }

        private static readonly Dictionary<int, ViewMotion> s_ViewMotions = new Dictionary<int, ViewMotion>();
        private static readonly List<int> s_ViewMotionGone = new List<int>();
        private static CameraGlobalRT s_ViewMotionRig;
        private static float s_ViewMotionRigAskedAt = -10f;
        private static Camera s_ViewMotionPlayer;
        private static CommandBuffer s_ViewMotionOnPlayer;
        private static Mesh s_ViewMotionTriangle, s_ViewMotionSquare;
        private static Shader s_ViewMotionSprite;
        private static Camera.CameraCallback s_ViewMotionPreCull;
        private static bool s_ViewMotionHooked, s_ViewMotionFaulted;
        private static readonly int s_ViewMotionInverseId = Shader.PropertyToID("_TLD_NonJitteredVPInverse");
        private static readonly int s_ViewMotionPreviousId = Shader.PropertyToID("_TLD_PreviousVP");
        private const string VIEW_MOTION_WORLD_KEYWORD = "TLD_WORLD_CAMERA";   // without it the pass leaves the sky out

        // Only while the game is making motion vectors for TAA; with any other antialiasing nothing
        // reads them and the views cost nothing extra.
        private static bool ViewMotionWanted()
        {
            if (!ViewMotionForTaa || s_ViewMotionFaulted) return false;
            if (s_ViewMotionRig == null)
            {
                if (Time.unscaledTime - s_ViewMotionRigAskedAt < 2f) return false;
                s_ViewMotionRigAskedAt = Time.unscaledTime;
                s_ViewMotionRig = Object.FindObjectOfType<CameraGlobalRT>();
                if (s_ViewMotionRig == null) return false;
            }
            var layer = s_ViewMotionRig.m_ImageEffectsPostProcessLayer;
            return layer != null && layer.antialiasingMode == PostProcessLayer.Antialiasing.TemporalAntialiasing
                && s_ViewMotionRig.m_WorldMotionVectorRenderTexture != null && s_ViewMotionRig.m_MotionVectorsMaterial != null
                && s_ViewMotionRig.m_WorldCamera != null;
        }

        private static ViewMotion ViewMotionOf(Camera camera)
        {
            int id = camera.GetInstanceID();
            ViewMotion viewMotion;
            if (s_ViewMotions.TryGetValue(id, out viewMotion) && viewMotion.Camera != null) return viewMotion;
            if (s_ViewMotionSprite == null) s_ViewMotionSprite = Shader.Find("Sprites/Default");
            if (s_ViewMotionSprite == null) throw new System.Exception("the shader Sprites/Default is not in the game");
            viewMotion = new ViewMotion();
            viewMotion.Camera = camera;
            viewMotion.Buffer = new CommandBuffer();
            viewMotion.Buffer.name = "SI_ViewMotion";
            viewMotion.Show = new Material(s_ViewMotionSprite);
            viewMotion.Minus = new Material(s_ViewMotionSprite);
            viewMotion.Minus.color = new Color(-1f, -1f, -1f, 0.5f);
            camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, viewMotion.Buffer);
            s_ViewMotions[id] = viewMotion;
            return viewMotion;
        }

        private static RenderTextureFormat ViewMotionTargetFormat()
        {
            return SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGFloat)
                ? RenderTextureFormat.RGFloat : RenderTextureFormat.ARGBFloat;
        }

        private static RenderTexture NewViewMotionTarget(int width, int height, string name)
        {
            var target = new RenderTexture(width, height, 0, ViewMotionTargetFormat());
            target.name = name;
            target.filterMode = FilterMode.Point;
            target.Create();
            return target;
        }

        private static void EnsureViewMotionMeshes()
        {
            if (s_ViewMotionTriangle != null) return;
            // The game's pass places its triangle from the vertex number alone; any three vertices do.
            s_ViewMotionTriangle = new Mesh();
            s_ViewMotionTriangle.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(-1f, 3f, 0f), new Vector3(3f, -1f, 0f) };
            s_ViewMotionTriangle.triangles = new[] { 0, 1, 2 };
            s_ViewMotionTriangle.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            s_ViewMotionTriangle.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            s_ViewMotionSquare = new Mesh();
            s_ViewMotionSquare.vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f) };
            s_ViewMotionSquare.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            s_ViewMotionSquare.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            s_ViewMotionSquare.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            s_ViewMotionSquare.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }

        // Called once a frame per view camera after its pose and lens are set and before it draws; roomToBuilding maps a point the camera sees to where it seems to stand for the player.
        private static void TellTaaHowViewMoves(Camera camera, Camera main, Matrix4x4 roomToBuilding)
        {
            if (camera == null || main == null || s_ViewMotionFaulted) return;
            try
            {
                var viewMotion = ViewMotionOf(camera);
                viewMotion.Buffer.Clear();
                viewMotion.Ready = false;
                if (!ViewMotionWanted()) return;
                var target = camera.targetTexture;
                if (target == null) return;
                if (viewMotion.Earlier == null || viewMotion.Earlier.width != target.width || viewMotion.Earlier.height != target.height)
                {
                    if (viewMotion.Earlier != null) { viewMotion.Earlier.Release(); Object.Destroy(viewMotion.Earlier); }
                    if (viewMotion.Now != null) { viewMotion.Now.Release(); Object.Destroy(viewMotion.Now); }
                    viewMotion.Earlier = NewViewMotionTarget(target.width, target.height, "SI_ViewMotionEarlier");
                    viewMotion.Now = NewViewMotionTarget(target.width, target.height, "SI_ViewMotionNow");
                    viewMotion.Show.mainTexture = viewMotion.Earlier;
                    viewMotion.Minus.mainTexture = viewMotion.Now;
                }
                EnsureViewMotionMeshes();

                // A camera drawn twice in one frame measures both times from the frame before; one that skipped a frame is left alone once; both frames use this frame's carry.
                int frame = Time.frameCount;
                if (frame != viewMotion.Frame)
                {
                    viewMotion.PlayerViewBefore = viewMotion.PlayerView;
                    viewMotion.HasBefore = frame - viewMotion.Frame == 1;
                    viewMotion.Frame = frame;
                }
                viewMotion.PlayerView = main.worldToCameraMatrix;
                if (!viewMotion.HasBefore) return;
                Matrix4x4 carried = viewMotion.PlayerView * roomToBuilding, carriedBefore = viewMotion.PlayerViewBefore * roomToBuilding;

                // The player's lens of THIS frame for both, so a zoom is not read as motion. Its
                // jitter, if it still carries any, is in both passes and drops out.
                Matrix4x4 playerLens = main.projectionMatrix;
                viewMotion.LensX = playerLens.m00; viewMotion.LensY = playerLens.m11;
                Matrix4x4 lens = GL.GetGPUProjectionMatrix(playerLens, true);
                Matrix4x4 own = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;
                Material pass = s_ViewMotionRig.m_MotionVectorsMaterial;

                var commandBuffer = viewMotion.Buffer;
                commandBuffer.SetGlobalMatrix(s_ViewMotionInverseId, own.inverse);
                commandBuffer.EnableShaderKeyword(VIEW_MOTION_WORLD_KEYWORD);
                commandBuffer.SetGlobalMatrix(s_ViewMotionPreviousId, lens * carriedBefore);
                commandBuffer.SetRenderTarget(new RenderTargetIdentifier(viewMotion.Earlier));
                commandBuffer.DrawMesh(s_ViewMotionTriangle, Matrix4x4.identity, pass, 0, 1);
                commandBuffer.SetGlobalMatrix(s_ViewMotionPreviousId, lens * carried);
                commandBuffer.SetRenderTarget(new RenderTargetIdentifier(viewMotion.Now));
                commandBuffer.DrawMesh(s_ViewMotionTriangle, Matrix4x4.identity, pass, 0, 1);
                commandBuffer.DisableShaderKeyword(VIEW_MOTION_WORLD_KEYWORD);
                commandBuffer.SetRenderTarget(new RenderTargetIdentifier(viewMotion.Earlier));
                commandBuffer.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
                commandBuffer.DrawMesh(s_ViewMotionSquare, Matrix4x4.identity, viewMotion.Minus, 0, 0);
                commandBuffer.SetViewProjectionMatrices(camera.worldToCameraMatrix, camera.projectionMatrix);
                viewMotion.Ready = true;

                HookViewMotion();
            }
            catch (System.Exception exception) { FaultViewMotion(exception); }
        }

        // The sheets showing that camera's picture this frame.
        private static void TellTaaWhichSheet(Camera camera, Renderer sheet)
        {
            if (camera == null || sheet == null || s_ViewMotionFaulted) return;
            try
            {
                var viewMotion = ViewMotionOf(camera);
                int frame = Time.frameCount;
                if (viewMotion.SheetFrame != frame) { viewMotion.Sheets.Clear(); viewMotion.SheetFrame = frame; }
                viewMotion.Sheets.Add(sheet);
            }
            catch (System.Exception exception) { FaultViewMotion(exception); }
        }

        private static void HookViewMotion()
        {
            if (s_ViewMotionPreCull == null)
                s_ViewMotionPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnViewMotionPreCull));
            if (!s_ViewMotionHooked) { Camera.onPreCull += s_ViewMotionPreCull; s_ViewMotionHooked = true; }
        }

        // The sheets are drawn into the game's motion texture when the player's camera is about to draw, tested against scene depth and scaled from the view's lens to the game's.
        private static void OnViewMotionPreCull(Camera camera)
        {
            if (s_ViewMotionFaulted || camera == null || s_ViewMotionRig == null) return;
            try
            {
                Camera player = s_ViewMotionRig.m_WorldCamera;
                if (player == null || camera.GetInstanceID() != player.GetInstanceID()) return;
                if (s_ViewMotionOnPlayer == null || s_ViewMotionPlayer != player)
                {
                    if (s_ViewMotionOnPlayer != null && s_ViewMotionPlayer != null)
                        s_ViewMotionPlayer.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, s_ViewMotionOnPlayer);
                    if (s_ViewMotionOnPlayer == null) { s_ViewMotionOnPlayer = new CommandBuffer(); s_ViewMotionOnPlayer.name = "SI_ViewMotionOnPlayer"; }
                    player.AddCommandBuffer(CameraEvent.BeforeImageEffects, s_ViewMotionOnPlayer);
                    s_ViewMotionPlayer = player;
                }
                var commandBuffer = s_ViewMotionOnPlayer;
                commandBuffer.Clear();
                if (!ViewMotionWanted()) return;

                int frame = Time.frameCount;
                Matrix4x4 drawn = player.nonJitteredProjectionMatrix;
                bool bound = false;
                s_ViewMotionGone.Clear();
                foreach (var pair in s_ViewMotions)
                {
                    var viewMotion = pair.Value;
                    if (viewMotion.Camera == null) { s_ViewMotionGone.Add(pair.Key); continue; }
                    if (!viewMotion.Ready || viewMotion.Frame != frame || viewMotion.SheetFrame != frame || viewMotion.LensX == 0f || viewMotion.LensY == 0f) continue;
                    viewMotion.Show.color = new Color(2f * drawn.m00 / viewMotion.LensX, 2f * drawn.m11 / viewMotion.LensY, 1f, 1f);
                    for (int innerIndex = 0; innerIndex < viewMotion.Sheets.Count; innerIndex++)
                    {
                        var sheet = viewMotion.Sheets[innerIndex];
                        if (sheet == null || !sheet.enabled || !sheet.gameObject.activeInHierarchy) continue;
                        var filter = sheet.GetComponent<MeshFilter>();
                        if (filter == null || filter.sharedMesh == null) continue;
                        if (!bound)
                        {
                            commandBuffer.SetRenderTarget(new RenderTargetIdentifier(s_ViewMotionRig.m_WorldMotionVectorRenderTexture),
                                              new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget));
                            bound = true;
                        }
                        // DrawMesh, never DrawRenderer, which would apply the sheet's property block with its faded alpha and wipe the motion out.
                        commandBuffer.DrawMesh(filter.sharedMesh, sheet.localToWorldMatrix, viewMotion.Show, 0, 0);
                    }
                }
                for (int index = 0; index < s_ViewMotionGone.Count; index++) ForgetViewMotion(s_ViewMotionGone[index]);
            }
            catch (System.Exception exception) { FaultViewMotion(exception); }
        }

        private static void ForgetViewMotion(int id)
        {
            ViewMotion viewMotion;
            if (!s_ViewMotions.TryGetValue(id, out viewMotion)) return;
            s_ViewMotions.Remove(id);
            try { if (viewMotion.Camera != null && viewMotion.Buffer != null) viewMotion.Camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, viewMotion.Buffer); } catch (System.Exception exception) { ModLogger.ErrorOnce("[VIEW-MOTION] viewMotion.Camera.RemoveCommandBuffer failed", exception); }
            if (viewMotion.Earlier != null) { viewMotion.Earlier.Release(); Object.Destroy(viewMotion.Earlier); }
            if (viewMotion.Now != null) { viewMotion.Now.Release(); Object.Destroy(viewMotion.Now); }
            if (viewMotion.Show != null) Object.Destroy(viewMotion.Show);
            if (viewMotion.Minus != null) Object.Destroy(viewMotion.Minus);
        }

        private static void FaultViewMotion(System.Exception exception)
        {
            if (s_ViewMotionFaulted) return;
            s_ViewMotionFaulted = true;
            try { TeardownViewMotion(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[VIEW-MOTION] TeardownViewMotion failed", cleanupException); }
            ModLogger.Warning($"[VIEW-MOTION] Telling the antialiasing how the views move failed and is off until the game is restarted; with TAA the views smear as they did before: {exception}");
        }

        internal static void TeardownViewMotion()
        {
            var ids = new List<int>(s_ViewMotions.Keys);
            for (int index = 0; index < ids.Count; index++) ForgetViewMotion(ids[index]);
            try
            {
                if (s_ViewMotionOnPlayer != null && s_ViewMotionPlayer != null)
                    s_ViewMotionPlayer.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, s_ViewMotionOnPlayer);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[VIEW-MOTION] Removing the player camera's motion buffer failed", exception); }
            s_ViewMotionPlayer = null;
            if (s_ViewMotionHooked) { Camera.onPreCull -= s_ViewMotionPreCull; s_ViewMotionHooked = false; }
        }
    }
}
