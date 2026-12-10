using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class WindowSash
    {
        public int Opening;
        public GameObject GameObject;
        public Mesh SashMesh;
        public Transform PaneRoot;
        public MeshFilter FrameMf;
        public Mesh FrameOwn, FrameCut;
        public MeshFilter GlassMf;
        public Mesh GlassOwn, GlassUpper, GlassLower;
        public MeshRenderer GlassRenderer, LowGlass;
        public GameObject TrackedFrost, LowFrost;
        public Mesh FrostOwn, FrostUpper, FrostLower;
        public Vector3 Up, Right, Outward;   // the room window's, world
        public float Seam;          // up from the glass centre, metres
        public float SashMid;       // the sash's depth, out from the glass plane
        public float Slide;         // metres
        public float EdgeLeft, EdgeRight, EdgeBottom;   // the sash's outer edges, from the glass centre; its pane stays inside them
        public float RailTop;       // the frame's meeting rail's top, from the glass centre
        public float SeamShare = -1f;   // glass-only windows: the seam's height as a share of the glass, bottom 0
        public float Shown = -1f;   // 0 closed .. 1 open
        public float AnimFrom, AnimStart = -1f;
        public bool NoGameGlass;    // its pane is drawn by a cover layer instead of the game's glass
        // A double window's side-by-side sashes, which move as one: each bay's left and right edge; null for one.
        public float[] Bays;
        // Its own open state when not its room window's (the hall's casement); -1 for that.
        public int StateId = -1;
        // Hinged instead of sliding (hall): turned about this line by HingeAngle; its panes as (left, right, bottom, top).
        public float HingeAngle;
        public Vector3 HingeLocal, HingeAxisLocal;
        public List<Vector4> HingedPanes;
        public bool SharedGlass;    // the glass is the whole building's: its collider stays on
        public GameObject HingeStrip;   // the hinged sash's strip on its jamb, standing in the window, not on the sash
    }
}
