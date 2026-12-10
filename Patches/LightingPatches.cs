using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class ClonedInteriorLightingGuard
    {

        public static readonly bool BlockOwnerLightmapTint = false;

        public static readonly bool EnforceOwnerAmbientEveryFrame = true;

        // ─── Ownership state ───

        private static SeamlessInteriorInstance s_Owner;

        // The values the owner wrote to the global ambient MOST RECENTLY (indoor look).
        private static bool s_HasOwnerAmbient;
        private static AmbientState s_OwnerAmbient;

        // The values from just before the player entered the clone (outdoor look), re-applied once on the way out.
        private static bool s_HasExteriorAmbient;
        private static AmbientState s_ExteriorAmbient;

        // The outdoor ambient light, for what outdoor light falls on inside a room (the window frost).
        public static bool TryGetExteriorLight(out Color light)
        {
            // Until a room writes its own ambient (never in Outdoor Lighting) the outdoor writer's live value is in force; the copy taken on the way in goes stale.
            if (!OwnerAmbientEstablished) { light = RenderSettings.ambientLight; return true; }
            light = s_HasExteriorAmbient ? s_ExteriorAmbient.Light : Color.black;
            return s_HasExteriorAmbient;
        }

        // The owner's write window: open while a lighting manager's ambient call is in progress, so the Utils.SetAmbientLight* patch can tell the owner's writes from other writers'.
        private static int s_OwnerWriteDepth;
        private static int s_OwnerWriteFrame = -1;

        // The ambient state from just before the window opened; if it is unchanged when the window closes, the manager wrote nothing (comparing only ambientLight fails in Trilight/Gradient mode).
        private static AmbientState s_AmbientBeforeOwnerWrite;

        // Does the owning clone have NO TodAmbientLight of its own? If so its manager
        // inevitably writes the outside world's ambient, and those writes cannot be trusted.
        private static bool s_OwnerAmbientOrphan;

        // The interior ambient each instance established most recently, applied the moment ownership is taken back.
        private static readonly System.Collections.Generic.Dictionary<string, AmbientState> s_AmbientByInstance =
            new System.Collections.Generic.Dictionary<string, AmbientState>();

        public static SeamlessInteriorInstance Owner { get { return s_Owner; } }

        public static bool IsOwner(SeamlessInteriorInstance instance)
        {
            return instance != null && ReferenceEquals(instance, s_Owner);
        }

        public static bool OwnerAmbientEstablished
        {
            get { return s_Owner != null && s_HasOwnerAmbient; }
        }

        public static bool OwnerAmbientOrphan
        {
            get { return s_Owner != null && s_OwnerAmbientOrphan; }
        }

        // ─── Per-frame ownership check (called from SeamlessInteriorsMod.OnUpdate) ───

        public static void Tick()
        {
            SeamlessInteriorInstance next = ResolveOwner();
            if (ReferenceEquals(next, s_Owner))
            {
                MaybeApplyLateFallback();
                KeepExteriorProbeInForce();
                return;
            }

            SeamlessInteriorInstance previous = s_Owner;

            s_Owner = next;
            s_HasOwnerAmbient = false;
            s_OwnerWriteDepth = 0;
            s_OwnerSince = Time.time;
            s_LateFallbackLogged = false;

            if (previous == null && next != null)
            {
                // Outside -> inside: back up the outdoor ambient (restored on the way out).
                s_ExteriorAmbient = AmbientState.Capture();
                s_HasExteriorAmbient = true;

                if (SeamlessInteriorsMod.s_DebugBounds)
                    ModLogger.Info($"[LIGHT-OWNER] {next.Config.ResolvedInstanceId} took ownership of the global lighting.");
            }
            else if (next == null)
            {
                // Inside -> outside: put the outdoor values back immediately.
                if (s_HasExteriorAmbient) s_ExteriorAmbient.Apply();
                // The room's manager left its tint in _LightingStrength; vanilla resets it on the region load.
                Il2Cpp.LightingManager.SetLightingStrengthDefault();

                if (SeamlessInteriorsMod.s_DebugBounds)
                    ModLogger.Info($"[LIGHT-OWNER] Ownership released ({(previous != null ? previous.Config.ResolvedInstanceId : "?")}), the outside-world ambient was restored.");
            }
            else if (SeamlessInteriorsMod.s_DebugBounds)
            {
                // Interior to interior (e.g. the basement door). The outdoor backup is kept.
                ModLogger.Info($"[LIGHT-OWNER] Ownership handed over: {(previous != null ? previous.Config.ResolvedInstanceId : "?")} -> {next.Config.ResolvedInstanceId}");
            }

            // Ownership taken: bind the managers to the clone's own ambient object (DarkLightingManager.Start() has run by now).
            s_OwnerAmbientOrphan = false;
            if (next != null)
            {
                s_OwnerAmbientOrphan = !SeamlessInteriorsMod.BindLightingManagersToOwnAmbient(next);
            }

            // If this interior established an ambient before, re-apply it right away instead of waiting for an unreliable manager write.
            if (next != null)
            {
                AmbientState cached;
                if (s_AmbientByInstance.TryGetValue(next.Config.ResolvedInstanceId, out cached))
                {
                    cached.Apply();
                    s_OwnerAmbient = cached;
                    s_HasOwnerAmbient = true;

                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info($"[LIGHT-OWNER] {next.Config.ResolvedInstanceId}: the interior ambient left over from the previous visit was reapplied.");
                }
            }

            // Last resort: with no TodAmbientLight of its own, the outdoor ambient is darkened and applied by the mod.
            if (next != null && s_OwnerAmbientOrphan && !s_HasOwnerAmbient)
                ApplyDarkFallbackAmbient(next, "no TodAmbientLight in the clone scene");
        }

        private static void MaybeApplyLateFallback()
        {
            if (s_Owner == null || s_HasOwnerAmbient) return;
            if (Time.time - s_OwnerSince < LATE_FALLBACK_DELAY) return;

            ApplyDarkFallbackAmbient(s_Owner, "yonetici ambient yazmadi");
        }

        private static void ApplyDarkFallbackAmbient(SeamlessInteriorInstance instance, string reason)
        {
            AmbientState fallback = AmbientState.Capture(false);
            fallback.Light = ScaleColor(fallback.Light, FALLBACK_DARK_FACTOR);
            fallback.Sky = ScaleColor(fallback.Sky, FALLBACK_DARK_FACTOR);
            fallback.Equator = ScaleColor(fallback.Equator, FALLBACK_DARK_FACTOR);
            fallback.Ground = ScaleColor(fallback.Ground, FALLBACK_DARK_FACTOR);
            fallback.Intensity *= FALLBACK_DARK_FACTOR;
            fallback.Apply();

            s_OwnerAmbient = fallback;
            s_HasOwnerAmbient = true;

            // Deliberately not cached: the value was derived from the ambient of the moment, so it is recomputed on every entry.

            if (!s_LateFallbackLogged)
            {
                s_LateFallbackLogged = true;
                ModLogger.Warning($"[LIGHT-OWNER] {instance.Config.ResolvedInstanceId}: {reason}, the outside ambient was darkened by x{FALLBACK_DARK_FACTOR} (last resort).");
            }
        }

        private static readonly float LATE_FALLBACK_DELAY = 1.5f;

        private static readonly float FALLBACK_DARK_FACTOR = 0.30f;

        // When ownership was taken (for the delayed safety net).
        private static float s_OwnerSince;
        private static bool s_LateFallbackLogged;

        private static Color ScaleColor(Color color, float factor)
        {
            return new Color(color.r * factor, color.g * factor, color.b * factor, color.a);
        }

        private const float OWNER_FALLBACK_MAXIMUM_DISTANCE = 40f;

        private static SeamlessInteriorInstance ResolveOwner()
        {
            // In Outdoor mode interiors deliberately use the outdoor light - no owner.
            if (!SeamlessInteriorsMod.IsDarkAtmosphereMode) return null;

            // On the fields and without Unity's null tests: those leave garbage every frame (NoGarbageMath.cs).
            Vector3 position = new Vector3(0f, 0f, 0f);
            bool hasPosition = false;
            Transform playerTransform = Il2Cpp.GameManager.GetPlayerTransform();
            if (NoGarbageMath.IsAlive(playerTransform))
            {
                position = playerTransform.position;
                hasPosition = true;
            }

            SeamlessInteriorInstance nearestActive = null;
            float nearestDistance = float.MaxValue;

            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (instance == null || !NoGarbageMath.IsAlive(instance.MasterInterior)) continue;
                if (!instance.MasterInterior.activeSelf) continue;

                if (hasPosition && instance.IsPositionInVolume(position, 1.0f)) return instance;

                // Backup candidate in case the volume test misses.
                float squaredDistance = hasPosition
                    ? NoGarbageMath.SquaredLength(NoGarbageMath.Sub(instance.MasterInterior.transform.position, position))
                    : 0f;
                if (squaredDistance < nearestDistance)
                {
                    nearestDistance = squaredDistance;
                    nearestActive = instance;
                }
            }

            // The volume test missed but the mod says the player is inside a clone: the owner is the nearest open clone, only if the player is actually near it.
            if (SeamlessInteriorsMod.s_IsPlayerInsideClone
                && nearestActive != null
                && nearestDistance <= OWNER_FALLBACK_MAXIMUM_DISTANCE * OWNER_FALLBACK_MAXIMUM_DISTANCE)
            {
                return nearestActive;
            }

            return null;
        }

        // ─── The owner's write window ───

        public static void BeginOwnerWrite()
        {
            // Frame stamp: if the original method throws, the Postfix never runs and the
            // counter would leak. Resetting on each new frame makes it self-healing.
            int frame = Time.frameCount;
            if (s_OwnerWriteFrame != frame)
            {
                s_OwnerWriteFrame = frame;
                s_OwnerWriteDepth = 0;
            }
            s_OwnerWriteDepth++;
            // Snapshot without reading the probe (expensive): for comparison only.
            s_AmbientBeforeOwnerWrite = AmbientState.Capture(false);
        }

        public static void EndOwnerWrite()
        {
            if (s_OwnerWriteDepth > 0) s_OwnerWriteDepth--;

            if (s_Owner == null) return;

            // NO ambient-related field changed: the manager really did not write.
            if (s_AmbientBeforeOwnerWrite.MatchesCurrent()) return;

            bool firstWrite = !s_HasOwnerAmbient;

            s_OwnerAmbient = AmbientState.Capture();
            s_HasOwnerAmbient = true;
            s_AmbientByInstance[s_Owner.Config.ResolvedInstanceId] = s_OwnerAmbient;

            // Diagnostics (F7): the moment the owner's ambient is first established. If
            // this line never appears, the interior's lighting manager is not writing ambient.
            if (firstWrite && SeamlessInteriorsMod.s_DebugBounds)
                ModLogger.Info($"[LIGHT-OWNER] {s_Owner.Config.ResolvedInstanceId}: the interior ambient was installed (mode={s_OwnerAmbient.Mode}, light={s_OwnerAmbient.Light}) - the outside-world writer is now blocked.");
        }

        // The outdoor ambient for the cameras that look out of the room's windows: swapped in around one window camera's render, and sampled once a second from the outdoor writer; a switch allows live comparison.
        public static bool ExteriorAmbientForViewsOut = true;

        private const float EXTERIOR_SAMPLE_INTERVAL = 1f;
        private static bool s_ViewOutSwapped;
        private static AmbientState s_AmbientBeforeViewOut;
        private static UnityEngine.Rendering.SphericalHarmonicsL2 s_ViewOutRoomProbe;
        private static bool s_ViewOutRoomProbeSaved;
        private static bool s_ExteriorSampling;
        private static int s_ExteriorSampleFrame;
        private static float s_ExteriorSampledAt = -1000f;
        private static AmbientState s_AmbientBeforeExteriorSample;

        // The outdoor probe stays in force for the whole frame, because the swap round a window camera does not reach the light an object takes from the ambient probe; only for a room that has interior probes (TickInteriorProbes).
        public static bool ExteriorProbeAllFrame = true;

        private static bool KeepsExteriorProbe
        {
            get
            {
                return ExteriorProbeAllFrame && ExteriorAmbientForViewsOut && s_Owner != null && s_HasOwnerAmbient
                       && s_HasExteriorAmbient && s_ExteriorAmbient.HasProbe && SeamlessInteriorsMod.RoomHasItsOwnProbes(s_Owner);
            }
        }

        // Every frame, from Tick and from the LateUpdate backstop, and after each window camera.
        private static void KeepExteriorProbeInForce()
        {
            if (s_ViewOutSwapped || !KeepsExteriorProbe) return;
            try { AmbientState.SetProbe(s_ExteriorAmbient.Probe); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LIGHT-OWNER] AmbientState.SetProbe failed", exception); }
        }

        public static void BeginExteriorAmbientForViewOut()
        {
            if (s_ViewOutSwapped || !ExteriorAmbientForViewsOut) return;
            if (s_Owner == null || !s_HasOwnerAmbient || !s_HasExteriorAmbient) return;
            s_AmbientBeforeViewOut = AmbientState.Capture(false);
            // A room with no probe of its own on record (the dark fallback) has it read here, to be put back.
            s_ViewOutRoomProbeSaved = s_ExteriorAmbient.HasProbe && !s_OwnerAmbient.HasProbe && !KeepsExteriorProbe;
            if (s_ViewOutRoomProbeSaved) s_ViewOutRoomProbe = RenderSettings.ambientProbe;
            s_ExteriorAmbient.Apply();
            s_ViewOutSwapped = true;
            for (int index = 0; index < 4; index++) s_RoomAmbientForShaders[index] = Shader.GetGlobalVector(s_AmbientShaderIds[index]);
            s_HasRoomAmbientForShaders = true;
            if (s_HasExteriorAmbientForShaders)
                for (int index = 0; index < 4; index++) Shader.SetGlobalVector(s_AmbientShaderIds[index], s_ExteriorAmbientForShaders[index]);
            // The room's _LightingStrength (black at night in the dark mode) dimmed the ground outside the
            // windows while the trees stayed lit; the outdoors gets the game's default.
            s_ViewOutRoomLightingStrength = Shader.GetGlobalVector(s_ViewOutLightingStrengthId);
            Il2Cpp.LightingManager.SetLightingStrengthDefault();
        }

        private static readonly int s_ViewOutLightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static Vector4 s_ViewOutRoomLightingStrength;

        // The shaders are handed the ambient too, since Unity copies it into shader values partway through a camera's drawing; the four values go in by hand on both sides of the swap.
        private static readonly int[] s_AmbientShaderIds =
        {
            Shader.PropertyToID("unity_AmbientSky"), Shader.PropertyToID("unity_AmbientEquator"),
            Shader.PropertyToID("unity_AmbientGround"), Shader.PropertyToID("glstate_lightmodel_ambient"),
        };
        private static readonly Vector4[] s_ExteriorAmbientForShaders = new Vector4[4];
        private static readonly Vector4[] s_RoomAmbientForShaders = new Vector4[4];
        private static bool s_HasExteriorAmbientForShaders;
        private static bool s_HasRoomAmbientForShaders;

        public static void EndExteriorAmbientForViewOut()
        {
            if (!s_ViewOutSwapped) return;
            s_ViewOutSwapped = false;
            Shader.SetGlobalVector(s_ViewOutLightingStrengthId, s_ViewOutRoomLightingStrength);
            for (int index = 0; index < 4; index++) s_ExteriorAmbientForShaders[index] = Shader.GetGlobalVector(s_AmbientShaderIds[index]);
            s_HasExteriorAmbientForShaders = true;
            if (s_HasRoomAmbientForShaders)
                for (int index = 0; index < 4; index++) Shader.SetGlobalVector(s_AmbientShaderIds[index], s_RoomAmbientForShaders[index]);
            s_AmbientBeforeViewOut.Apply();
            if (KeepsExteriorProbe)
            {
                // Set again under the room's intensity, which Apply has just put back.
                try { AmbientState.SetProbe(s_ExteriorAmbient.Probe); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LIGHT-OWNER] AmbientState.SetProbe failed", exception); }
            }
            else if (s_ExteriorAmbient.HasProbe && s_HasOwnerAmbient && s_OwnerAmbient.HasProbe)
            {
                try { AmbientState.SetProbe(s_OwnerAmbient.Probe); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LIGHT-OWNER] AmbientState.SetProbe failed", exception); }
            }
            else if (s_ViewOutRoomProbeSaved)
            {
                try { AmbientState.SetProbe(s_ViewOutRoomProbe); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LIGHT-OWNER] AmbientState.SetProbe failed", exception); }
            }
            s_ViewOutRoomProbeSaved = false;
        }

        public static bool IsExteriorSampling
        {
            get { return s_ExteriorSampling && s_ExteriorSampleFrame == Time.frameCount; }
        }

        // True when the refused outdoor write should be let through this once.
        public static bool BeginExteriorSample()
        {
            if (!ExteriorAmbientForViewsOut || s_Owner == null || !s_HasOwnerAmbient || s_ViewOutSwapped) return false;
            float now = Time.unscaledTime;
            if (now - s_ExteriorSampledAt < EXTERIOR_SAMPLE_INTERVAL) return false;
            s_ExteriorSampledAt = now;
            s_AmbientBeforeExteriorSample = AmbientState.Capture();
            s_ExteriorSampling = true;
            s_ExteriorSampleFrame = Time.frameCount;
            return true;
        }

        public static void EndExteriorSample()
        {
            if (!s_ExteriorSampling) return;
            bool sameFrame = s_ExteriorSampleFrame == Time.frameCount;
            s_ExteriorSampling = false;
            if (!sameFrame) return;
            // The outdoor writer wrote nothing: keep the outdoor ambient already held, with mode and intensity as captured on the way in and the probe rescaled.
            if (!s_AmbientBeforeExteriorSample.MatchesCurrent())
            {
                AmbientState sampled = AmbientState.Capture();
                if (s_HasExteriorAmbient)
                {
                    float room = AmbientState.LinearIntensity(sampled.Mode, sampled.Intensity);
                    sampled.Mode = s_ExteriorAmbient.Mode;
                    sampled.Intensity = s_ExteriorAmbient.Intensity;
                    float outdoor = AmbientState.LinearIntensity(sampled.Mode, sampled.Intensity);
                    if (sampled.HasProbe && room > 1e-6f) sampled.Probe = sampled.Probe * (outdoor / room);
                }
                s_ExteriorAmbient = sampled;
                s_HasExteriorAmbient = true;
            }
            s_AmbientBeforeExteriorSample.Apply();
        }

        public static bool IsOwnerWriting
        {
            get { return s_OwnerWriteDepth > 0 && s_OwnerWriteFrame == Time.frameCount; }
        }

        public static void EnforceOwnerAmbient()
        {
            KeepExteriorProbeInForce();
            if (!EnforceOwnerAmbientEveryFrame) return;
            if (s_Owner == null || !s_HasOwnerAmbient) return;
            if (s_OwnerAmbient.MatchesCurrent()) return;

            s_OwnerAmbient.Apply();
        }

        public static void Reset()
        {
            s_Owner = null;
            s_HasOwnerAmbient = false;
            s_HasExteriorAmbient = false;
            s_HasExteriorAmbientForShaders = false;
            s_HasRoomAmbientForShaders = false;
            s_OwnerWriteDepth = 0;
            s_LoggedInstanceIds.Clear();

            // The time of day may have changed when a save is loaded, so the old ambient
            // values are no longer correct. The managers will establish them again.
            s_AmbientByInstance.Clear();
            s_RoomLightingStrength.Clear();
        }

        // A lighting component in an interior scene loaded only to be cloned: its ambient write darkened the whole world for a frame on every building load.
        public static bool IsInCloneTemplateScene(Component component)
        {
            if (component == null || !(SeamlessInteriorsMod.IsAnyCloningActive() || SeamlessInteriorsMod.IsLoadingInteriorScene)) return false;
            return SeamlessInteriorsMod.IsInteriorLoadedAsCloneTemplate(SeamlessInteriorsMod.RealSceneName(component.gameObject.scene));
        }

        public static SeamlessInteriorInstance FindOwningInstance(Transform transform)
        {
            SeamlessInteriorsMod.PerfProbe.Count(SeamlessInteriorsMod.PerfProbe.Hit.LightOwnerLookup);
            return SeamlessInteriorsMod.FindInstanceOwning(transform);
        }

        // What each room's own lighting manager last wrote to _LightingStrength, for the views in from outside.
        private static readonly System.Collections.Generic.Dictionary<SeamlessInteriorInstance, Vector4> s_RoomLightingStrength =
            new System.Collections.Generic.Dictionary<SeamlessInteriorInstance, Vector4>();

        public static void RecordRoomLightingStrength(SeamlessInteriorInstance instance, Vector4 strength)
        {
            if (instance != null) s_RoomLightingStrength[instance] = strength;
        }

        public static bool TryGetRoomLightingStrength(SeamlessInteriorInstance instance, out Vector4 strength)
        {
            strength = default(Vector4);
            return instance != null && s_RoomLightingStrength.TryGetValue(instance, out strength);
        }

        // Avoids log spam: write once per component.
        private static readonly System.Collections.Generic.HashSet<int> s_LoggedInstanceIds =
            new System.Collections.Generic.HashSet<int>();

        public static void LogOnce(SeamlessInteriorInstance instance, Object component, string what)
        {
            if (!SeamlessInteriorsMod.s_DebugBounds) return;
            if (component == null) return;
            if (!s_LoggedInstanceIds.Add(component.GetInstanceID())) return;

            ModLogger.Info($"[LIGHT-BLOCK] {instance.Config.ResolvedInstanceId}: '{component.name}' {what} blocked (not the owner).");
        }

        private struct AmbientState
        {
            public UnityEngine.Rendering.AmbientMode Mode;
            public Color Light;
            public Color Sky;
            public Color Equator;
            public Color Ground;
            public float Intensity;
            public UnityEngine.Rendering.SphericalHarmonicsL2 Probe;
            public bool HasProbe;

            public static AmbientState Capture(bool includeProbe = true)
            {
                AmbientState ambientState = new AmbientState();
                ambientState.Mode = RenderSettings.ambientMode;
                ambientState.Light = RenderSettings.ambientLight;
                ambientState.Sky = RenderSettings.ambientSkyColor;
                ambientState.Equator = RenderSettings.ambientEquatorColor;
                ambientState.Ground = RenderSettings.ambientGroundColor;
                ambientState.Intensity = RenderSettings.ambientIntensity;

                if (!includeProbe)
                {
                    ambientState.HasProbe = false;
                    return ambientState;
                }

                try
                {
                    ambientState.Probe = RenderSettings.ambientProbe;
                    ambientState.HasProbe = true;
                }
                catch
                {
                    ambientState.HasProbe = false;
                }

                return ambientState;
            }

            public void Apply()
            {
                RenderSettings.ambientMode = Mode;
                RenderSettings.ambientSkyColor = Sky;
                RenderSettings.ambientEquatorColor = Equator;
                RenderSettings.ambientGroundColor = Ground;
                RenderSettings.ambientIntensity = Intensity;
                RenderSettings.ambientLight = Light;

                if (HasProbe)
                {
                    try { SetProbe(Probe); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[LIGHT-OWNER] Setting the ambient probe failed", exception); }
                }
            }

            // Unity scales a probe it is handed by the linear ambient intensity (Skybox mode) and reads it
            // back scaled, so each read-and-write darkened it.
            public static void SetProbe(UnityEngine.Rendering.SphericalHarmonicsL2 probe)
            {
                float intensityScale = LinearIntensity(RenderSettings.ambientMode, RenderSettings.ambientIntensity);
                RenderSettings.ambientProbe = intensityScale > 1e-6f ? probe * (1f / intensityScale) : probe;
            }

            public static float LinearIntensity(UnityEngine.Rendering.AmbientMode mode, float intensity)
            {
                return mode == UnityEngine.Rendering.AmbientMode.Skybox ? Mathf.GammaToLinearSpace(intensity) : 1f;
            }

            // Every frame from EnforceOwnerAmbient: compared on the fields, as Unity's Color == and
            // Mathf.Approximately leave garbage (NoGarbageMath.cs).
            public bool MatchesCurrent()
            {
                return RenderSettings.ambientMode == Mode
                    && SameColor(RenderSettings.ambientLight, Light)
                    && SameColor(RenderSettings.ambientSkyColor, Sky)
                    && SameColor(RenderSettings.ambientEquatorColor, Equator)
                    && SameColor(RenderSettings.ambientGroundColor, Ground)
                    && NoGarbageMath.Approximately(RenderSettings.ambientIntensity, Intensity);
            }

            // Unity's Color ==: the squared length of the difference, as a Vector4, below 9.99999944E-11.
            private static bool SameColor(Color firstColor, Color secondColor)
            {
                float redDifference = firstColor.r - secondColor.r, greenDifference = firstColor.g - secondColor.g, blueDifference = firstColor.b - secondColor.b, alphaDifference = firstColor.a - secondColor.a;
                return redDifference * redDifference + greenDifference * greenDifference + blueDifference * blueDifference + alphaDifference * alphaDifference < 9.99999944E-11f;
            }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.TodAmbientLight), nameof(Il2Cpp.TodAmbientLight.SetAmbientLightValue))]
    public class BlockClonedInteriorAmbientPatch
    {
        public static bool Prefix(Il2Cpp.TodAmbientLight __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);

            if (instance == null && ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance)) return false;

            if (instance == null)
            {
                // Not a clone: the outside world's TodAmbientLight (or one the owner picked up by mistake); a call inside the owner's write window is let through, otherwise the outdoor writer is cut off here because Utils.SetAmbientLight may be inlined.
                if (ClonedInteriorLightingGuard.IsOwnerWriting
                    && !ClonedInteriorLightingGuard.OwnerAmbientOrphan) return true;

                if (!ClonedInteriorLightingGuard.OwnerAmbientEstablished) return true;
                return ClonedInteriorLightingGuard.BeginExteriorSample();
            }

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                // The owner: allow the write and open the window for the Utils patch.
                ClonedInteriorLightingGuard.BeginOwnerWrite();
                __state = true;
                return true;
            }

            ClonedInteriorLightingGuard.LogOnce(instance, __instance, "global ambient yazmasi");
            return false; // do not run the original
        }

        public static void Postfix(bool __state)
        {
            ClonedInteriorLightingGuard.EndExteriorSample();
            if (!__state) return;
            ClonedInteriorLightingGuard.EndOwnerWrite();
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.DarkLightingManager), nameof(Il2Cpp.DarkLightingManager.UpdateAmbient))]
    public class BlockClonedDarkLightingAmbientPatch
    {
        public static bool Prefix(Il2Cpp.DarkLightingManager __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
            if (instance == null) return !ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance);

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                ClonedInteriorLightingGuard.BeginOwnerWrite();
                __state = true;
                return true;
            }

            ClonedInteriorLightingGuard.LogOnce(instance, __instance, "UpdateAmbient (global ambient)");
            return false;
        }

        public static void Postfix(bool __state)
        {
            if (!__state) return;
            ClonedInteriorLightingGuard.EndOwnerWrite();
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.DarkLightingManager), nameof(Il2Cpp.DarkLightingManager.UpdateLightmaps))]
    public class BlockClonedDarkLightingLightmapPatch
    {
        private static readonly int s_LightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static Vector4 s_Saved;
        private static SeamlessInteriorInstance s_Running;

        // A non-owner room still runs, so its tint is known for the views in; the global is put back after.
        public static bool Prefix(Il2Cpp.DarkLightingManager __instance)
        {
            s_Running = null;
            if (__instance == null) return true;

            var instance = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
            if (instance == null) return true;

            if (ClonedInteriorLightingGuard.IsOwner(instance))
            {
                if (ClonedInteriorLightingGuard.BlockOwnerLightmapTint) return false;
                s_Running = instance;
                return true;
            }

            s_Saved = Shader.GetGlobalVector(s_LightingStrengthId);
            s_Running = instance;
            return true;
        }

        public static System.Exception Finalizer(Il2Cpp.DarkLightingManager __instance)
        {
            var instance = s_Running;
            s_Running = null;
            if (instance == null) return null;
            ClonedInteriorLightingGuard.RecordRoomLightingStrength(instance, Shader.GetGlobalVector(s_LightingStrengthId));
            if (!ClonedInteriorLightingGuard.IsOwner(instance)) Shader.SetGlobalVector(s_LightingStrengthId, s_Saved);
            return null;
        }
    }


    // A running clone's InteriorLightingManager writes the global _LightingStrength (its room tint,
    // black at night), which zeroed the ambient of the whole outdoors while outside-in portals held rooms open.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.InteriorLightingManager), nameof(Il2Cpp.InteriorLightingManager.Update))]
    public class KeepClonedLightingStrengthInRoomPatch
    {
        private static readonly int s_LightingStrengthId = Shader.PropertyToID("_LightingStrength");
        private static readonly System.Collections.Generic.Dictionary<int, SeamlessInteriorInstance> s_CloneOf =
            new System.Collections.Generic.Dictionary<int, SeamlessInteriorInstance>();
        private static Vector4 s_Saved;

        public static void Prefix(Il2Cpp.InteriorLightingManager __instance, out bool __state)
        {
            __state = false;
            if (__instance == null) return;

            int id = __instance.GetInstanceID();
            SeamlessInteriorInstance clone;
            // Only a found clone is cached: a scene-loaded room runs before it is registered as one.
            if (!s_CloneOf.TryGetValue(id, out clone))
            {
                clone = ClonedInteriorLightingGuard.FindOwningInstance(__instance.transform);
                if (clone != null) s_CloneOf[id] = clone;
            }
            // A template scene's manager (OnDemandBuild.cs) is no room anyone stands in: its write is undone too.
            if (clone == null && !ClonedInteriorLightingGuard.IsInCloneTemplateScene(__instance)) return;
            if (clone != null && ClonedInteriorLightingGuard.IsOwner(clone)) return;

            __state = true;
            s_Clone = clone;
            s_Before = Shader.GetGlobalVector(s_LightingStrengthId);
            if (ClonedInteriorLightingGuard.Owner != null) s_Saved = s_Before;
        }

        private static SeamlessInteriorInstance s_Clone;
        private static Vector4 s_Before;

        // A finalizer, so the restore also runs when Update throws (a template room's half-built light group
        // throws for a few frames while loading); the throw is swallowed, as it is unpatched.
        public static System.Exception Finalizer(bool __state)
        {
            if (!__state) return null;
            Vector4 written = Shader.GetGlobalVector(s_LightingStrengthId);
            if (written != s_Before && s_Clone != null) ClonedInteriorLightingGuard.RecordRoomLightingStrength(s_Clone, written);
            if (ClonedInteriorLightingGuard.Owner == null) Il2Cpp.LightingManager.SetLightingStrengthDefault();
            else Shader.SetGlobalVector(s_LightingStrengthId, s_Saved);
            return null;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.SetAmbientLight))]
    public class BlockExteriorAmbientWhileInsidePatch
    {
        // The outdoor ambient is sampled here, since in a region the outdoors asks through this method every frame and nothing calls TodAmbientLight.
        public static bool Prefix(out bool __state)
        {
            __state = false;
            if (ClonedInteriorLightingGuard.IsOwnerWriting || ClonedInteriorLightingGuard.IsExteriorSampling) return true;
            if (!ClonedInteriorLightingGuard.OwnerAmbientEstablished) return true;
            __state = ClonedInteriorLightingGuard.BeginExteriorSample();
            return __state;
        }

        public static void Postfix(bool __state)
        {
            if (__state) ClonedInteriorLightingGuard.EndExteriorSample();
        }
    }


    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.SetAmbientLightScaled))]
    public class BlockExteriorAmbientScaledWhileInsidePatch
    {
        public static bool Prefix()
        {
            if (ClonedInteriorLightingGuard.IsOwnerWriting || ClonedInteriorLightingGuard.IsExteriorSampling) return true;
            return !ClonedInteriorLightingGuard.OwnerAmbientEstablished;
        }
    }
}
