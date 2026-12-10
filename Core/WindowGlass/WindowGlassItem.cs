using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class WindowGlassItem
    {
        private readonly LiveObjectCheck liveObjectCheck;

        internal WindowGlassItem(LiveObjectCheck liveObjectCheck)
        {
            this.liveObjectCheck = liveObjectCheck;
        }

        // Taking glass out of a room window with a prybar or a knife, and putting a pane of it back into a broken one.
        // A key pressed at a window starts a hold on a target of its own, in front of every other target on that glass.

        private const string WINDOW_GLASS_GEAR_NAME = "GEAR_SI_WindowGlass";
        private static readonly string[] s_GlassRemovingToolNames = { "GEAR_Prybar", "GEAR_Knife", "GEAR_KnifeImprovised", "GEAR_KnifeScrapMetal", "GEAR_JeremiahKnife" };

        private const float GLASS_REMOVE_HOLD_SECONDS = 5f;
        private const float GLASS_INSTALL_HOLD_SECONDS = 5f;
        // The share of removals that crack the pane instead of freeing it.
        private const float GLASS_REMOVE_BREAK_CHANCE = 0.1f;
        private const float GLASS_WORK_REACH_METRES = 2.5f;
        private const float GLASS_WORK_TARGET_STANDOFF = 0.15f;
        private const float GLASS_WORK_TARGET_DEPTH = 0.05f;
        private const float GLASS_WORK_FULL_HOLD_SHARE = 0.98f;

        private const string GLASS_REMOVE_HOLD_TEXT = "Removing glass";
        private const string GLASS_INSTALL_HOLD_TEXT = "Installing glass";
        private const string GLASS_NEEDS_TOOL_MESSAGE = "A prybar or a knife is needed to remove the glass";
        private const string GLASS_NEEDS_PANE_MESSAGE = "Window glass is needed to mend this window";
        private const string GLASS_WINDOW_OPEN_MESSAGE = "Close the window first";
        private const string GLASS_CRACKED_MESSAGE = "The glass cracked";

        private static bool IsWindowGlassWorkEnabled => SeamlessInteriorsMod.s_PrefWindowGlassKey != null && SeamlessInteriorsMod.s_PrefWindowGlassKey.Value != KeyCode.None;

        private GlassWorkTarget s_GlassWorkTarget;
        private bool s_GlassWorkFailed;

        // Every frame from OnUpdate: one key read while nothing is held.
        internal void TickWindowGlassWork()
        {
            if (s_GlassWorkFailed || !IsWindowGlassWorkEnabled) return;
            try
            {
                KeyCode key = SeamlessInteriorsMod.s_PrefWindowGlassKey.Value;
                var work = s_GlassWorkTarget;
                if (work != null)
                {
                    TickGlassWorkHold(work, key);
                    return;
                }
                if (Input.GetKeyDown(key)) BeginGlassWork();
            }
            catch (System.Exception exception)
            {
                s_GlassWorkFailed = true;
                try { DropGlassWorkTarget(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-GLASS] DropGlassWorkTarget failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-GLASS] Turned off after an error", exception);
            }
        }

        // The hold starts the frame after its target was made, once the game has set the target up.
        private void TickGlassWorkHold(GlassWorkTarget work, KeyCode key)
        {
            bool roomGone = !PlayerLocation.IsPlayerInside || WindowPortals.s_WindowPortalInstanceId != work.InstanceId || !liveObjectCheck.IsAlive(work.GameObject);
            if (roomGone || !Input.GetKey(key))
            {
                if (work.Hold != null && work.Hold.IsActive) { work.Cancelled = true; work.Hold.CancelHold(); }
                DropGlassWorkTarget();
                return;
            }
            if (work.Started)
            {
                if (work.Hold == null || !work.Hold.IsActive) DropGlassWorkTarget();
                return;
            }
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null) { DropGlassWorkTarget(); return; }
            work.Started = true;
            playerManager.SetCurrentInteraction(work.Hold.Cast<IInteraction>());
            work.Hold.BeginHold();
        }

        private void BeginGlassWork()
        {
            if (!PlayerLocation.IsPlayerInside || WindowPortals.s_WindowPortalInstanceId == null || PlayerLocation.PlayerInteriorId != WindowPortals.s_WindowPortalInstanceId) return;
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null || playerManager.m_ItemInHands != null) return;
            int roomWindow = RoomWindowUnderCrosshair(playerManager.GetInteractiveObjectUnderCrosshairs(GLASS_WORK_REACH_METRES));
            if (roomWindow < 0 || roomWindow >= WindowPortals.s_WindowPortalOpenings.Count) return;

            bool installing = BrokenGlass.IsPaneBroken(roomWindow);
            if (installing && !HasWindowGlass()) { ShowGlassWorkMessage(GLASS_NEEDS_PANE_MESSAGE); return; }
            if (!installing && WindowSashes.IsAnySashOpen(roomWindow)) { ShowGlassWorkMessage(GLASS_WINDOW_OPEN_MESSAGE); return; }
            if (!installing && !HasGlassRemovingTool()) { ShowGlassWorkMessage(GLASS_NEEDS_TOOL_MESSAGE); return; }
            AddGlassWorkTarget(roomWindow, installing);
        }

        // The room window behind whatever target of this mod the crosshair rests on, or -1.
        private static int RoomWindowUnderCrosshair(GameObject underCrosshair)
        {
            if (underCrosshair == null) return -1;
            foreach (var cleanTarget in WindowClearing.s_CleanTargets)
                if (cleanTarget.Inside && cleanTarget.GameObject == underCrosshair) return cleanTarget.Index;
            foreach (var climbTarget in WindowClimb.s_ClimbTargets)
                if (!climbTarget.FromOutside && climbTarget.GameObject == underCrosshair) return climbTarget.RoomWindow;
            foreach (var closeTarget in SashCloseTargets.s_SashCloseTargets)
                if (closeTarget.GameObject == underCrosshair && closeTarget.Sash != null) return closeTarget.Sash.Opening;
            return -1;
        }

        private void AddGlassWorkTarget(int roomWindow, bool installing)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[roomWindow];
            var gameObject = new GameObject("SI_GlassWork_" + roomWindow);
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            gameObject.transform.position = opening.GlassCenter - opening.Outward * GLASS_WORK_TARGET_STANDOFF;
            gameObject.transform.rotation = Quaternion.LookRotation(opening.Outward, opening.Up);
            var box = gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(BrokenGlass.GlassWidthOf(opening), BrokenGlass.GlassHeightOf(opening), GLASS_WORK_TARGET_DEPTH);

            string holdText = installing ? GLASS_INSTALL_HOLD_TEXT : GLASS_REMOVE_HOLD_TEXT;
            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = holdText };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = holdText };
            hold.m_DefaultHoldTime = installing ? GLASS_INSTALL_HOLD_SECONDS : GLASS_REMOVE_HOLD_SECONDS;

            var work = new GlassWorkTarget { GameObject = gameObject, Hold = hold, InstanceId = WindowPortals.s_WindowPortalInstanceId, RoomWindow = roomWindow, Installing = installing };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { work.Cancelled = true; };
            System.Action<BaseInteraction> done = (baseInteraction) => OnGlassWorkHeld(work);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            s_GlassWorkTarget = work;
            WindowClearing.s_ExtraCrosshairTargets.Add(gameObject);
        }

        private static void OnGlassWorkHeld(GlassWorkTarget work)
        {
            // HoldEnd also fires on a cancelled hold; only a full hold does the work.
            bool full = !work.Cancelled && work.Hold != null && work.Hold.NormalizedProgress >= GLASS_WORK_FULL_HOLD_SHARE;
            work.Cancelled = true;
            if (!full || WindowPortals.s_WindowPortalInstanceId != work.InstanceId) return;
            if (work.Installing) InstallWindowGlass(work.RoomWindow);
            else RemoveWindowGlass(work.RoomWindow);
        }

        private static void RemoveWindowGlass(int roomWindow)
        {
            if (BrokenGlass.IsPaneBroken(roomWindow)) return;
            var opening = WindowPortals.s_WindowPortalOpenings[roomWindow];
            BrokenGlass.BreakRoomWindow(roomWindow);
            if (Random.value < GLASS_REMOVE_BREAK_CHANCE)
            {
                BrokenGlass.PlayGlassBreakSound(opening.GlassCenter);
                ShowGlassWorkMessage(GLASS_CRACKED_MESSAGE);
                ModLogger.Info($"[WINDOW-GLASS] {WindowPortals.s_WindowPortalInstanceId}: window {roomWindow} cracked while its glass came out.");
                return;
            }
            BrokenGlass.SetRoomWindowBrokenParts(WindowPortals.s_WindowPortalInstanceId, roomWindow, BrokenGlass.BROKEN_PART_BOTH | BrokenGlass.GLASS_REMOVED_FLAG);
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager != null) playerManager.InstantiateItemInPlayerInventory(WINDOW_GLASS_GEAR_NAME);
            ModLogger.Info($"[WINDOW-GLASS] {WindowPortals.s_WindowPortalInstanceId}: glass taken out of window {roomWindow}.");
        }

        private static void InstallWindowGlass(int roomWindow)
        {
            if (!BrokenGlass.IsPaneBroken(roomWindow) || !HasWindowGlass()) return;
            GameManager.GetInventoryComponent().RemoveGearFromInventory(WINDOW_GLASS_GEAR_NAME, 1);
            BrokenGlass.MendRoomWindow(roomWindow);
            // New glass starts clear; the frost comes back on it with time.
            RoomWindowPanes.SetWindowPaneCleared(roomWindow, true);
            ModLogger.Info($"[WINDOW-GLASS] {WindowPortals.s_WindowPortalInstanceId}: glass put into window {roomWindow}.");
        }

        private static bool HasWindowGlass()
        {
            var inventory = GameManager.GetInventoryComponent();
            return inventory != null && inventory.GetBestGearItemWithName(WINDOW_GLASS_GEAR_NAME) != null;
        }

        private static bool HasGlassRemovingTool()
        {
            var inventory = GameManager.GetInventoryComponent();
            if (inventory == null) return false;
            foreach (string toolName in s_GlassRemovingToolNames)
                if (inventory.GetBestGearItemWithName(toolName) != null) return true;
            return false;
        }

        // The game's own message line, as for its other notices.
        private static void ShowGlassWorkMessage(string message)
        {
            try { HUDMessage.AddMessage(message, false, false); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-GLASS] HUDMessage.AddMessage failed", exception); }
        }

        // The game draws no Legacy transparent shader in its inspect view; the item takes the windows' own glass shader.
        private const string WINDOW_GLASS_ITEM_SHADER = "Sprites/Default";
        private Material s_WindowGlassItemMaterial;
        // Only the pane's top face: the bottom one lies in the surface the item rests on and flickers through the see-through top.
        private Mesh s_WindowGlassItemMesh;
        private const float WINDOW_GLASS_TOP_FACE_FACING = 0.5f;

        internal void DressWindowGlassItem(GearItem gearItem)
        {
            if (gearItem == null || !gearItem.name.StartsWith(WINDOW_GLASS_GEAR_NAME)) return;
            try
            {
                foreach (var renderer in gearItem.GetComponentsInChildren<Renderer>(true))
                {
                    var bundled = renderer.sharedMaterial;
                    if (bundled == null || bundled == s_WindowGlassItemMaterial) continue;
                    if (s_WindowGlassItemMaterial == null)
                    {
                        var shader = Shader.Find(WINDOW_GLASS_ITEM_SHADER);
                        if (shader == null) return;
                        s_WindowGlassItemMaterial = new Material(shader) { name = "SI_WindowGlassItem", mainTexture = bundled.mainTexture };
                        s_WindowGlassItemMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    }
                    renderer.sharedMaterial = s_WindowGlassItemMaterial;
                    var meshFilter = renderer.GetComponent<MeshFilter>();
                    if (meshFilter != null && meshFilter.sharedMesh != null && meshFilter.sharedMesh != s_WindowGlassItemMesh)
                    {
                        if (s_WindowGlassItemMesh == null) s_WindowGlassItemMesh = TopFaceOf(meshFilter.sharedMesh);
                        if (s_WindowGlassItemMesh != null) meshFilter.sharedMesh = s_WindowGlassItemMesh;
                    }
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[WINDOW-GLASS] The glass item's material could not be set", exception);
            }
        }

        // The triangles of a thin slab that face its thinnest axis's positive side.
        private static Mesh TopFaceOf(Mesh slab)
        {
            if (!slab.isReadable) return null;
            Vector3 size = slab.bounds.size;
            Vector3 thinAxis = size.y <= size.x && size.y <= size.z ? Vector3.up : (size.x <= size.z ? Vector3.right : Vector3.forward);
            Vector3[] vertices = slab.vertices;
            Vector2[] coordinates = slab.uv;
            int[] triangles = slab.triangles;
            var keptTriangles = new System.Collections.Generic.List<int>();
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                Vector3 first = vertices[triangles[index]], second = vertices[triangles[index + 1]], third = vertices[triangles[index + 2]];
                Vector3 normal = Vector3.Cross(second - first, third - first).normalized;
                if (Vector3.Dot(normal, thinAxis) < WINDOW_GLASS_TOP_FACE_FACING) continue;
                keptTriangles.Add(triangles[index]); keptTriangles.Add(triangles[index + 1]); keptTriangles.Add(triangles[index + 2]);
            }
            if (keptTriangles.Count == 0) return null;
            var topFace = new Mesh { name = "SI_WindowGlassItemTop", vertices = vertices, uv = coordinates, normals = slab.normals };
            topFace.triangles = keptTriangles.ToArray();
            topFace.RecalculateBounds();
            topFace.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return topFace;
        }

        private void DropGlassWorkTarget()
        {
            var work = s_GlassWorkTarget;
            s_GlassWorkTarget = null;
            if (work == null || work.GameObject == null) return;
            WindowClearing.s_ExtraCrosshairTargets.Remove(work.GameObject);
            if (liveObjectCheck.IsAlive(work.GameObject)) Object.Destroy(work.GameObject);
        }
    }
}
