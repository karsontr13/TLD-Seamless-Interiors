using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class DimmedShaft
    {
        internal Light Light;
        internal bool LightWasOn;
        internal float External;
        internal readonly List<Renderer> Meshes = new List<Renderer>();
    }
}
