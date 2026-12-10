using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class WallGroup
    {
        public readonly List<int> Members = new List<int>();
        public Vector3 Offset;
        public Vector3 Outward;
        public float Priority;
        public bool Visible, WasDrawn;
        public bool Alone;                     // one window: drawn by the per-window camera, see BuildWallGroups
        public float MinimumX, MaximumX, MinimumY, MaximumY;           // screen rectangle this frame, pixels
        public List<Renderer> Hidden;          // built on first draw, when the shell is certainly on
        public List<UnityEngine.Rendering.ShadowCastingMode> HiddenModes;
        public List<bool> HiddenOff;           // hidden by switching off (casts nothing anyway)
        public bool Hand;                      // made from the building's row (ViewOutGroups); its members are fixed
        public float SidewaysCentimeters;               // the row's ViewOutGroupSidewaysCm for a hand group: + right looking out
        public int HandIndex = -1;             // which of the row's ViewOutGroups this is; -1 for a group made by the rules
    }
}
