using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The plane a sash is measured in: its origin, two axes along the glass and the way out.
    internal struct SashAxes
    {
        public Vector3 Origin;
        public Vector3 First;
        public Vector3 Second;
        public Vector3 Outward;
    }
}
