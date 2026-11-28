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
    // 13bit Multiplayer shares one world per region, so it is shown the whole region.
    // It has no API: its methods are patched by name, only while it is installed.
    internal static class MultiplayerCompat
    {
        private const string TAG = "[MULTIPLAYER]";
        private const string MOD_NAME = "13bit Multiplayer";
        // The mod's own code; the network library packed into it is left alone.
        private const string OWN_CODE_NAMESPACE = "TLDMultiplayer";

        internal static bool IsInstalled { get; private set; }
        internal static Assembly ModAssembly { get; private set; }

        private static readonly List<CallRedirect> s_Redirects = new List<CallRedirect>();

        internal static void Detect()
        {
            foreach (MelonBase melon in MelonBase.RegisteredMelons)
            {
                if (melon == null || melon.Info == null || melon.Info.Name != MOD_NAME) continue;
                IsInstalled = true;
                ModAssembly = melon.GetType().Assembly;
                ModLogger.Info($"{TAG} {MOD_NAME} {melon.Info.Version} found.");
            }
        }

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            Detect();
            if (!IsInstalled) return;

            var missing = new List<string>();
            RedirectGameCalls(harmony, missing);

            if (missing.Count == 0)
                ModLogger.Info($"{TAG} Compatibility installed ({string.Join(", ", s_Redirects)}).");
            else
                ModLogger.Error($"{TAG} This version of {MOD_NAME} is not supported; playing both together can delete items and furniture. Missing: {string.Join(", ", missing)}");
        }

        // ─── Patching ───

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
    }
}
