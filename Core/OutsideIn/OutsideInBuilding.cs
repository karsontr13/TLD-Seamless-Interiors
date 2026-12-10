using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class OutsideInBuilding
    {
        // Decided each frame by ChooseOutsideInHeldRooms, acted on by the tick.
        public bool WantHeld;
        public bool CamerasOn;
        public float ShellDistance = float.MaxValue;
        // This room's layer while held (PickOutsideInRoomLayer); its cameras draw only this.
        public int Layer = 3;

        // Everything below was a static of the same name, s_OutsideIn + the name, when this
        // system served one building, and is documented where that static is still declared.
        public Material FrostMaterial;
        public bool FrostShadowed;
        public Texture FrostSheetSource;
        public float FrostContrastApplied = 1f;
        public List<GameObject> FrostOverlays = new List<GameObject>();
        public List<List<Renderer>> ApertureDrifts = new List<List<Renderer>>();
        public float AppliedDriftOffset = float.NaN;
        public float AppliedDriftOverlap = float.NaN;
        public float AppliedRecess = -1f;
        public bool ShellPanesHidden;
        public Material HiddenPaneMaterial;
        public Material BackingMaterial;
        public List<Renderer> PaneRenderers = new List<Renderer>();
        public List<Material[]> PaneSavedMaterials = new List<Material[]>();
        public List<Mesh> PaneSavedMeshes = new List<Mesh>();      // by PaneRenderers; null where the mesh was not split
        public List<Mesh> PaneSplitMeshes = new List<Mesh>();      // the clones, to destroy at restore
        public List<GameObject> Backings = new List<GameObject>();
        public List<InteriorWindowOpening> ApertureOpenings = new List<InteriorWindowOpening>();
        public List<int> ApertureRoomWindow = new List<int>();   // the paired room window's number, -1 for none
        public List<GameObject> BarCaps = new List<GameObject>();
        public List<float> BarFront = new List<float>();
        public float BarCapsApplied = float.NaN;
        public List<MeshFilter> ResizedFrames = new List<MeshFilter>();
        public List<Mesh> ResizedFrameOriginals = new List<Mesh>();
        public List<List<GameObject>> LedgeDrifts = new List<List<GameObject>>();
        // The frost and snow seen from outside, by aperture (WindowCoverOutside.cs).
        public List<WindowCoverLayer> Covers = new List<WindowCoverLayer>();
        public float CoversNextTick;
        public bool CoversLive;
        public int PairedCount;
        public float RetryAt;
        public List<ShellAperture> Apertures = new List<ShellAperture>();
        public string InstanceId;
        public SeamlessInteriorInstance Instance;
        public List<bool> WasDrawn = new List<bool>();
        public bool Borrowed;
        public bool ActivatedClone;
        public List<Renderer> Relayered = new List<Renderer>();
        public List<int> SavedLayers = new List<int>();
        public List<Light> MaskedLights = new List<Light>();
        public List<int> SavedLightMasks = new List<int>();
        public List<Collider> DisabledColliders = new List<Collider>();
        public HashSet<Collider> DisabledSet = new HashSet<Collider>();
        public Color AmbientDay;
        public Color AmbientNight;
        public bool AmbientValid;
        public float NextRelayerSweep;
        public List<Vector4> GlassRectangles = new List<Vector4>();
        public List<Vector4> FrostRectangles = new List<Vector4>();   // what each window's frost covers, from the pane's measured center
        public Texture2D BackingTexture;
        public List<Vector3> ApertureGlass = new List<Vector3>();
        public List<Vector2> ApertureInteriorSize = new List<Vector2>();
        public List<List<Vector3>> LedgeDriftBase = new List<List<Vector3>>();
        // The room's own window objects that may be hidden while seen from behind, by aperture
        // (null = never touched), and whether each is drawn now. See UpdateOutsideInRoomWindowSides.
        public List<List<Renderer>> RoomWindowRenderers = new List<List<Renderer>>();
        public List<bool> RoomWindowShown = new List<bool>();
        // The wall cameras for the views in, built on first need. See OutsideInWallCameras.cs.
        public List<OutsideInWallGroup> WallGroups;
        public int[] ApertureWallGroup;
        public OutsideInWallGrid[] WallGrids;
        public float WallBuiltFit = float.NaN, WallBuiltToward = float.NaN;
        public int WallBuiltPaired = -1, WallBuiltCount = -1;
        public float WallBuiltAcross = float.NaN, WallBuiltAlong = float.NaN, WallBuiltPlane = float.NaN;
        public bool WallBuiltSorted, WallBuiltHand;
        // The room's painted outside behind its windows, switched off while a view in draws.
        // Built on first need, per borrowing. See OutsideInBackdrops.
        public List<Renderer> Backdrops;
        // The building's window models held at their detailed version while its cameras are on.
        // See OutsideInWallCameras.PinOutsideInWindowModels.
        public List<LODGroup> PinnedWindowModels;
        // The building's own glass given back while its cameras are off. See ShowShellGlassPastRange.
        public bool GlassShownPastRange;
        // The fades (ViewFade.cs): the building's across the camera range, and each pane's.
        public float Level;
        public List<float> PaneLevel = new List<float>();
        public List<int> PaneDrawnFrame = new List<int>();
        public List<bool> PaneWanted = new List<bool>();
        public List<bool> PaneDrawnLastFrame = new List<bool>();
    }
}
