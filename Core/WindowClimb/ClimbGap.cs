using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    // One open gap of a window: sashes that open as one are joined. Offsets are from the glass centre, across and up.
    internal struct ClimbGap
    {
        public int StateKey;
        public float Left, Right, Bottom, Top;
    }
}
