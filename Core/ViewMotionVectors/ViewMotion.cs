using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace SeamlessInteriors
{
    internal class ViewMotion
    {
        public Camera Camera;
        public CommandBuffer Buffer;
        public RenderTexture Earlier, Now;      // Earlier ends up holding half of (earlier minus now)
        public Material Show, Minus;
        public Matrix4x4 PlayerView, PlayerViewBefore;
        public int Frame = -10, SheetFrame = -10;
        public bool HasBefore, Ready;
        public float LensX, LensY;               // the player's lens the motion was measured with
        public readonly List<Renderer> Sheets = new List<Renderer>();
    }
}
