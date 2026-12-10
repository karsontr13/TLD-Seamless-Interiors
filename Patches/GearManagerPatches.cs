using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // GearManager.Deserialize deletes every active gear item first, so it is deferred while an interior scene is being pulled in and replayed straight after; TargetMethods is used because the method is overloaded.
    [HarmonyLib.HarmonyPatch]
    public class PreventGearManagerDuplicationPatch
    {
        public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var method in typeof(Il2Cpp.GearManager).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (method.Name == "Deserialize")
                {
                    yield return method;
                }
            }
        }

        // What was blocked, kept with its method so it can be replayed through the original MethodBase; a list, not a single slot, so a second blocked call does not overwrite the first.
        private class DeferredCall
        {
            public System.Reflection.MethodBase Method;
            public object[] Args;
        }

        private static readonly System.Collections.Generic.List<DeferredCall> s_Deferred =
            new System.Collections.Generic.List<DeferredCall>();

        public static bool HasDeferred { get { return s_Deferred.Count > 0; } }

        public static bool Prefix(System.Reflection.MethodBase __originalMethod, object[] __args)
        {
            // Blocked only while an interior scene is actually loading, since the game uses this call to restore the region's loose gear.
            if (!SeamlessInteriorsMod.IsLoadingInteriorScene) return true;

            // What is blocked is not thrown away: the payload is kept and replayed when the scene load is done.
            s_Deferred.Add(new DeferredCall { Method = __originalMethod, Args = __args });

            ModLogger.Warning($"[GEAR-DEFER] GearManager.Deserialize was blocked while an interior scene was loading; it will run again once the scene has loaded. ({__originalMethod?.Name})");
            return false;
        }

        // Called once the interior scene load window has closed, and from OnUpdate every half second whenever something is queued and no interior scene is loading.
        public static void ReplayIfDeferred()
        {
            if (s_Deferred.Count == 0) return;

            // Taken and cleared BEFORE the calls: a replay goes back through this same
            // prefix, and nothing must be able to queue itself in a loop.
            var pending = s_Deferred.ToArray();
            s_Deferred.Clear();

            foreach (var call in pending)
            {
                if (call == null || call.Method == null) continue;

                try
                {
                    call.Method.Invoke(null, call.Args);
                    ModLogger.Info($"[GEAR-DEFER] The deferred GearManager.Deserialize was executed. ({call.Method.Name})");
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce("[GEAR-DEFER] The deferred call failed", exception);
                }
            }
        }

        // The region those payloads belong to is being torn down, so replaying them
        // would spawn the OLD region's gear into the new one.
        public static void DiscardDeferred()
        {
            if (s_Deferred.Count == 0) return;

            ModLogger.Warning($"[GEAR-DEFER] The region is changing, {s_Deferred.Count} deferred GearManager.Deserialize calls that never ran were dropped.");
            s_Deferred.Clear();
        }
    }

    // The region's loose gear holds the game's copies of room items; one with live physics
    // (the ballistic vest) must stay where it was saved (see FreezeGearPhysics).
    [HarmonyLib.HarmonyPatch]
    public class FreezeRestoredGearPhysicsPatch
    {
        public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            return PreventGearManagerDuplicationPatch.TargetMethods();
        }

        public static void Postfix()
        {
            SeamlessInteriorsMod.FreezeRestoredGearPhysics();
        }
    }

    // Prune dangling entries from GearManager.m_Gear before it serializes, as FixPlaceableManagerSerializeInventoryPatch does for placeables (see GearLeak.cs).
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GearManager), nameof(Il2Cpp.GearManager.Serialize))]
    public class PruneDeadGearBeforeSerializePatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.PruneDeadGearManagerEntries();
            SeamlessInteriorsMod.KeepCloneGearOutOfGameSave();
        }

        // Always, even when the write throws: the room's items go back on the game's list.
        public static System.Exception Finalizer(System.Exception __exception)
        {
            SeamlessInteriorsMod.PutCloneGearBack();
            return __exception;
        }
    }
}
