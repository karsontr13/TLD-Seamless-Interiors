#if SI_MULTIPLAYER
using Il2Cpp;
using MelonLoader;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class CallRedirect
    {
        internal string Label;
        internal MethodInfo Original;
        internal MethodInfo Replacement;
        internal int Methods;

        public override string ToString() { return $"{Label} in {Methods} methods"; }
    }
}
#endif
