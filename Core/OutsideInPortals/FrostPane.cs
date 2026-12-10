using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // One pane's worth of glass or frost, in a window's own frame: x, y = lowest and highest across, z, w =
    // lowest and highest up, and the triangles (by number, three corners each) that make it.
    internal sealed class FrostPane
    {
        public Vector4 Rect;
        public readonly List<int> Triangles = new List<int>();
        public float Area { get { return (Rect.y - Rect.x) * (Rect.w - Rect.z); } }
    }
}
