using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The opening windows as they are seen from outside.
    internal static class OutsideSashes
    {
        internal static readonly Dictionary<WindowCoverLayer, OutsideOpenCut> s_OutsideOpenCuts = new Dictionary<WindowCoverLayer, OutsideOpenCut>();

        private static readonly List<WindowCoverLayer> s_OutsideOpenStale = new List<WindowCoverLayer>();

        private static bool s_OutsideOpenFailed;

        internal static readonly List<OutsideSash> s_OutsideSashes = new List<OutsideSash>();

        // Every frame: a room handed back must lose its sash before the player stands in it.
        internal static void TickOutsideOpenWindows()
        {
            if (s_OutsideOpenFailed) return;
            try
            {
                // Layers made again or gone take their own uncut quad with them.
                s_OutsideOpenStale.Clear();
                foreach (var pair in s_OutsideOpenCuts)
                    if (!ModServices.LiveObjectCheck.IsAlive(pair.Key.FrostGameObject) || !NoGarbageMath.SameObject(pair.Key.FrostGameObject, pair.Value.Frost)) s_OutsideOpenStale.Add(pair.Key);
                foreach (var layer in s_OutsideOpenStale) UncutOutsideFrost(layer);

                foreach (var held in s_OutsideSashes) held.Wanted = false;
                foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                {
                    if (outsideInBuilding == null || outsideInBuilding.InstanceId == null) continue;
                    bool roomShown = outsideInBuilding.Borrowed && outsideInBuilding.InstanceId != WindowPortals.s_WindowPortalInstanceId;
                    BuildingWindowOverride row = null;
                    if (roomShown && (outsideInBuilding.Instance == null || outsideInBuilding.Instance.Config == null || !BuildingWindowOverrides.TryGetBuildingWindowOverride(outsideInBuilding.Instance.Config.ExteriorShellPrefabName, out row))) row = null;
                    int count = System.Math.Max(outsideInBuilding.Covers.Count, outsideInBuilding.ApertureRoomWindow.Count);
                    for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                    {
                        int room = apertureIndex < outsideInBuilding.ApertureRoomWindow.Count ? outsideInBuilding.ApertureRoomWindow[apertureIndex] : -1;
                        var layer = apertureIndex < outsideInBuilding.Covers.Count ? outsideInBuilding.Covers[apertureIndex] : null;

                        // A double window's second half opens with its first half's room window: its cover is cut the same way.
                        int glassAperture = BrokenGlass.GlassApertureOf(outsideInBuilding, apertureIndex);
                        if (room < 0 && glassAperture >= 0 && glassAperture != apertureIndex)
                        {
                            int leaderRoom = outsideInBuilding.ApertureRoomWindow[glassAperture];
                            bool leaderOpen = SeamlessInteriorsMod.OpenableWindows && WindowSashes.IsRoomWindowOpen(outsideInBuilding.InstanceId, leaderRoom);
                            if (!ModServices.LiveObjectCheck.IsAlive(layer?.FrostGameObject) || glassAperture >= outsideInBuilding.ApertureOpenings.Count
                                || GarageWindows.IsHingedWindow(outsideInBuilding.ApertureOpenings[glassAperture])) continue;
                            bool followerCut = s_OutsideOpenCuts.ContainsKey(layer);
                            if (leaderOpen && !followerCut) CutOutsideFrost(layer, OutsideSeamShare(outsideInBuilding.InstanceId, leaderRoom));
                            else if (!leaderOpen && followerCut) UncutOutsideFrost(layer);
                            continue;
                        }
                        bool open = SeamlessInteriorsMod.OpenableWindows && room >= 0 && WindowSashes.IsRoomWindowOpen(outsideInBuilding.InstanceId, room);

                        // Open or shut: the sash is part of the window.
                        bool waitingForBuildTurn = false;
                        bool sashHere = roomShown && room >= 0 && apertureIndex < outsideInBuilding.ApertureOpenings.Count && WindowSashes.IsOpenableWindow(row, room, outsideInBuilding.ApertureOpenings[apertureIndex])
                                     && KeepOutsideSash(outsideInBuilding.InstanceId, room, outsideInBuilding.ApertureOpenings[apertureIndex], layer, open, out waitingForBuildTurn);
                        // Its cover is left as it is until the sash is there: a cut made without it would take the wrong seam.
                        if (waitingForBuildTurn) continue;

                        // Open, the building's cover is cut at the rail and the sash carries its lower part up; shut, the whole cover is the glass on the snow bank's plane.
                        bool hall = room >= 0 && apertureIndex < outsideInBuilding.ApertureOpenings.Count && GarageWindows.IsHingedWindow(outsideInBuilding.ApertureOpenings[apertureIndex]);
                        bool layerFrostAlive = layer != null && ModServices.LiveObjectCheck.IsAlive(layer.FrostGameObject);   // Unity's != leaves garbage (NoGarbageMath.cs)
                        if (layerFrostAlive && hall)
                        {
                            // The hall's cover loses the cells of whichever of its panes stand open.
                            int mask = (open ? 1 : 0) | (SeamlessInteriorsMod.OpenableWindows && WindowSashes.IsRoomWindowOpen(outsideInBuilding.InstanceId, room + HallWindows.CASEMENT_STATE) ? 2 : 0);
                            OutsideOpenCut had;
                            bool cut = s_OutsideOpenCuts.TryGetValue(layer, out had);
                            if (cut && had.Mask != mask) { UncutOutsideFrost(layer); cut = false; }
                            if (mask != 0 && !cut) HallWindows.CutHallOutsideFrost(layer, mask, GarageWindows.OpensWhole(outsideInBuilding.ApertureOpenings[apertureIndex]), SingleCasements.IsRadarUpperCasement(outsideInBuilding.ApertureOpenings[apertureIndex]));
                            if (sashHere) HallWindows.KeepHallSashCovers(outsideInBuilding.InstanceId, room, layer, outsideInBuilding.ApertureOpenings[apertureIndex]);
                            HallWindowSquaring.ShowMullionTop(outsideInBuilding.Instance, apertureIndex, GarageWindows.OpensWhole(outsideInBuilding.ApertureOpenings[apertureIndex]) ? mask == 0 : (mask & 2) == 0);
                        }
                        else if (layerFrostAlive)
                        {
                            bool wantCut = open;
                            bool cut = s_OutsideOpenCuts.ContainsKey(layer);
                            if (wantCut && !cut) CutOutsideFrost(layer, OutsideSeamShare(outsideInBuilding.InstanceId, room));
                            else if (!wantCut && cut) UncutOutsideFrost(layer);
                            if (sashHere) KeepSashCover(outsideInBuilding.InstanceId, room, layer);
                        }
                    }
                }
                for (int index = s_OutsideSashes.Count - 1; index >= 0; index--)
                {
                    var held = s_OutsideSashes[index];
                    if (held.Wanted && (held.Sash == null || (ModServices.LiveObjectCheck.IsAlive(held.Sash.GameObject) && ModServices.LiveObjectCheck.IsAlive(held.Sash.PaneRoot))))
                    {
                        if (held.Extra != null) foreach (var windowSash in held.Extra) WindowSashes.FollowGlass(windowSash);
                        else if (held.Sash != null) WindowSashes.FollowGlass(held.Sash);
                        continue;
                    }
                    DropSashCover(held);
                    HallWindows.TeardownOutsideSash(held);
                    s_OutsideSashes.RemoveAt(index);
                }
            }
            catch (System.Exception exception)
            {
                s_OutsideOpenFailed = true;
                try { TeardownOutsideSashes(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-SASH] TeardownOutsideSashes failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-SASH] Open windows seen from outside turned off after an error", exception);
            }
        }

        private const float OUTSIDE_SASH_RETRY_SECONDS = 2f;

        private const int OUTSIDE_SASH_MAXIMUM_ATTEMPTS = 3;

        // Failed builds per window object and room window; one that keeps failing is not built again.
        private static readonly Dictionary<long, int> s_OutsideSashFailures = new Dictionary<long, int>();

        private static long OutsideSashFailureKey(InteriorWindowOpening opening, int roomWindow)
        {
            return ((long)opening.PaneRoot.GetInstanceID() << 32) | (uint)roomWindow;
        }

        // When a new entry may first build: at once, or never for a window already given up.
        internal static float FirstOutsideSashAttemptTime(InteriorWindowOpening opening, int roomWindow)
        {
            int failureCount;
            bool givenUp = s_OutsideSashFailures.TryGetValue(OutsideSashFailureKey(opening, roomWindow), out failureCount)
                           && failureCount >= OUTSIDE_SASH_MAXIMUM_ATTEMPTS;
            return givenUp ? float.PositiveInfinity : 0f;
        }

        // Counts a failed build and returns when the next one may run.
        internal static float NextOutsideSashAttemptTime(string instanceId, InteriorWindowOpening opening, int roomWindow, string failureReason)
        {
            long failureKey = OutsideSashFailureKey(opening, roomWindow);
            int failureCount;
            s_OutsideSashFailures.TryGetValue(failureKey, out failureCount);
            s_OutsideSashFailures[failureKey] = ++failureCount;
            if (failureCount < OUTSIDE_SASH_MAXIMUM_ATTEMPTS) return Time.realtimeSinceStartup + OUTSIDE_SASH_RETRY_SECONDS;
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINDOW-SASH] {instanceId}: room window {roomWindow} seen from outside stays without a sash: {failureReason}");
            return float.PositiveInfinity;
        }

        internal static void ForgetOutsideSashFailures(InteriorWindowOpening opening, int roomWindow)
        {
            s_OutsideSashFailures.Remove(OutsideSashFailureKey(opening, roomWindow));
        }

        private static int s_OutsideSashBuildFrame = -1;

        // One outside sash is built a frame, so a room shown from outside does not build all of them in one.
        internal static bool TryTakeOutsideSashBuildTurn()
        {
            if (s_OutsideSashBuildFrame == Time.frameCount) return false;
            s_OutsideSashBuildFrame = Time.frameCount;
            return true;
        }

        // True while the window has its sash standing in the borrowed room.
        private static bool KeepOutsideSash(string instanceId, int roomWindow, InteriorWindowOpening opening, WindowCoverLayer layer, bool open, out bool waitingForBuildTurn)
        {
            waitingForBuildTurn = false;
            if (!SeamlessInteriorsMod.OpenableWindows) return false;
            // The room's own sash, there until the frame after the player leaves, still holds the glass cut.
            if (opening.PaneRoot == null) return false;
            // The hall's pair of hinged sashes.
            if (GarageWindows.IsHingedWindow(opening)) return HallWindows.KeepOutsideHallSashes(instanceId, roomWindow, opening, out waitingForBuildTurn);
            foreach (var inside in WindowSashes.s_WindowSashes) if (inside.PaneRoot == opening.PaneRoot) return false;

            OutsideSash kept = null;
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null)
            {
                kept = new OutsideSash { InstanceId = instanceId, RoomWindow = roomWindow, RetryAt = FirstOutsideSashAttemptTime(opening, roomWindow) };
                s_OutsideSashes.Add(kept);
            }
            kept.Wanted = true;

            // A failed build is tried again a little later, a limited number of times.
            if (kept.Sash == null && Time.realtimeSinceStartup >= kept.RetryAt)
            {
                if (!TryTakeOutsideSashBuildTurn()) { waitingForBuildTurn = true; return false; }
                string failureReason;
                kept.Sash = WindowSashes.BuildSash(opening, roomWindow, false, out failureReason);
                if (kept.Sash == null) kept.RetryAt = NextOutsideSashAttemptTime(instanceId, opening, roomWindow, failureReason);
                else ForgetOutsideSashFailures(opening, roomWindow);
            }
            if (kept.Sash == null || kept.Sash.GameObject == null) return false;

            float target = open ? 1f : 0f;
            if (kept.Sash.Shown != target) { kept.Sash.Shown = target; WindowSashes.PlaceSash(kept.Sash); }
            // Its pane is the building's cover, open or shut; the room's glass would be a second sheet.
            kept.Sash.NoGameGlass = true;
            return true;
        }

        // The sash's pane, once the building's cover has been cut at the rail.
        private static void KeepSashCover(string instanceId, int roomWindow, WindowCoverLayer layer)
        {
            OutsideSash kept = null;
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null || kept.Sash == null) return;

            bool coverWanted = s_OutsideOpenCuts.ContainsKey(layer);
            if (!coverWanted || kept.CoverFor != layer.FrostGameObject) { DropSashCover(kept); if (coverWanted) MakeSashCover(kept, layer); }
            if (kept.Cover != null && kept.Cover.activeSelf != layer.FrostGameObject.activeSelf) kept.Cover.SetActive(layer.FrostGameObject.activeSelf);
        }

        // The sash's pane in the room, textured with the lower part of the window's outside cover.
        private static void MakeSashCover(OutsideSash held, WindowCoverLayer layer)
        {
            var sash = held.Sash;
            var cut = s_OutsideOpenCuts[layer];
            if (sash.LowGlass == null || sash.GlassLower == null) return;

            // In the sash's own space, so it rides up with it. The cover's texture runs along the room's right.
            Transform sashTransform = sash.GameObject.transform, lowGlassTransform = sash.LowGlass.transform;
            Vector3 right = sashTransform.InverseTransformDirection(sash.Right).normalized, up = sashTransform.InverseTransformDirection(sash.Up).normalized;
            Vector3 outward = sashTransform.InverseTransformDirection(sash.Outward).normalized;
            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue, averageDepth = 0f;
            var vertices = WindowSashes.CopyVerts(sash.GlassLower);
            foreach (var vertex in vertices)
            {
                Vector3 localPoint = sashTransform.InverseTransformPoint(lowGlassTransform.TransformPoint(vertex));
                float rightCoordinate = Vector3.Dot(localPoint, right), upCoordinate = Vector3.Dot(localPoint, up);
                minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                averageDepth += Vector3.Dot(localPoint, outward);
            }
            averageDepth = averageDepth / Mathf.Max(vertices.Length, 1) + WindowSashes.SASH_COVER_PROUD;
            if (maximumRight - minimumRight < 0.05f || maximumUp - minimumUp < 0.05f) return;

            var mesh = new Mesh { name = "SI_SashCover" };
            mesh.vertices = new[] { right * minimumRight + up * minimumUp + outward * averageDepth, right * maximumRight + up * minimumUp + outward * averageDepth, right * minimumRight + up * maximumUp + outward * averageDepth, right * maximumRight + up * maximumUp + outward * averageDepth };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, cut.Seam), new Vector2(1f, cut.Seam) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            held.Cover = new GameObject("SI_SashCover");
            held.Cover.layer = sash.GameObject.layer;
            held.Cover.transform.SetParent(sashTransform, false);
            held.Cover.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = held.Cover.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = layer.FrostMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            held.CoverMesh = mesh;
            held.CoverFor = layer.FrostGameObject;
        }

        private static void DropSashCover(OutsideSash held)
        {
            if (held.Cover != null) Object.Destroy(held.Cover);
            if (held.CoverMesh != null) Object.Destroy(held.CoverMesh);
            held.Cover = null; held.CoverMesh = null; held.CoverFor = null;
            HallWindows.DropHallSashCovers(held);
        }

        internal static bool HasOutsideSashes(string instanceId)
        {
            foreach (var held in s_OutsideSashes) if (held.InstanceId == instanceId && held.Sash != null) return true;
            return false;
        }

        private static void TeardownOutsideSashes()
        {
            foreach (var held in s_OutsideSashes) { DropSashCover(held); HallWindows.TeardownOutsideSash(held); }
            s_OutsideSashes.Clear();
        }

        // Between the building's lower and upper pane, as the outside layer measured them; nothing for one pane.
        // The seam of the borrowed room's glass-only sash as a share of its glass; -1 for any other window.
        private static float OutsideSeamShare(string instanceId, int roomWindow)
        {
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow && held.Sash != null) return held.Sash.SeamShare;
            return -1f;
        }

        // seamShare: where the panes meet edge to edge the shell's panes merge into one and give no seam; the
        // room's sash then says where it is, as a share of the glass.
        private static void CutOutsideFrost(WindowCoverLayer layer, float seamShare = -1f)
        {
            float seam = float.NaN;
            if (layer.Panes != null && layer.Panes.Count >= 2)
            {
                float lowest = float.MaxValue;
                foreach (var pane in layer.Panes) lowest = Mathf.Min(lowest, pane[2]);
                float upperBottom = float.MaxValue;
                foreach (var pane in layer.Panes) if (pane[2] > lowest + 0.1f) upperBottom = Mathf.Min(upperBottom, pane[2]);
                float lowerTop = float.MinValue;
                if (upperBottom != float.MaxValue)
                    foreach (var pane in layer.Panes) if (pane[3] < upperBottom + 0.01f) lowerTop = Mathf.Max(lowerTop, pane[3]);
                if (lowerTop != float.MinValue) seam = (lowerTop + upperBottom) * 0.5f;
            }
            if (float.IsNaN(seam) && !(seamShare > 0f && seamShare < 1f)) return;

            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var localVertices = WindowSashes.CopyVerts(meshFilter.sharedMesh);
            if (localVertices.Length != 4) return;
            Transform transform = meshFilter.transform;
            float bottomCoordinate = Vector3.Dot(transform.TransformPoint(localVertices[0]) - layer.Center, layer.Up), topCoordinate = Vector3.Dot(transform.TransformPoint(localVertices[2]) - layer.Center, layer.Up);
            if (float.IsNaN(seam)) seam = bottomCoordinate + seamShare * (topCoordinate - bottomCoordinate);
            float seamFraction = (seam - bottomCoordinate) / (topCoordinate - bottomCoordinate);
            if (seamFraction <= 0.01f || seamFraction >= 0.99f) return;

            var cut = new OutsideOpenCut { Frost = layer.FrostGameObject, Own = meshFilter.sharedMesh, Cut = Object.Instantiate(meshFilter.sharedMesh), Seam = seamFraction };
            localVertices[0] = transform.InverseTransformPoint(transform.TransformPoint(localVertices[0]) + layer.Up * (seam - bottomCoordinate));
            localVertices[1] = transform.InverseTransformPoint(transform.TransformPoint(localVertices[1]) + layer.Up * (seam - bottomCoordinate));
            cut.Cut.vertices = localVertices;
            cut.Cut.uv = new[] { new Vector2(0, seamFraction), new Vector2(1, seamFraction), new Vector2(0, 1), new Vector2(1, 1) };
            cut.Cut.RecalculateBounds();
            meshFilter.sharedMesh = cut.Cut;
            s_OutsideOpenCuts[layer] = cut;
        }

        private static void UncutOutsideFrost(WindowCoverLayer layer)
        {
            OutsideOpenCut cut;
            if (!s_OutsideOpenCuts.TryGetValue(layer, out cut)) return;
            s_OutsideOpenCuts.Remove(layer);
            if (cut.Frost != null)
            {
                var meshFilter = cut.Frost.GetComponent<MeshFilter>();
                if (meshFilter != null && meshFilter.sharedMesh == cut.Cut) meshFilter.sharedMesh = cut.Own;
            }
            if (cut.Cut != null) Object.Destroy(cut.Cut);
        }
    }
}
