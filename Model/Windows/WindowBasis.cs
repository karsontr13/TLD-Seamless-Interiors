using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // A window's middle and its three directions in the world.
    internal struct WindowBasis
    {
        public Vector3 Center;
        public Vector3 Right;
        public Vector3 Up;
        public Vector3 Outward;
    }
}
