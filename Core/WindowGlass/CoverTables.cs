using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A window's frost tables, packed: 11 bytes a pixel. Read only once made,
    // so windows of the same size, seed and shape share one set.
    internal sealed class CoverTables
    {
        public byte[] Vein, Grain, HazeGain, GlassAlpha, GlassR, GlassG, GlassB;
        public ushort[] VeinTime, HazeTime;

        // How the stored numbers read back (stored = (value - base) / scale).
        public const float UnitScale = 1f / 255f;
        public const float TimeScale = 2f / 65535f;                              // vein time 0..2; later is "never"
        public const float HazeBase = -1f, HazeScale = 3f / 65535f;              // haze time -1..2
        public const float GrainBase = -0.2f, GrainScale = 1.4f / 255f;          // grain -0.2..1.2
        public const float GainScale = 1.2f / 255f;                              // haze gain 0..1.2

        // The glass's colour comes in already as bytes (PrepareCoverGlass).
        public static CoverTables Encode(int textureSize, float[] veinTime, float[] vein, float[] glow, float[] hazeTime, float[] grain,
                                         float[] glassAlpha, byte[] glassRedValues, byte[] glassGreenValues, byte[] glassBlueValues)
        {
            int count = textureSize * textureSize;
            var coverTables = new CoverTables
            {
                Vein = new byte[count], Grain = new byte[count], HazeGain = new byte[count], GlassAlpha = new byte[count],
                GlassR = glassRedValues, GlassG = glassGreenValues, GlassB = glassBlueValues, VeinTime = new ushort[count], HazeTime = new ushort[count]
            };
            for (int index = 0; index < count; index++)
            {
                coverTables.Vein[index] = (byte)(CoverLayers.ClampToUnit(vein[index]) * 255f + 0.5f);
                coverTables.VeinTime[index] = (ushort)(CoverLayers.ClampToUnit(veinTime[index] / 2f) * 65535f + 0.5f);
                coverTables.HazeTime[index] = (ushort)(CoverLayers.ClampToUnit((hazeTime[index] - HazeBase) / 3f) * 65535f + 0.5f);
                coverTables.Grain[index] = (byte)(CoverLayers.ClampToUnit((grain[index] - GrainBase) / 1.4f) * 255f + 0.5f);
                // The haze's own strength, its grain and the glow round the ferns, folded into one.
                coverTables.HazeGain[index] = (byte)(CoverLayers.ClampToUnit((0.36f + 0.22f * grain[index] + 0.3f * glow[index]) / 1.2f) * 255f + 0.5f);
                coverTables.GlassAlpha[index] = (byte)(CoverLayers.ClampToUnit(glassAlpha[index]) * 255f + 0.5f);
            }
            return coverTables;
        }
    }
}
