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
    // What mods did while a building loaded for them, undone when it unloads.
    internal sealed class ModLoadRecord
    {
        internal readonly string BuildingId;
        internal readonly List<GameObject> Created = new List<GameObject>();
        internal readonly List<KeyValuePair<GameObject, bool>> ActiveBefore = new List<KeyValuePair<GameObject, bool>>();
        internal readonly HashSet<int> Seen = new HashSet<int>();

        internal ModLoadRecord(string buildingId) { BuildingId = buildingId; }
    }
}
