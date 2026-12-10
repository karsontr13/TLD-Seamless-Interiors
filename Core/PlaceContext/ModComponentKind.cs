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
    internal sealed class ModComponentKind
    {
        internal string Name;
        internal Action<object> Update;
        internal int Errors;
        internal bool Failed;
    }
}
