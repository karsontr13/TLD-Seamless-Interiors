using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.ModularElectrolizer;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SeamlessInteriors
{
    internal sealed class ReplayTarget
    {
        internal readonly string Label;
        internal readonly MethodInfo Method;

        internal ReplayTarget(string label, MethodInfo method)
        {
            Label = label;
            Method = method;
        }
    }
}
