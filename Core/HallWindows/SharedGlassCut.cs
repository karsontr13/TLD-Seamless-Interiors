using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class SharedGlassCut
    {
        public int[] Base;
        public readonly Dictionary<WindowSash, HashSet<int>> Hidden = new Dictionary<WindowSash, HashSet<int>>();
    }
}
