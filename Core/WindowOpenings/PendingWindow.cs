using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal struct PendingWindow
    {
        public GlassPiece Lead;
        public float Lower, Upper, Bottom, Top, Depth;
    }
}
