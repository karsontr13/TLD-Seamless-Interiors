using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // An aperture in the exterior shell, in world space, with the translation that carries the
    // player's eye from this pane to the matching interior pane.
    internal struct ShellAperture
    {
        public Vector3 Center;      // middle of the pane
        public Vector3 Outward;     // out of the building, away from the interior
        public Vector3 Right;       // in-plane, as seen by a viewer OUTSIDE looking in
        public Vector3 Up;          // in-plane
        public float Width, Height;
        public Vector3 Delta;       // from this pane's middle to the paired interior pane's
        // The ROOM's frame for the same window: level and upright, whatever the building does.
        // Equal to Outward and Right on a building that stands true. See TryGetShellTilt.
        public Vector3 RoomOutward;
        public Vector3 RoomRight;
        public bool Paired;
        public bool Pretend;        // paired to a place in the room, not to a window of it
        public float Toward;        // where this window's picture is drawn, m in front of the building glass (PicturePlaneFor)
        // Center, Width and Height as MEASURED. The three above are these with the window's
        // hand-set fit laid over them, where it has one. See WindowFit.cs.
        public Vector3 BaseCenter;
        public float BaseWidth, BaseHeight;
        // What the camera draws for this pane: its own rectangle, or for a double window the leader's view spans both panes and the follower (ViewFollows) gets no camera.
        public Vector3 ViewCenter, ViewDelta;
        public float ViewWidth, ViewHeight;
        public Vector3[] Outline;   // the glass's own outline, world points, for a window that is not a rectangle; null for a rectangle
        public int ViewFollows;
        // The room window's own size over the view's, across and up: the scale that makes the room's opening fill the building's; 1 where there is no room window.
        public float FitAcross, FitUp;
    }
}
