using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.Injection;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class PlaceSnapshot
    {
        internal string Building;
        internal bool Indoor;
        internal string Scene;
        // The loaded region whose name reads as Scene.
        internal string Region;
        internal float Temperature;
    }
}
