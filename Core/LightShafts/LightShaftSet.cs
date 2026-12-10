using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class LightShaftSet
    {
        internal GameObject Clone;
        internal readonly List<LightShaftGimble> Gimbles = new List<LightShaftGimble>();
        internal readonly List<LightShaftTod> Tods = new List<LightShaftTod>();
        internal float NextMeshCheck;
    }
}
