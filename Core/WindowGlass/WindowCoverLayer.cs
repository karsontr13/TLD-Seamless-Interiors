using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class WindowCoverLayer
    {
        public int Opening, Seed;
        public int FrostSize = CoverLayers.COVER_FROST_SIZE;
        public GameObject FrostGameObject, BankGameObject;
        public Material FrostMaterial;
        public Texture2D FrostTex;
        public Mesh BankMesh;
        // The texture's RGBA32 bytes, mips included.
        public byte[] FrostBytes;
        // Per pixel, worked out once for the window's own shape.
        public CoverTables Tables;
        // Zero where a bar barely proud of the glass would be drawn over; null for none.
        public float[] FrostMask;
        // The broken parts its texture was last filled for, and their holes (BrokenGlass.cs).
        public int BrokenParts;
        public BrokenGlassMask BrokenMask;
        // Width over height of the frost, and the world directions its texture's across and up run.
        public float Aspect = 1f;
        public Vector3 TextureRight, TextureUp;
        public List<Vector2> Outline;   // a shaped pane's glass, triangles in across and up about Center
        // Panes in metres from Center along Right and Up: left, right, bottom, top, 1 when a bar sits above.
        public List<float[]> Panes;
        public Vector3 Center, Right, Up, Outward;
        public float FrostShown = -1f, SnowShown = -1f;
        // A fill under way: the cover it is for, and the next pixel to make (-1: none).
        public float FillTarget = -1f;
        public int FillNext = -1;
        // How far up the frost, as a fraction of its height from the bottom, a clean reaches. Above it the
        // frost is always full. 1 for every window but those in WindowsCleanedLowerThirdOnly.
        public float CleanTop = 1f;
        // The bank's depth out from the glass, its rounded face, and how it meets the bars.
        public float BankDepth = CoverLayers.BANK_DEPTH, BankReach = CoverLayers.BANK_ROUND_REACH, BankTuck = CoverLayers.BANK_TUCK, BankUnderBar = CoverLayers.BANK_UNDER_BAR;
        public float BankSlump = CoverLayers.BANK_SLUMP;
        // How far from the glass the bank's flat face stands.
        public float BankStandOff = 0.004f;
        // The bank's mesh arrays and the noise its shape takes, kept between rebuilds.
        public float[] BankNoise;
        public Vector3[] BankVerts;
        public Vector2[] BankTextureCoordinates;
        public bool BankTrisSet;
        // Set by the worker thread once the per-pixel tables are done.
        public volatile bool Ready;
        public bool Shown;
        public string Error;
        public long PrepareMilliseconds;
    }
}
