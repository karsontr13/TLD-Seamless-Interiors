using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class FrameCutRecord
    {
        public int[][] Base;
        public readonly Dictionary<WindowSash, Dictionary<int, HashSet<int>>> Hidden = new Dictionary<WindowSash, Dictionary<int, HashSet<int>>>();
    }
}
