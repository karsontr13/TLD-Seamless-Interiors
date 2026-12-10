using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The raised sash itself in a room borrowed for the view from outside, built like the room's own; a null Sash means it failed and is not retried.
    internal class OutsideSash
    {
        public string InstanceId; public int RoomWindow; public WindowSash Sash; public bool Wanted; public float RetryAt;
        public List<WindowSash> Extra;   // the hall's sashes, Sash first
        public List<GameObject> HallCovers; public List<Mesh> HallCoverMeshes; public int CoverMask;
        // The sash's pane, the lower part of the window's outside cover.
        public GameObject Cover, CoverFor; public Mesh CoverMesh;
    }
}
