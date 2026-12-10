using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Where a sliding sash's pane meets the fixed pane: along the sash's slide, metres from the glass centre.
    internal struct GlassSplit
    {
        public Vector3 SashUp;
        public float Seam;
    }
}
