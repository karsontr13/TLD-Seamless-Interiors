using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // What was blocked, kept with its method so it can be replayed through the original MethodBase; a list, not a single slot, so a second blocked call does not overwrite the first.
    internal class DeferredCall
    {
        public System.Reflection.MethodBase Method;
        public object[] Args;
    }
}
