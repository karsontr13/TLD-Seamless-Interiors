using Il2Cpp;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SeamlessInteriors
{
    // 13bit Multiplayer shares one world per region, so it is shown the whole region, fully built.
    // It has no API: its methods are patched by name, only while it is installed.
    internal static class MultiplayerCompat
    {
        private const string TAG = "[MULTIPLAYER]";
        private const string MOD_NAME = "13bit Multiplayer";
        private const string WORLD_NAMESPACE = "TLDMultiplayer.Network.World.";
        private const string NETWORK_NAMESPACE = "TLDMultiplayer.Network.";
        // The mod's own code; the network library packed into it is left alone.
        private const string OWN_CODE_NAMESPACE = "TLDMultiplayer";

        internal static bool IsInstalled { get; private set; }
        internal static Assembly ModAssembly { get; private set; }

        private static Type s_WorldSyncType;
        private static readonly List<CallRedirect> s_Redirects = new List<CallRedirect>();

        private const float WAITING_REPORT_SECONDS = 15f;
        private static float s_NextWaitingReport;
        private static bool s_ReportedReady;
        private static readonly HashSet<string> s_ReportedErrors = new HashSet<string>();

        // Called before the first building is built, so the build settings are already forced then.
        internal static void Detect()
        {
            foreach (MelonBase melon in MelonBase.RegisteredMelons)
            {
                if (melon == null || melon.Info == null || melon.Info.Name != MOD_NAME) continue;
                IsInstalled = true;
                ModAssembly = melon.GetType().Assembly;
                ModLogger.Info($"{TAG} {MOD_NAME} {melon.Info.Version} found: every building of a region is built and filled while it loads.");
            }
        }

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            Detect();
            if (!IsInstalled) return;

            var missing = new List<string>();
            s_WorldSyncType = ModAssembly.GetType(WORLD_NAMESPACE + "WorldSync");

            RedirectGameCalls(harmony, missing);
            Patch(harmony, s_WorldSyncType, "Update", nameof(HoldSyncUntilRoomsReady), null, missing);

            if (missing.Count == 0)
                ModLogger.Info($"{TAG} Compatibility installed ({string.Join(", ", s_Redirects)}).");
            else
                ModLogger.Error($"{TAG} This version of {MOD_NAME} is not supported; playing both together can delete items and furniture. Missing: {string.Join(", ", missing)}");
        }

        // ─── Patching ───

        private static void Patch(HarmonyLib.Harmony harmony, Type type, string methodName, string prefixName, string postfixName, List<string> missing)
        {
            string label = (type != null ? type.Name : "?") + "." + methodName;
            try
            {
                MethodInfo target = type != null ? AccessTools.Method(type, methodName) : null;
                if (target == null) { missing.Add(label); return; }
                harmony.Patch(target, prefixName != null ? Hook(prefixName) : null, postfixName != null ? Hook(postfixName) : null);
            }
            catch (Exception exception)
            {
                missing.Add($"{label} ({exception.Message})");
            }
        }

        private static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(MultiplayerCompat).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
        }

        private sealed class CallRedirect
        {
            internal string Label;
            internal MethodInfo Original;
            internal MethodInfo Replacement;
            internal int Methods;

            public override string ToString() { return $"{Label} in {Methods} methods"; }
        }

        private static void AddRedirect(string label, MethodInfo original, string replacementName, List<string> missing)
        {
            MethodInfo replacement = AccessTools.Method(typeof(SeamlessInteriorsMod), replacementName);
            if (original == null || replacement == null) { missing.Add(label); return; }
            s_Redirects.Add(new CallRedirect { Label = label, Original = original, Replacement = replacement });
        }

        // Inside a building SI shows mods the interior's scene name, which would split the one shared world.
        // The mod's own reads are therefore answered by SI.
        private static void RedirectGameCalls(HarmonyLib.Harmony harmony, List<string> missing)
        {
            AddRedirect("real scene name", AccessTools.PropertyGetter(typeof(GameManager), "m_ActiveScene"),
                nameof(SeamlessInteriorsMod.RealActiveSceneName), missing);

            Type[] types;
            try { types = ModAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException exception) { types = exception.Types; }

            foreach (Type type in types)
            {
                if (type == null || type.ContainsGenericParameters) continue;
                if (type.Namespace == null || !type.Namespace.StartsWith(OWN_CODE_NAMESPACE, StringComparison.Ordinal)) continue;
                foreach (MethodInfo method in type.GetMethods(AccessTools.allDeclared))
                {
                    if (method.ContainsGenericParameters || method.GetMethodBody() == null) continue;
                    try { RedirectCallsIn(harmony, method); }
                    catch (Exception exception) { missing.Add($"{type.Name}.{method.Name} ({exception.Message})"); }
                }
            }

            foreach (CallRedirect redirect in s_Redirects)
                if (redirect.Methods == 0) missing.Add(redirect.Label);
        }

        private static void RedirectCallsIn(HarmonyLib.Harmony harmony, MethodInfo method)
        {
            bool any = false;
            foreach (KeyValuePair<OpCode, object> instruction in PatchProcessor.ReadMethodBody(method))
            {
                foreach (CallRedirect redirect in s_Redirects)
                    if (redirect.Original.Equals(instruction.Value)) any = true;
            }
            if (!any) return;

            foreach (CallRedirect redirect in s_Redirects)
                if (Calls(method, redirect.Original)) redirect.Methods++;
            harmony.Patch(method, transpiler: Hook(nameof(AnswerGameCalls)));
        }

        private static bool Calls(MethodBase method, MethodInfo called)
        {
            foreach (KeyValuePair<OpCode, object> instruction in PatchProcessor.ReadMethodBody(method))
                if (called.Equals(instruction.Value)) return true;
            return false;
        }

        private static IEnumerable<CodeInstruction> AnswerGameCalls(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                foreach (CallRedirect redirect in s_Redirects)
                {
                    if (!redirect.Original.Equals(instruction.operand)) continue;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = redirect.Replacement;
                    break;
                }
                yield return instruction;
            }
        }

        // ─── Shared world ───

        // The mod compares the world with its record once per region; a room built or filled later would read as changes.
        // Until then the mod is told there is no world, so it also drops the previous region's state.
        private static void HoldSyncUntilRoomsReady(ref string __0)
        {
            if (__0 == null) return;

            string waitingFor;
            if (SeamlessInteriorsMod.AreRegionRoomsReady(__0, out waitingFor))
            {
                if (!s_ReportedReady) ModLogger.Info($"{TAG} Every building is ready; the world is shared.");
                s_ReportedReady = true;
                return;
            }

            s_ReportedReady = false;
            if (Time.unscaledTime >= s_NextWaitingReport)
            {
                s_NextWaitingReport = Time.unscaledTime + WAITING_REPORT_SECONDS;
                ModLogger.Info($"{TAG} The world is not shared yet, waiting for {waitingFor}.");
            }
            __0 = null;
        }

        private static void ReportOnce(string what, Exception exception)
        {
            if (s_ReportedErrors.Add(what + exception.GetType().Name))
                ModLogger.Warning($"{TAG} {what} failed: {exception}");
        }
    }
}
