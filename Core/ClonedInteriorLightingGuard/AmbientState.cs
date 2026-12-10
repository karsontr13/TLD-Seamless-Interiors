using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal struct AmbientState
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
