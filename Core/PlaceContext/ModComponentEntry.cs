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
    internal sealed class ModComponentEntry
    {
        internal MonoBehaviour Behaviour;
        internal ModComponentKind Kind;
        internal bool Checked;
        internal bool WorldObject;
        internal bool Started;
        internal bool DisabledBySI;
        internal float LastTick;
    }
}
