using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    internal class ProbeSet
    {
        public Vector3[] Positions;
        public float[] Coeffs;   // 27 per probe: [rgb][9]
    }
}
