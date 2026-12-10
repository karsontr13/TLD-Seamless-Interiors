using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // One interior window aperture with the plane a portal quad sits on; everything is in world space except PortalOffsetLocal.
    public struct InteriorWindowOpening
    {
        public Transform PaneRoot;

        // A view out and nothing else: never offered to a building window, from either side.
        public bool ViewOutOnly;

        public Vector3 GlassCenter;     // centre of the glass plane
        public Vector3 PortalCenter;    // centre of the plane the quad goes on
        public Vector3 Outward;         // unit normal, pointing out of the building
        public Vector3 Right;           // unit, in the plane
        public Vector3 Up;              // unit, in the plane
        public float Width;
        public float Height;
        // The glass itself, where Width and Height have been widened past it (a bent glass's views
        // reach out to meet at the bends). 0 = the same as Width and Height.
        public float GlassWidth, GlassHeight;

        // The fake exterior seen through the glass. It has to be hidden for a portal to be
        // visible at all, and it is the single largest occluder in the opening.
        public Renderer Backdrop;

        // The pane and the frost on it, in draw order outward; left alone by default because the frost is opaque and nearer the player than the portal quad.
        public List<Renderer> Glass;
        public List<Renderer> Frost;

        // What else belongs to this window but does not hang under PaneRoot (for example a frame that is a sibling of the glass), or null.
        public List<Renderer> Companions;

        public float PortalOffsetLocal; // finally used offset from the glass, clone-local units
        public bool ClampedIn;          // pushed inwards off the default
        public bool ClampedOut;         // pushed outwards off the default
        public bool HadFrame;
        public bool HadSnow;
        public Vector3[] Outline;       // the glass's own outline, world points, when it is not a rectangle; null for a rectangle

        // Windows cut from one band of glass carry the same number from 1 up and share the band's Outward, Right and Up; 0 means a window by itself.
        public int WallGroup;

        // How far this window's frame stands from its glass in meters (+ into the room); known only for a band strip, others measure it from the mesh.
        public float FrameDepthIntoRoom;
        public bool FrameDepthKnown;

        // One of the windows cut from a band of glass by the building's row (RoomBands). They share the band's
        // glass object (the first holds it, the rest hold none), so the glass rectangle is the window's own size.
        public bool FromBand;

        // Meters out from the glass where its frost and snow stand; 0 = on the glass. Set for a hand opening
        // whose picture stands past boards, so the cover is behind them.
        public float CoverOut;

        // Meters the building's row moved the picture out (RoomViewOutsideGlassCm). Pairing and the eye
        // take the picture's old place, so moving it changes only where the snow can stand.
        public float ViewPushedOut;

        public Vector3 UnpushedPortalCenter { get { return PortalCenter - Outward * ViewPushedOut; } }
    }
}
