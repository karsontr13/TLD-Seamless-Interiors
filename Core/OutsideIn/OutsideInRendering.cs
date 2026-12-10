using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Draws the views into rooms: candidates, cameras, textures and view slots.
    internal static class OutsideInRendering
    {
        // Drawing one window: one fixed full-resolution target per slot, only the visible sub-rectangle of the aperture is rendered, with a 3% margin; Camera.Render() is safe here because an interior clone has no streaming or late activation.

        // The views into a room are drawn in the postfix on vp_FPSCamera.LateUpdate from the player's eye as the game leaves it; if that postfix did not run the frame before, the tick draws.
        internal static int s_OutsideInDrawLateFrame = -1;

        private static int s_OutsideInLateHookFrame = -10;

        private static bool s_OutsideInLateFaulted;

        internal static bool OutsideInViewsDrawLate()
        {
            return !s_OutsideInLateFaulted && Time.frameCount - s_OutsideInLateHookFrame <= 1;
        }

        // Called from the postfix on vp_FPSCamera.LateUpdate, before the outside-in wall cameras.
        internal static void DrawOutsideInViewsLate()
        {
            s_OutsideInLateHookFrame = Time.frameCount;
            if (s_OutsideInLateFaulted || s_OutsideInDrawLateFrame != Time.frameCount) return;
            try
            {
                Camera main = GameManager.GetMainCamera();
                if (main == null) return;
                RenderOutsideInPortals(main);
                // The tick leaves the nearest building bound; drawing binds each building in turn.
                OutsideInBuildings.BindOutsideIn(OutsideInBuildings.NearestOutsideInBuilding());
            }
            catch (System.Exception exception)
            {
                s_OutsideInLateFaulted = true;
                ModLogger.ErrorOnce("[OUTSIDE-IN] Drawing the views after the player's camera has moved failed; they are drawn from the mod's tick again until the game is restarted", exception);
            }
        }

        internal static void RenderOutsideInPortals(Camera main)
        {
            if (!EnsureOutsideInSlotArrays()) return;

            Vector3 eye = main.transform.position;

            // Once per frame, not once per pane: the frustum depends only on the player's camera.
            // Same reason as the looking-out tick: the late capture owns these planes once it runs.
            if (!WindowPortals.s_FrustumCapturedLate) WindowPortals.BuildWindowPortalFrustum(main);

            OutsideInPortals.s_OutsideInCandidates.Clear();
            OutsideInPortals.s_OutsideInPriority.Clear();
            OutsideInPortals.s_OutsideInCandidateBuilding.Clear();

            CollectViewInCandidates(eye);

            // All candidates are tried in order, since one is only known to be on screen once RenderOutsideInPane has clipped it, and one that is not gives its place up.
            int drawCount = OutsideInPortals.s_OutsideInCandidates.Count;

            SortViewInCandidates(drawCount);

            // Before the panes render: the interior's own snow slab is never drawn while looking in, and it is checked against the renderer itself every frame because the mod re-enables renderers in bulk elsewhere.
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var held = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                if (!held.Borrowed) continue;
                OutsideInBuildings.BindOutsideIn(held);

                for (int innerIndex = 0; innerIndex < OutsideInPortals.s_OutsideInWasDrawn.Count; innerIndex++) OutsideInPortals.s_OutsideInWasDrawn[innerIndex] = false;

                for (int innerIndex = 0; innerIndex < OutsideInPortals.s_OutsideInApertureDrifts.Count; innerIndex++)
                {
                    var drifts = OutsideInPortals.s_OutsideInApertureDrifts[innerIndex];
                    if (drifts == null) continue;
                    for (int deepIndex = 0; deepIndex < drifts.Count; deepIndex++)
                        if (drifts[deepIndex] != null && drifts[deepIndex].enabled) drifts[deepIndex].enabled = false;
                }
            }

            // Grouped panes are drawn by their wall's camera, in the postfix after the zoom; here their
            // group only takes a slot, at the place of its highest-ranked pane. See OutsideInWallCameras.cs.
            bool wallCameras = OutsideInWallCameras.OutsideInWallCamerasWanted();
            OutsideInWallCameras.BeginOutsideInPlaneFrame();
            if (wallCameras) OutsideInWallCameras.BeginOutsideInWallFrame();
            // Panes already showing first, so one fading out keeps its slot. See ViewFade.cs.
            ViewFade.OrderOutsideInCandidatesForFade(wallCameras);

            int used = 0;
            for (int candidateIndex = 0; candidateIndex < drawCount && used < OutsideInPortals.s_OutsideInSlotCount; candidateIndex++)
            {
                int index = OutsideInPortals.s_OutsideInCandidates[candidateIndex];
                var candidateBuilding = OutsideInPortals.s_OutsideInCandidateBuilding[candidateIndex];
                bool wanted = ViewFade.s_OutsideInCandidateWanted[candidateIndex];
                // Neither wanted nor still showing: nothing to draw, not even at zero.
                if (!wanted && ViewFade.OutsideInPaneLevel(candidateBuilding, index) <= 0f) continue;
                OutsideInBuildings.BindOutsideIn(candidateBuilding);
                if (wallCameras)
                {
                    int claim = OutsideInWallCameras.ClaimOutsideInWallSlot(candidateBuilding, index, used, wanted);
                    if (claim > 0) { OutsideInPortals.s_OutsideInSlotAperture[used] = index; used++; continue; }
                    if (claim == 0) continue;
                }
                ViewFade.MarkOutsideInPaneDrawn(candidateBuilding, index, wanted);
                if (!RenderOutsideInPane(index, used, main, eye)) { candidateBuilding.PaneDrawnFrame[index] = -1; continue; }
                if (index < OutsideInPortals.s_OutsideInWasDrawn.Count) OutsideInPortals.s_OutsideInWasDrawn[index] = true;
                OutsideInPortals.s_OutsideInSlotAperture[used] = index;
                used++;
            }
            ViewFade.UpdateOutsideInPaneLevels(used >= OutsideInPortals.s_OutsideInSlotCount);

            // A slot with nothing to draw stops drawing. Leaving it enabled would hang a frozen
            // image of wherever it last pointed in a window the player has since walked past.
            for (int slot = used; slot < OutsideInPortals.s_OutsideInSlotCount; slot++) HideOutsideInSlot(slot);
        }

        // Lists the windows facing the player in every held room, with their priority.
        private static void CollectViewInCandidates(Vector3 eye)
        {
            // Every held room's windows compete for the one camera pool by apparent size, whichever building they belong to.
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var held = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                // Held but too far for its windows to be worth a camera: its panes show the dark backing; a building still fading out past the range keeps drawing until its views are gone.
                if (!held.Borrowed || !(held.CamerasOn || held.Level > 0f)) continue;
                OutsideInBuildings.BindOutsideIn(held);
                OutsideInPortals.UpdateOutsideInRoomWindowSides(eye);

                // Per-aperture bookkeeping grows to match the building. Apertures only change when
                // the instance does, so this is a no-op in the steady state.
                while (OutsideInPortals.s_OutsideInWasDrawn.Count < OutsideInPortals.s_OutsideInApertures.Count) OutsideInPortals.s_OutsideInWasDrawn.Add(false);

                for (int innerIndex = 0; innerIndex < OutsideInPortals.s_OutsideInApertures.Count; innerIndex++)
                {
                    var candidate = OutsideInPortals.s_OutsideInApertures[innerIndex];
                    if (!candidate.Paired || candidate.ViewFollows >= 0) continue;      // a follower is drawn by its leader
                    if (WindowCoverOutside.IsOutsideViewSnowedOver(innerIndex)) continue;

                    // The player must be outside this pane: a positive distance from pane to eye along Outward means standing in the yard, which also rejects panes on the far side.
                    float eyeDistance = Vector3.Dot(eye - candidate.Center, candidate.Outward);
                    if (eyeDistance <= OutsideInPortals.OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;

                    // The pane's apparent size as for the views out: foreshortened area over the squared straight-line distance.
                    float straight = Mathf.Max((eye - candidate.Center).magnitude, 0.1f);
                    float priority = (candidate.ViewWidth * candidate.ViewHeight) * (eyeDistance / straight) / (straight * straight);

                    // A pane already drawing defends its slot with the hysteresis factor.
                    if (innerIndex < OutsideInPortals.s_OutsideInWasDrawn.Count && OutsideInPortals.s_OutsideInWasDrawn[innerIndex]) priority *= OutsideInPortals.OUTSIDE_IN_HYSTERESIS;

                    OutsideInPortals.s_OutsideInCandidates.Add(innerIndex);
                    OutsideInPortals.s_OutsideInCandidateBuilding.Add(held);
                    OutsideInPortals.s_OutsideInPriority.Add(priority);
                }
            }
        }

        // Sorts the candidates so the most important windows come first.
        private static void SortViewInCandidates(int drawCount)
        {
            // Selection sort: the list is at most the windows of the few buildings held.
            for (int candidateIndex = 0; candidateIndex < drawCount; candidateIndex++)
            {
                int best = candidateIndex;
                for (int otherIndex = candidateIndex + 1; otherIndex < OutsideInPortals.s_OutsideInCandidates.Count; otherIndex++)
                    if (OutsideInPortals.s_OutsideInPriority[otherIndex] > OutsideInPortals.s_OutsideInPriority[best]) best = otherIndex;
                if (best == candidateIndex) continue;

                int swapIndex = OutsideInPortals.s_OutsideInCandidates[candidateIndex];
                OutsideInPortals.s_OutsideInCandidates[candidateIndex] = OutsideInPortals.s_OutsideInCandidates[best];
                OutsideInPortals.s_OutsideInCandidates[best] = swapIndex;

                float swapPriority = OutsideInPortals.s_OutsideInPriority[candidateIndex];
                OutsideInPortals.s_OutsideInPriority[candidateIndex] = OutsideInPortals.s_OutsideInPriority[best];
                OutsideInPortals.s_OutsideInPriority[best] = swapPriority;

                var swapBuilding = OutsideInPortals.s_OutsideInCandidateBuilding[candidateIndex];
                OutsideInPortals.s_OutsideInCandidateBuilding[candidateIndex] = OutsideInPortals.s_OutsideInCandidateBuilding[best];
                OutsideInPortals.s_OutsideInCandidateBuilding[best] = swapBuilding;
            }
        }

        // The dark backing texture is marked never to be unloaded and put back if it is gone anyway.
        internal static void EnsureOutsideInBackingTexture()
        {
            if (OutsideInPortals.s_OutsideInBackingMaterial == null) return;
            if (OutsideInPortals.s_OutsideInBackingTexture != null && OutsideInPortals.s_OutsideInBackingMaterial.mainTexture != null) return;
            OutsideInPortals.s_OutsideInBackingTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            OutsideInPortals.s_OutsideInBackingTexture.hideFlags = HideFlags.DontUnloadUnusedAsset;
            OutsideInPortals.s_OutsideInBackingTexture.SetPixel(0, 0, new Color(0.03f, 0.04f, 0.05f, 1f));
            OutsideInPortals.s_OutsideInBackingTexture.Apply();
            OutsideInPortals.s_OutsideInBackingMaterial.mainTexture = OutsideInPortals.s_OutsideInBackingTexture;
        }

        // Past the camera range the building wears its own glass: the hidden glass is given back and the backings and frost overlays are put away; the drifts on the ledges stay.
        private static void ShowShellGlassPastRange(bool show)
        {
            if (!OutsideInPortals.s_OutsideInShellPanesHidden || OutsideInBuildings.s_OutsideIn.GlassShownPastRange == show) return;
            OutsideInBuildings.s_OutsideIn.GlassShownPastRange = show;
            for (int index = 0; index < OutsideInPortals.s_OutsideInPaneRenderers.Count && index < OutsideInPortals.s_OutsideInPaneSavedMaterials.Count; index++)
            {
                var renderer = OutsideInPortals.s_OutsideInPaneRenderers[index];
                if (renderer == null) continue;
                Material[] saved = OutsideInPortals.s_OutsideInPaneSavedMaterials[index];
                Material[] current = renderer.sharedMaterials;
                // Index for index: a split mesh's extra last submesh (a window left alone) is beyond
                // `saved` and keeps the building's glass either way.
                for (int deepIndex = 0; deepIndex < current.Length && deepIndex < saved.Length; deepIndex++)
                {
                    if (saved[deepIndex] == null || !ShellWindows.IsShellGlassMaterial(saved[deepIndex])) continue;
                    current[deepIndex] = show ? saved[deepIndex] : OutsideInPortals.s_OutsideInHiddenPaneMaterial;
                }
                renderer.sharedMaterials = current;
            }
        }

        // The parts of a window that do not need its portal, brought to the window's shared state.
        // Runs for as long as the building is dressed, portals or no portals.
        internal static void UpdateOutsideInDressing()
        {
            EnsureOutsideInBackingTexture();

            // The building's own glass stays until its views have fully faded in and returns the moment they start fading out (ViewFade.cs); asking about a window frosts it when due.
            if (OutsideInBuildings.s_OutsideIn.Level <= 0f)
                for (int index = 0; index < OutsideInPortals.s_OutsideInApertures.Count; index++) WindowFrostState.IsWindowCleaned(OutsideInPortals.s_OutsideInInstanceId, index);

            OutsideInBuildings.s_OutsideIn.Level = Mathf.MoveTowards(OutsideInBuildings.s_OutsideIn.Level, OutsideInBuildings.s_OutsideIn.CamerasOn ? 1f : 0f, ViewFade.OutsideInFadeStep());
            bool live = OutsideInBuildings.s_OutsideIn.CamerasOn && OutsideInBuildings.s_OutsideIn.Level >= 1f;
            ShowShellGlassPastRange(!live);
            for (int index = 0; index < OutsideInPortals.s_OutsideInBackings.Count; index++)
            {
                var backing = OutsideInPortals.s_OutsideInBackings[index];
                if (backing != null && backing.activeSelf != live) backing.SetActive(live);
            }

            // A frosted window wears its frost whether or not a portal is drawing behind it, since the shell's painted pane is hidden while the building is dressed.
            for (int index = 0; index < OutsideInPortals.s_OutsideInFrostOverlays.Count; index++)
            {
                var overlay = OutsideInPortals.s_OutsideInFrostOverlays[index];
                if (overlay == null) continue;

                bool show = live && OutsideInPortals.OutsideInFrostedPane && WindowCoverOutside.OutsideOldDressingShows(index, true);

                var overlayRenderer = overlay.GetComponent<MeshRenderer>();
                if (overlayRenderer != null && overlayRenderer.enabled != show) overlayRenderer.enabled = show;

                // The glass tint behind it, when the frost is the cut-out kind.
                if (overlay.transform.childCount > 0)
                {
                    var tintRenderer = overlay.transform.GetChild(0).GetComponent<MeshRenderer>();
                    bool showTint = show && OutsideInPortals.OutsideInGlassTint > 0f;
                    if (tintRenderer != null && tintRenderer.enabled != showTint) tintRenderer.enabled = showTint;
                }
            }

            // The drift on the ledge does not depend on a portal drawing: it is real geometry on the
            // outside of the building, there whenever the window is frosted.
            for (int index = 0; index < OutsideInPortals.s_OutsideInLedgeDrifts.Count; index++)
            {
                var drifts = OutsideInPortals.s_OutsideInLedgeDrifts[index];
                if (drifts == null) continue;
                bool showDrift = WindowPortals.InsideOutShowSnowSlab && WindowCoverOutside.OutsideOldDressingShows(index, false);
                for (int deepIndex = 0; deepIndex < drifts.Count; deepIndex++)
                    if (drifts[deepIndex] != null && drifts[deepIndex].activeSelf != showDrift) drifts[deepIndex].SetActive(showDrift);
            }

            WindowCoverOutside.TickOutsideCovers(live);
        }

        // Draws one pane into one slot. Returns false when the pane turns out not to be worth
        // drawing, which simply costs it its slot rather than taking the system down.
        private static bool RenderOutsideInPane(int index, int slot, Camera main, Vector3 eye)
        {
            // The pane's VIEW, which for the leader of a double window spans both panes.
            var pane = OutsideInPortals.s_OutsideInApertures[index];
            pane.Center = pane.ViewCenter; pane.Delta = pane.ViewDelta;
            pane.Width = pane.ViewWidth; pane.Height = pane.ViewHeight;
            // Everything toward the viewer. See OutsideInViewTowardViewer.
            pane.Center += pane.Outward * pane.Toward;
            pane.Delta -= pane.Outward * pane.Toward + pane.RoomOutward * pane.Toward;

            Vector3 right = pane.Right;
            Vector3 up = pane.Up;
            Vector3 forward = -pane.Outward;       // looking INTO the building

            // The window plane is the shell's glass plane set back into the wall by the recess; the frost glass rides 5 mm in front of it and the drift on the ledge in front of that, as one rigid stack.
            float recess = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            Vector3 planeCenter = pane.Center - pane.Outward * recess;
            Vector3 firstPoint = planeCenter - right * (pane.Width * 0.5f) - up * (pane.Height * 0.5f);
            Vector3 secondPoint = firstPoint + right * pane.Width;
            Vector3 thirdPoint = firstPoint + up * pane.Height;
            Vector3 fourthPoint = secondPoint + up * pane.Height;

            if (!TryClipPaneToView(firstPoint, secondPoint, fourthPoint, thirdPoint, pane, right, up, out float minimumRight, out float maximumRight, out float minimumUp, out float maximumUp)) return false;

            Vector3 otherFirstPoint = firstPoint + right * minimumRight + up * minimumUp;
            Vector3 otherSecondPoint = firstPoint + right * maximumRight + up * minimumUp;
            Vector3 otherThirdPoint = firstPoint + right * minimumRight + up * maximumUp;
            Vector3 otherFourthPoint = firstPoint + right * maximumRight + up * maximumUp;

            Vector3 firstVector = otherFirstPoint - eye, secondVector = otherSecondPoint - eye, thirdVector = otherThirdPoint - eye;
            float near = Vector3.Dot(firstVector, forward);
            if (near <= OutsideInPortals.OUTSIDE_IN_MINIMUM_EYE_DISTANCE) return false;

            // The target is sized to the sub-rectangle's own screen footprint in powers of two, which holds at least one texel per screen pixel while a distant pane costs a small texture.
            int width, height;
            WindowPortals.ComputeWindowPortalPixelSize(otherFirstPoint, otherSecondPoint, otherThirdPoint, main, out width, out height);
            if (!EnsureOutsideInSlot(slot, main, width, height)) return false;

            // The quad covers the sub-rectangle and the target covers exactly the same cone, so the
            // UVs stay 0..1 and only the corners move.
            var quad = OutsideInPortals.s_OutsideInQuads[slot];
            var filter = quad.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
                // A window that is not a rectangle shows the picture only inside its glass's outline.
                ModServices.ShapedViews.WriteViewSurface(filter.sharedMesh, firstPoint, right, up, minimumRight, maximumRight, minimumUp, maximumUp, OutsideInPortals.s_OutsideInApertures[index].Outline);

            // Kooima off-axis frustum whose near plane IS the aperture plane, so nothing between
            // the player and the window is drawn and the view lines up with the hole exactly.
            float left = Vector3.Dot(right, firstVector);
            float rightExtent = Vector3.Dot(right, secondVector);
            float bottom = Vector3.Dot(up, firstVector);
            float top = Vector3.Dot(up, thirdVector);

            // The fit: the eye's place and the view's four edges are scaled across and up by the two windows' size ratio, so the room's opening lies exactly over the building's; depth is not scaled.
            float fitAcross = Mathf.Lerp(1f, pane.FitAcross > 0f ? pane.FitAcross : 1f, OutsideInPortals.OutsideInViewFit);
            float fitUp = Mathf.Lerp(1f, pane.FitUp > 0f ? pane.FitUp : 1f, OutsideInPortals.OutsideInViewFit);
            left *= fitAcross; rightExtent *= fitAcross; bottom *= fitUp; top *= fitUp;

            Camera camera = OutsideInPortals.s_OutsideInCams[slot];
            PlaceViewInCamera(eye, pane, camera, fitAcross, fitUp, near, main, rightExtent, left, top, bottom);

            // The room's own TodAmbientLight values are swapped in around the render and restored in a finally block so an exception cannot leave the world lit like an interior.
            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            // Nor is the room's painted outside, which showed white between the bars at steep angles
            // (see OutsideInWallCameras.OutsideInBackdrops).
            try
            {
                OutsideInWallCameras.SwitchOffForViewIn(OutsideInWallCameras.OutsideInBackdrops(OutsideInBuildings.s_OutsideIn), OutsideInWallCameras.s_OutsideInWallSwitchedOff);
                ApplyOutsideInAmbient(OutsideInBuildings.s_OutsideIn);
                camera.cullingMask = 1 << OutsideInBuildings.s_OutsideIn.Layer;
                ModServices.OutsideInDecals.DrawDecalsForViewIn(camera, slot);   // see OutsideInDecals.cs
                camera.Render();
            }
            finally { RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; RestoreOutsideInLightingStrength(); OutsideInWallCameras.SwitchBackOn(OutsideInWallCameras.s_OutsideInWallSwitchedOff); }

            var quadRenderer = quad.GetComponent<MeshRenderer>();
            if (quadRenderer != null)
            {
                ViewFade.ApplyViewFade(quadRenderer, slot, ViewFade.OutsideInPaneLevel(OutsideInBuildings.s_OutsideIn, index));
                quadRenderer.enabled = true;
                ModServices.ViewMotionVectors.TellTaaWhichSheet(camera, quadRenderer);
            }
            return true;
        }

        // The part of the window inside the player's view, with a margin.
        private static bool TryClipPaneToView(Vector3 firstPoint, Vector3 secondPoint, Vector3 fourthPoint, Vector3 thirdPoint, ShellAperture pane, Vector3 right, Vector3 up, out float minimumRight, out float maximumRight, out float minimumUp, out float maximumUp)
        {
            minimumRight = default;
            maximumRight = default;
            minimumUp = default;
            maximumUp = default;
            // ── the visible part of the aperture, clipped against the main camera's frustum ──
            WindowPortals.s_WindowPortalPoly.Clear();
            WindowPortals.s_WindowPortalPoly.Add(firstPoint);
            WindowPortals.s_WindowPortalPoly.Add(secondPoint);
            WindowPortals.s_WindowPortalPoly.Add(fourthPoint);
            WindowPortals.s_WindowPortalPoly.Add(thirdPoint);
            for (int innerIndex = 0; innerIndex < WindowPortals.s_WindowPortalPlanes.Length; innerIndex++)
            {
                WindowPortals.ClipWindowPortalPolygon(WindowPortals.s_WindowPortalPoly, WindowPortals.s_WindowPortalPolyB, WindowPortals.s_WindowPortalPlanes[innerIndex]);
                WindowPortals.s_WindowPortalPoly.Clear();
                for (int deepIndex = 0; deepIndex < WindowPortals.s_WindowPortalPolyB.Count; deepIndex++) WindowPortals.s_WindowPortalPoly.Add(WindowPortals.s_WindowPortalPolyB[deepIndex]);
                if (WindowPortals.s_WindowPortalPoly.Count == 0) return false;
            }
            if (WindowPortals.s_WindowPortalPoly.Count < 3) return false;

            minimumRight = pane.Width; maximumRight = 0f; minimumUp = pane.Height; maximumUp = 0f;
            for (int innerIndex = 0; innerIndex < WindowPortals.s_WindowPortalPoly.Count; innerIndex++)
            {
                Vector3 offset = WindowPortals.s_WindowPortalPoly[innerIndex] - firstPoint;
                float rightCoordinate = Vector3.Dot(offset, right);
                float upCoordinate = Vector3.Dot(offset, up);
                if (rightCoordinate < minimumRight) minimumRight = rightCoordinate;
                if (rightCoordinate > maximumRight) maximumRight = rightCoordinate;
                if (upCoordinate < minimumUp) minimumUp = upCoordinate;
                if (upCoordinate > maximumUp) maximumUp = upCoordinate;
            }

            // The margin is a fraction of the visible slice, not of the whole pane, with an absolute floor.
            float marginRight = Mathf.Max((maximumRight - minimumRight) * OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN, OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            float marginUp = Mathf.Max((maximumUp - minimumUp) * OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN, OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            minimumRight = Mathf.Clamp(minimumRight - marginRight, 0f, pane.Width);
            maximumRight = Mathf.Clamp(maximumRight + marginRight, 0f, pane.Width);
            minimumUp = Mathf.Clamp(minimumUp - marginUp, 0f, pane.Height);
            maximumUp = Mathf.Clamp(maximumUp + marginUp, 0f, pane.Height);
            if (maximumRight - minimumRight < 0.005f || maximumUp - minimumUp < 0.005f) return false;
            return true;
        }

        // Places the camera in the room and gives it the off-axis frustum through the window.
        private static void PlaceViewInCamera(Vector3 eye, ShellAperture pane, Camera camera, float fitAcross, float fitUp, float near, Camera main, float rightExtent, float left, float top, float bottom)
        {
            // Only a cleaned window starts its view behind the snow slab; the camera's near plane is the window plane, and the eye is carried into the room (CarryEyeIntoRoom).
            Vector3 fromPane = eye - pane.Center;
            camera.transform.position = pane.Center + pane.Delta
                                   + pane.RoomRight * (Vector3.Dot(fromPane, pane.Right) * fitAcross)
                                   + Vector3.up * (Vector3.Dot(fromPane, pane.Up) * fitUp)
                                   + pane.RoomOutward * Vector3.Dot(fromPane, pane.Outward);
            camera.transform.rotation = Quaternion.LookRotation(-pane.RoomOutward, Vector3.up);
            // The slot's camera may last have drawn a wall, with a view matrix of its own.
            camera.ResetWorldToCameraMatrix();
            camera.nearClipPlane = near;
            camera.farClipPlane = OutsideInPortals.OUTSIDE_IN_FAR_CLIP;

            // Unity picks LOD from fieldOfView, so the player's field of view captured after the zoom is used.
            camera.fieldOfView = WindowPortals.s_FrustumCapturedLate ? WindowPortals.s_LateFieldOfView : main.fieldOfView;
            camera.aspect = (rightExtent - left) / (top - bottom);
            // ORDER MATTERS: assigning fieldOfView or aspect resets an explicit projection matrix.
            camera.projectionMatrix = Matrix4x4.Frustum(left, rightExtent, bottom, top, near, OutsideInPortals.OUTSIDE_IN_FAR_CLIP);
            // The same carry as the position above, as one matrix, undone. See ViewMotionVectors.cs.
            float carriedAcross, carriedUp;
            ModServices.ViewMotionVectors.TellTaaHowViewMoves(camera, main, OutsideInWallCameras.OutsideInBuildingToRoom(pane, out carriedAcross, out carriedUp).inverse);
        }

        internal static void HideOutsideInSlot(int slot)
        {
            if (OutsideInPortals.s_OutsideInQuads == null || slot < 0 || slot >= OutsideInPortals.s_OutsideInQuads.Length) return;
            var quad = OutsideInPortals.s_OutsideInQuads[slot];
            if (quad == null) return;
            var renderer = quad.GetComponent<MeshRenderer>();
            if (renderer != null) renderer.enabled = false;
            if (slot < OutsideInPortals.s_OutsideInSlotAperture.Count) OutsideInPortals.s_OutsideInSlotAperture[slot] = -1;
        }

        // The room seen through the window is lit as it is for someone standing in it: nothing swapped in Outdoor Lighting; in Dark Atmosphere the room's own ambient, or the outdoor level darkened by a fallback factor.
        private const float OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT = 0.30f;

        // The room's _LightingStrength (near black at night) dims its lightmaps; without it the view in was
        // a brightness room at night while inside was dark (player's FarmHouse shots, 2.3.0). Render only.
        private static readonly int s_OutsideInLightingStrengthId = Shader.PropertyToID("_LightingStrength");

        private static bool s_OutsideInLightingStrengthSwapped;

        private static Vector4 s_OutsideInLightingStrengthSaved;

        internal static void ApplyOutsideInAmbient(OutsideInBuilding outsideInBuilding)
        {
            if (!SeamlessInteriorsMod.IsDarkAtmosphereMode) return;
            Vector4 roomStrength;
            if (!s_OutsideInLightingStrengthSwapped && outsideInBuilding != null
                && ClonedInteriorLightingGuard.TryGetRoomLightingStrength(outsideInBuilding.Instance, out roomStrength))
            {
                s_OutsideInLightingStrengthSaved = Shader.GetGlobalVector(s_OutsideInLightingStrengthId);
                Shader.SetGlobalVector(s_OutsideInLightingStrengthId, roomStrength);
                s_OutsideInLightingStrengthSwapped = true;
            }
            if (OutsideInPortals.s_OutsideInAmbientValid)
            {
                var timeOfDay = GameManager.GetTimeOfDayComponent();
                bool night = timeOfDay != null && timeOfDay.IsNight();
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = night ? OutsideInPortals.s_OutsideInAmbientNight : OutsideInPortals.s_OutsideInAmbientDay;
                return;
            }
            Color outdoors = RenderSettings.ambientLight;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(outdoors.r * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT, outdoors.g * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT,
                                                    outdoors.b * OUTSIDE_IN_DARK_FACTOR_NO_OWN_AMBIENT, outdoors.a);
        }

        internal static void RestoreOutsideInLightingStrength()
        {
            if (!s_OutsideInLightingStrengthSwapped) return;
            s_OutsideInLightingStrengthSwapped = false;
            Shader.SetGlobalVector(s_OutsideInLightingStrengthId, s_OutsideInLightingStrengthSaved);
        }

        // The slot pool is sized from the preference once, read through a new key rather than a raised default.
        private static bool EnsureOutsideInSlotArrays()
        {
            if (OutsideInPortals.s_OutsideInCams != null && OutsideInPortals.s_OutsideInSlotCount > 0) return true;

            int wanted = SeamlessInteriorsMod.s_PrefWindowPortalLimit != null ? SeamlessInteriorsMod.s_PrefWindowPortalLimit.Value : 10;
            OutsideInPortals.s_OutsideInSlotCount = Mathf.Clamp(wanted, 1, 16);

            OutsideInPortals.s_OutsideInCams = new Camera[OutsideInPortals.s_OutsideInSlotCount];
            OutsideInPortals.s_OutsideInTargets = new RenderTexture[OutsideInPortals.s_OutsideInSlotCount];
            OutsideInPortals.s_OutsideInMaterials = new Material[OutsideInPortals.s_OutsideInSlotCount];
            OutsideInPortals.s_OutsideInQuads = new GameObject[OutsideInPortals.s_OutsideInSlotCount];

            OutsideInPortals.s_OutsideInSlotAperture.Clear();
            for (int index = 0; index < OutsideInPortals.s_OutsideInSlotCount; index++) OutsideInPortals.s_OutsideInSlotAperture.Add(-1);
            return true;
        }

        // Builds slot `slot` the first time it is needed and rebuilds its target when the needed size changes; false means that pane goes undrawn this frame.
        internal static bool EnsureOutsideInSlot(int slot, Camera main, int width, int height)
        {
            if (OutsideInPortals.s_OutsideInCams == null || slot < 0 || slot >= OutsideInPortals.s_OutsideInSlotCount) return false;

            var target = OutsideInPortals.s_OutsideInTargets[slot];
            if (target != null && (target.width != width || target.height != height))
            {
                // The pane changed size on screen, or the player changed resolution. Drop the stale
                // target rather than keeping this portal at the old pixel count all session.
                if (OutsideInPortals.s_OutsideInCams[slot] != null) OutsideInPortals.s_OutsideInCams[slot].targetTexture = null;
                target.Release();
                Object.Destroy(target);
                OutsideInPortals.s_OutsideInTargets[slot] = null;
                target = null;
            }

            if (target == null)
            {
                // HDR is required (an LDR target double-tonemaps); RGB111110Float where supported gives the ARGBHalf result at half the memory.
                RenderTextureFormat format =
                    SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                        ? RenderTextureFormat.RGB111110Float
                        : RenderTextureFormat.ARGBHalf;

                target = new RenderTexture(width, height, 24, format);
                target.name = "SI_OutsideInPortalTarget" + slot;
                if (!target.Create()) { Object.Destroy(target); return false; }
                OutsideInPortals.s_OutsideInTargets[slot] = target;

                if (OutsideInPortals.s_OutsideInMaterials[slot] == null)
                {
                    // Queue 2600: after the alpha-tested foliage (2450) and before transparent (3000), so trees do not paint themselves over the portal.
                    OutsideInPortals.s_OutsideInMaterials[slot] = new Material(Shader.Find("Unlit/Texture"));
                    OutsideInPortals.s_OutsideInMaterials[slot].renderQueue = WindowPortals.WINDOW_PORTAL_RENDER_QUEUE;
                }
                OutsideInPortals.s_OutsideInMaterials[slot].mainTexture = target;
            }

            if (OutsideInPortals.s_OutsideInCams[slot] == null)
            {
                var cameraObject = new GameObject("SI_OutsideInPortalCamera" + slot);
                var camera = cameraObject.AddComponent<Camera>();

                // DISABLED, and rendered by hand. Unlike the inside-out portal there is nothing to
                // be early for: a clone does not stream and is not activated late in the frame.
                camera.enabled = false;
                camera.depth = -60f;
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.allowHDR = true;                 // LDR here double-tonemaps and blows out
                camera.useOcclusionCulling = false;     // baked for the player's viewpoint
                camera.cullingMask = 1 << OutsideInPortals.OUTSIDE_IN_INTERIOR_LAYER;   // ONLY the interior
                if (main != null)
                {
                    camera.allowMSAA = main.allowMSAA;
                    camera.renderingPath = main.renderingPath;
                    camera.depthTextureMode = main.depthTextureMode;
                }
                OutsideInPortals.s_OutsideInCams[slot] = camera;
            }

            if (OutsideInPortals.s_OutsideInCams[slot].targetTexture != OutsideInPortals.s_OutsideInTargets[slot])
                OutsideInPortals.s_OutsideInCams[slot].targetTexture = OutsideInPortals.s_OutsideInTargets[slot];

            if (OutsideInPortals.s_OutsideInQuads[slot] == null)
            {
                var quad = new GameObject("SI_OutsideInPortalQuad" + slot);
                quad.layer = WindowPortals.WINDOW_PORTAL_QUAD_LAYER;   // main camera draws it, portal camera does not

                var mesh = new Mesh();
                mesh.vertices = new Vector3[4];
                mesh.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };

                var filter = quad.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = quad.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;

                // Motion vectors use Object mode: Camera mode would derive motion from the quad's depth, which is wrong for the content behind it.
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
                renderer.enabled = false;

                OutsideInPortals.s_OutsideInQuads[slot] = quad;
            }

            // Re-assigned every time because the material's texture is replaced whenever the slot's
            // target is rebuilt, and a quad still pointing at the released one renders nothing.
            var quadRenderer2 = OutsideInPortals.s_OutsideInQuads[slot].GetComponent<MeshRenderer>();
            if (quadRenderer2 != null && quadRenderer2.sharedMaterial != OutsideInPortals.s_OutsideInMaterials[slot])
                quadRenderer2.sharedMaterial = OutsideInPortals.s_OutsideInMaterials[slot];

            return true;
        }

        internal static void DestroyOutsideInSlots()
        {
            if (OutsideInPortals.s_OutsideInCams == null) { OutsideInPortals.s_OutsideInSlotCount = 0; return; }

            for (int slot = 0; slot < OutsideInPortals.s_OutsideInSlotCount; slot++)
            {
                if (OutsideInPortals.s_OutsideInQuads[slot] != null) { Object.Destroy(OutsideInPortals.s_OutsideInQuads[slot]); OutsideInPortals.s_OutsideInQuads[slot] = null; }
                if (OutsideInPortals.s_OutsideInCams[slot] != null)
                {
                    OutsideInPortals.s_OutsideInCams[slot].targetTexture = null;
                    Object.Destroy(OutsideInPortals.s_OutsideInCams[slot].gameObject);
                    OutsideInPortals.s_OutsideInCams[slot] = null;
                }
                if (OutsideInPortals.s_OutsideInTargets[slot] != null)
                {
                    OutsideInPortals.s_OutsideInTargets[slot].Release();
                    Object.Destroy(OutsideInPortals.s_OutsideInTargets[slot]);
                    OutsideInPortals.s_OutsideInTargets[slot] = null;
                }
                if (OutsideInPortals.s_OutsideInMaterials[slot] != null) { Object.Destroy(OutsideInPortals.s_OutsideInMaterials[slot]); OutsideInPortals.s_OutsideInMaterials[slot] = null; }
            }

            OutsideInPortals.s_OutsideInCams = null;
            OutsideInPortals.s_OutsideInTargets = null;
            OutsideInPortals.s_OutsideInMaterials = null;
            OutsideInPortals.s_OutsideInQuads = null;
            OutsideInPortals.s_OutsideInSlotCount = 0;
            OutsideInPortals.s_OutsideInSlotAperture.Clear();
            OutsideInPortals.s_OutsideInWasDrawn.Clear();
        }
    }
}
