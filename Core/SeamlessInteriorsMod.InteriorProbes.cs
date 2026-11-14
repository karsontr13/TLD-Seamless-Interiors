using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── INTERIOR LIGHT PROBES (dark mode) ───
        // In the vanilla interior, doors, stoves and items take their indirect light from the
        // scene's baked probes. A clone sits in the region scene, which has none, so everything
        // that is not lightmapped went black. The interior's probes are read once at load and
        // fed to each renderer of the building the player is in, sampled at its clone-local
        // position (= the interior scene's own coordinates).

        private class ProbeSet
        {
            public Vector3[] Positions;
            public float[] Coeffs;   // 27 per probe: [rgb][9]
        }

        private static readonly Dictionary<string, ProbeSet> s_InteriorProbes = new Dictionary<string, ProbeSet>();

        internal static void CaptureInteriorProbes(string sceneName, UnityEngine.SceneManagement.Scene scene)
        {
            if (string.IsNullOrEmpty(sceneName) || s_InteriorProbes.ContainsKey(sceneName) || !scene.IsValid()) return;

            LightProbes probes = LightProbes.GetSharedLightProbesForScene(scene);
            if (probes == null || probes.count == 0) return;

            var position = probes.positions;
            var baked = probes.bakedProbes;
            int probeCount = Mathf.Min(position.Length, baked.Length);
            if (probeCount == 0) return;

            var set = new ProbeSet { Positions = new Vector3[probeCount], Coeffs = new float[probeCount * 27] };
            for (int index = 0; index < probeCount; index++)
            {
                set.Positions[index] = position[index];
                SphericalHarmonicsL2 sphericalHarmonics = baked[index];
                for (int channel = 0; channel < 3; channel++)
                    for (int deepIndex = 0; deepIndex < 9; deepIndex++)
                        set.Coeffs[index * 27 + channel * 9 + deepIndex] = sphericalHarmonics[channel, deepIndex];
            }
            s_InteriorProbes[sceneName] = set;
            ModLogger.Info($"[INTERIOR-PROBES] {sceneName}: {probeCount} probes read.");
        }

        // Does this room light its own objects from its baked probes (TickInteriorProbes)? Then the ambient
        // probe in force is not theirs to lose (ClonedInteriorLightingGuard.KeepExteriorProbeInForce).
        internal static bool RoomHasItsOwnProbes(SeamlessInteriorInstance instance)
        {
            return instance != null && instance.Config != null && s_InteriorProbes.ContainsKey(instance.Config.InteriorSceneBaseName ?? "");
        }

        // Inverse-distance blend of the 4 nearest probes, plain managed math.
        private static void SampleProbes(ProbeSet set, Vector3 samplePoint, float[] outCoeffs)
        {
            int[] best = { -1, -1, -1, -1 };
            float[] bestDistances = { float.MaxValue, float.MaxValue, float.MaxValue, float.MaxValue };
            var position = set.Positions;
            for (int index = 0; index < position.Length; index++)
            {
                float squaredDistance = (position[index] - samplePoint).sqrMagnitude;
                if (squaredDistance >= bestDistances[3]) continue;
                int deepIndex = 3;
                while (deepIndex > 0 && squaredDistance < bestDistances[deepIndex - 1]) { bestDistances[deepIndex] = bestDistances[deepIndex - 1]; best[deepIndex] = best[deepIndex - 1]; deepIndex--; }
                bestDistances[deepIndex] = squaredDistance; best[deepIndex] = index;
            }

            System.Array.Clear(outCoeffs, 0, 27);
            float wsum = 0f;
            for (int deepIndex = 0; deepIndex < 4; deepIndex++)
            {
                if (best[deepIndex] < 0) continue;
                float weight = 1f / (Mathf.Sqrt(bestDistances[deepIndex]) + 0.05f);
                wsum += weight;
                int offset = best[deepIndex] * 27;
                for (int innerIndex = 0; innerIndex < 27; innerIndex++) outCoeffs[innerIndex] += set.Coeffs[offset + innerIndex] * weight;
            }
            if (wsum > 0f) for (int innerIndex = 0; innerIndex < 27; innerIndex++) outCoeffs[innerIndex] /= wsum;
        }

        private static readonly int s_SHAr = Shader.PropertyToID("unity_SHAr");
        private static readonly int s_SHAg = Shader.PropertyToID("unity_SHAg");
        private static readonly int s_SHAb = Shader.PropertyToID("unity_SHAb");
        private static readonly int s_SHBr = Shader.PropertyToID("unity_SHBr");
        private static readonly int s_SHBg = Shader.PropertyToID("unity_SHBg");
        private static readonly int s_SHBb = Shader.PropertyToID("unity_SHBb");
        private static readonly int s_SHC = Shader.PropertyToID("unity_SHC");
        private static readonly int s_ProbesOcclusion = Shader.PropertyToID("unity_ProbesOcclusion");

        // The shader-side layout Unity itself writes for a probe (vectors, no struct arrays).
        private static void WriteSphericalHarmonicsVectors(MaterialPropertyBlock propertyBlock, float[] coefficients)
        {
            int[] firstBandPropertyIds = { s_SHAr, s_SHAg, s_SHAb };
            int[] secondBandPropertyIds = { s_SHBr, s_SHBg, s_SHBb };
            for (int channel = 0; channel < 3; channel++)
            {
                int offset = channel * 9;
                propertyBlock.SetVector(firstBandPropertyIds[channel], new Vector4(coefficients[offset + 3], coefficients[offset + 1], coefficients[offset + 2], coefficients[offset + 0] - coefficients[offset + 6]));
                propertyBlock.SetVector(secondBandPropertyIds[channel], new Vector4(coefficients[offset + 4], coefficients[offset + 5], coefficients[offset + 6] * 3f, coefficients[offset + 7]));
            }
            propertyBlock.SetVector(s_SHC, new Vector4(coefficients[8], coefficients[17], coefficients[26], 1f));
            propertyBlock.SetVector(s_ProbesOcclusion, Vector4.one);
        }

        private const int PROBE_RENDERERS_PER_FRAME = 40;
        private const float PROBE_RESCAN_SECONDS = 2f;

        private static SeamlessInteriorInstance s_ProbeTarget;
        private static Renderer[] s_ProbeQueue;
        private static int s_ProbeCursor;
        private static float s_ProbeNextScan;
        private static readonly float[] s_ProbeScratch = new float[27];
        private static MaterialPropertyBlock s_ProbeMpb;

        // Called every frame: works through the building the player is in, a slice at a time.
        internal static void TickInteriorProbes()
        {
            SeamlessInteriorInstance instance = IsDarkAtmosphereMode ? ClonedInteriorLightingGuard.Owner : null;
            if (instance == null || !IsAliveDirect(instance.MasterInterior) || instance.Config == null) { s_ProbeTarget = null; return; }

            ProbeSet set;
            if (!s_InteriorProbes.TryGetValue(instance.Config.InteriorSceneBaseName ?? "", out set)) return;

            if (!ReferenceEquals(instance, s_ProbeTarget) || (s_ProbeQueue != null && s_ProbeCursor >= s_ProbeQueue.Length && Time.time >= s_ProbeNextScan))
            {
                s_ProbeTarget = instance;
                s_ProbeQueue = instance.MasterInterior.GetComponentsInChildren<Renderer>(false);
                s_ProbeCursor = 0;
                s_ProbeNextScan = Time.time + PROBE_RESCAN_SECONDS;
            }
            if (s_ProbeQueue == null || s_ProbeCursor >= s_ProbeQueue.Length) return;
            if (s_ProbeMpb == null) s_ProbeMpb = new MaterialPropertyBlock();

            Transform masterTransform = instance.MasterInterior.transform;
            int end = System.Math.Min(s_ProbeQueue.Length, s_ProbeCursor + PROBE_RENDERERS_PER_FRAME);
            for (; s_ProbeCursor < end; s_ProbeCursor++)
            {
                Renderer renderer = s_ProbeQueue[s_ProbeCursor];
                try { ApplyInteriorProbe(instance, set, masterTransform, renderer); }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[INTERIOR-PROBES] {instance.Config.ResolvedInstanceId}: {exception.Message}");
                    s_ProbeCursor = s_ProbeQueue.Length;
                    return;
                }
            }
        }

        private static void ApplyInteriorProbe(SeamlessInteriorInstance instance, ProbeSet set, Transform masterTransform, Renderer renderer)
        {
            // Runs on 40 renderers a frame, every frame, so no Unity "== null" and no Unity vector math: each
            // leaves garbage in the game (NoGarbageMath.cs). TryCast answers a C# null when the cast fails.
            if (!IsAliveDirect(renderer)) return;
            if ((object)renderer.TryCast<MeshRenderer>() == null && (object)renderer.TryCast<SkinnedMeshRenderer>() == null) return;

            int id = renderer.GetInstanceID();
            Vector3 local = masterTransform.InverseTransformPoint(renderer.bounds.m_Center);

            ProbedRenderer done;
            if (instance.ProbedRenderers.TryGetValue(id, out done))
            {
                // Already lit; only an object that moved needs a new sample.
                if (NoGarbageMath.SquaredLength(NoGarbageMath.Sub(done.Local, local)) < 0.25f) return;
            }
            else
            {
                LightProbeUsage usage = renderer.lightProbeUsage;
                if (usage == LightProbeUsage.Off || usage == LightProbeUsage.CustomProvided) return;
                if (renderer.lightmapIndex >= 0 && renderer.lightmapIndex < 65534) return;
                if (renderer.HasPropertyBlock()) return;   // someone else's block: left alone, cannot be restored
                done = new ProbedRenderer { Renderer = renderer, Usage = usage };
            }

            SampleProbes(set, local, s_ProbeScratch);
            s_ProbeMpb.Clear();
            WriteSphericalHarmonicsVectors(s_ProbeMpb, s_ProbeScratch);
            renderer.SetPropertyBlock(s_ProbeMpb);
            renderer.lightProbeUsage = LightProbeUsage.CustomProvided;

            done.Local = local;
            instance.ProbedRenderers[id] = done;
        }

        // Safehouse customization swaps each outlined renderer's block for its own, dropping our probe:
        // decorations went black (player report, 2026-10-20). Put the probe back into its block.
        private static MaterialPropertyBlock s_ProbeMergeMpb;

        // The vanilla callers inline their own helpers; Utils.ApplyPropertyBlockToRenderers is where the blocks land.
        internal static void ReapplyInteriorProbes(Il2CppSystem.Collections.Generic.List<Renderer> renderers)
        {
            ProbeSet set;
            SeamlessInteriorInstance instance = ProbeMergeTarget(out set);
            if (renderers == null || instance == null) return;
            for (int index = 0; index < renderers.Count; index++)
            {
                Renderer renderer = renderers[index];
                ProbedRenderer done;
                if (renderer != null && instance.ProbedRenderers.TryGetValue(renderer.GetInstanceID(), out done)) MergeInteriorProbe(set, done);
            }
        }

        // Start and stop of customization touch every decoration at once.
        internal static void ReapplyAllInteriorProbes()
        {
            ProbeSet set;
            SeamlessInteriorInstance instance = ProbeMergeTarget(out set);
            if (instance == null) return;
            foreach (var done in instance.ProbedRenderers.Values)
                if (done.Renderer != null) MergeInteriorProbe(set, done);
        }

        private static SeamlessInteriorInstance ProbeMergeTarget(out ProbeSet set)
        {
            set = null;
            SeamlessInteriorInstance instance = s_ProbeTarget;
            if (instance == null || instance.MasterInterior == null || instance.Config == null || instance.ProbedRenderers.Count == 0) return null;
            if (!s_InteriorProbes.TryGetValue(instance.Config.InteriorSceneBaseName ?? "", out set)) return null;
            if (s_ProbeMergeMpb == null) s_ProbeMergeMpb = new MaterialPropertyBlock();
            return instance;
        }

        private static void MergeInteriorProbe(ProbeSet set, ProbedRenderer done)
        {
            Renderer renderer = done.Renderer;
            renderer.GetPropertyBlock(s_ProbeMergeMpb);
            SampleProbes(set, done.Local, s_ProbeScratch);
            WriteSphericalHarmonicsVectors(s_ProbeMergeMpb, s_ProbeScratch);
            renderer.SetPropertyBlock(s_ProbeMergeMpb);
        }

        // Outdoor mode: every renderer goes back to what the scene shipped.
        internal static void RestoreInteriorProbes(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.ProbedRenderers.Count == 0) return;
            foreach (var done in instance.ProbedRenderers.Values)
            {
                Renderer renderer = done.Renderer;
                if (renderer == null) continue;
                try { renderer.SetPropertyBlock(null); renderer.lightProbeUsage = done.Usage; }
                catch { }
            }
            instance.ProbedRenderers.Clear();
            if (ReferenceEquals(instance, s_ProbeTarget)) s_ProbeTarget = null;
        }
    }

    public class LightmappedRenderer
    {
        public Renderer Renderer;
        public int Index;
        public Material[] Baked;
        public Material[] Stripped;   // null when no material had LIGHTMAP_ON
    }

    public class ProbedRenderer
    {
        public Renderer Renderer;
        public LightProbeUsage Usage;
        public Vector3 Local;
    }
}
