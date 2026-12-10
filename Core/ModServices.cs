using Il2Cpp;
using UnityEngine;

namespace SeamlessInteriors
{
    // Builds each of the mod's objects on first use and passes it the objects it needs.
    internal static class ModServices
    {
        private const string MOD_DATA_NAME = "SeamlessInteriors";

        private static ISaveStore s_Saves;
        internal static ISaveStore Saves => s_Saves ?? (s_Saves = new SaveStore(
            new ModDataEntryStorage(MOD_DATA_NAME),
            () => SaveGameSystem.m_CurrentSaveName,
            SaveStoreMigration.OnSaveStorePrepared,
            message => ModLogger.Warning(message, nameof(SaveStore))));

        private static LiveObjectCheck s_LiveObjectCheck;
        internal static LiveObjectCheck LiveObjectCheck => s_LiveObjectCheck ?? (s_LiveObjectCheck = new LiveObjectCheck());

        private static InteriorRegistry s_InteriorRegistry;
        internal static InteriorRegistry InteriorRegistry => s_InteriorRegistry ?? (s_InteriorRegistry = new InteriorRegistry());

        private static TerrainHoles s_TerrainHoles;
        internal static TerrainHoles TerrainHoles => s_TerrainHoles ?? (s_TerrainHoles = new TerrainHoles());

        private static ModSettingsRegistration s_ModSettingsRegistration;
        internal static ModSettingsRegistration ModSettingsRegistration => s_ModSettingsRegistration ?? (s_ModSettingsRegistration = new ModSettingsRegistration());

        private static ModGuidRegistry s_ModGuidRegistry;
        internal static ModGuidRegistry ModGuidRegistry => s_ModGuidRegistry ?? (s_ModGuidRegistry = new ModGuidRegistry());

        private static FrozenTime s_FrozenTime;
        internal static FrozenTime FrozenTime => s_FrozenTime ?? (s_FrozenTime = new FrozenTime(InteriorRegistry));

        private static MeshReadback s_MeshReadback;
        internal static MeshReadback MeshReadback => s_MeshReadback ?? (s_MeshReadback = new MeshReadback());

        private static KillerDisplay s_KillerDisplay;
        internal static KillerDisplay KillerDisplay => s_KillerDisplay ?? (s_KillerDisplay = new KillerDisplay(InteriorRegistry));

        private static ParkedRoomBody s_ParkedRoomBody;
        internal static ParkedRoomBody ParkedRoomBody => s_ParkedRoomBody ?? (s_ParkedRoomBody = new ParkedRoomBody());

        private static ParkedRoomDoorLighting s_ParkedRoomDoorLighting;
        internal static ParkedRoomDoorLighting ParkedRoomDoorLighting => s_ParkedRoomDoorLighting ?? (s_ParkedRoomDoorLighting = new ParkedRoomDoorLighting());

        private static WindowPairing s_WindowPairing;
        internal static WindowPairing WindowPairing => s_WindowPairing ?? (s_WindowPairing = new WindowPairing());

        private static OpenWindowAir s_OpenWindowAir;
        internal static OpenWindowAir OpenWindowAir => s_OpenWindowAir ?? (s_OpenWindowAir = new OpenWindowAir(LiveObjectCheck));

        private static WindowGlassItem s_WindowGlassItem;
        internal static WindowGlassItem WindowGlassItem => s_WindowGlassItem ?? (s_WindowGlassItem = new WindowGlassItem(LiveObjectCheck));

        private static ParkedViewDistance s_ParkedViewDistance;
        internal static ParkedViewDistance ParkedViewDistance => s_ParkedViewDistance ?? (s_ParkedViewDistance = new ParkedViewDistance(LiveObjectCheck));

        private static OutsideInDecals s_OutsideInDecals;
        internal static OutsideInDecals OutsideInDecals => s_OutsideInDecals ?? (s_OutsideInDecals = new OutsideInDecals(LiveObjectCheck));

        private static WindowViewFog s_WindowViewFog;
        internal static WindowViewFog WindowViewFog => s_WindowViewFog ?? (s_WindowViewFog = new WindowViewFog(LiveObjectCheck));

        private static ViewMotionVectors s_ViewMotionVectors;
        internal static ViewMotionVectors ViewMotionVectors => s_ViewMotionVectors ?? (s_ViewMotionVectors = new ViewMotionVectors());

        private static ShapedViews s_ShapedViews;
        internal static ShapedViews ShapedViews => s_ShapedViews ?? (s_ShapedViews = new ShapedViews());

        private static SceneScan s_SceneScan;
        internal static SceneScan SceneScan => s_SceneScan ?? (s_SceneScan = new SceneScan(SceneObjectIndex));

        private static InteriorScan s_InteriorScan;
        internal static InteriorScan InteriorScan => s_InteriorScan ?? (s_InteriorScan = new InteriorScan());

        private static SceneObjectIndex s_SceneObjectIndex;
        internal static SceneObjectIndex SceneObjectIndex => s_SceneObjectIndex ?? (s_SceneObjectIndex = new SceneObjectIndex());

        private static PlayerRefs s_PlayerRefs;
        internal static PlayerRefs PlayerRefs => s_PlayerRefs ?? (s_PlayerRefs = new PlayerRefs());

        private static ModPaths s_ModPaths;
        internal static ModPaths ModPaths => s_ModPaths ?? (s_ModPaths = new ModPaths());

        private static FrameBudget s_FrameBudget;
        internal static FrameBudget FrameBudget => s_FrameBudget ?? (s_FrameBudget = new FrameBudget(() => Time.frameCount, () => Time.realtimeSinceStartup));

        private static RayScan s_RayScan;
        internal static RayScan RayScan => s_RayScan ?? (s_RayScan = new RayScan());

        private static InteractionSetupLog s_InteractionSetupLog;
        internal static InteractionSetupLog InteractionSetupLog => s_InteractionSetupLog ?? (s_InteractionSetupLog = new InteractionSetupLog());
    }
}
