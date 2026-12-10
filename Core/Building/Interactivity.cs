using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class Interactivity
    {
        // Clone item collider repair: colliders are re-enabled as unconditionally as renderers, plus a periodic safety net for the clone the player is in.

        // The repair reads the debt (Spawning.s_CollidersWeDisabled) instead of scanning the building; destroyed colliders are dropped from it, live ones are kept for the session.
        public static int RestoreInteriorItemColliders(SeamlessInteriorInstance instance, bool onlyActive = false)
        {
            if (instance == null || instance.MasterInterior == null) return 0;
            if (Spawning.s_CollidersWeDisabled.Count == 0) return 0;

            Transform masterTransform = instance.MasterInterior.transform;
            int repaired = 0;

            // Collected first: the loop settles the debt, and settling it writes to the
            // very dictionary being walked.
            s_ColliderDebtScratch.Clear();
            foreach (var pair in Spawning.s_CollidersWeDisabled)
            {
                Collider collider = pair.Value;

                // Destroyed with its scene: nothing to give back, and nothing to keep.
                if (collider == null) { s_ColliderDebtSettled.Add(pair.Key); continue; }

                // Someone else already switched it on - the debt is paid, by them.
                if (collider.enabled) { s_ColliderDebtSettled.Add(pair.Key); continue; }

                Transform transform = collider.transform;
                if (!transform.IsChildOf(masterTransform)) continue;             // another building's debt
                if (ModServices.PlayerRefs.IsPlayerRoot(transform.root)) continue;   // never touch carried gear
                if (onlyActive && !collider.gameObject.activeInHierarchy) continue;

                s_ColliderDebtScratch.Add(collider);
                s_ColliderDebtSettled.Add(pair.Key);
            }

            for (int index = 0; index < s_ColliderDebtScratch.Count; index++)
            {
                s_ColliderDebtScratch[index].enabled = true;
                repaired++;
            }

            for (int index = 0; index < s_ColliderDebtSettled.Count; index++)
                Spawning.s_CollidersWeDisabled.Remove(s_ColliderDebtSettled[index]);

            s_ColliderDebtScratch.Clear();
            s_ColliderDebtSettled.Clear();

            return repaired;
        }

        private static readonly List<Collider> s_ColliderDebtScratch = new List<Collider>();
        private static readonly List<int> s_ColliderDebtSettled = new List<int>();

        public static SeamlessInteriorInstance GetInstancePlayerIsIn()
        {
            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return null;

            Vector3 position = playerTransform.position;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (!instance.RunCompleted || instance.MasterInterior == null) continue;
                if (!instance.MasterInterior.activeSelf) continue;
                // Trigger test first, then the slightly padded volume test as backup.
                if (instance.IsPositionInside(position) || instance.IsPositionInVolume(position, 0.5f))
                    return instance;
            }
            return null;
        }

        // Safety net: periodically repair colliders left disabled while the player is
        // inside. Runs rarely because GetComponentsInChildren scans are expensive.
        public const float INTERACTIVITY_REPAIR_INTERVAL = 2.0f;

        public static int RepairInteractivityForPlayerInstance(bool verbose = false)
        {
            var instance = GetInstancePlayerIsIn();
            if (instance == null)
            {
                if (verbose) ModLogger.Info("[INTERACTION-REPAIR] The player is not inside a clone scene.");
                return 0;
            }

            int repaired = RestoreInteriorItemColliders(instance, true);

            if (repaired > 0 || verbose)
            {
                ModLogger.Info($"[INTERACTION-REPAIR] {instance.Config.ResolvedInstanceId}: {repaired} disabled colliders re-enabled.");
            }

            return repaired;
        }

        // Diagnostics (F9): every hit in front of the crosshair plus the active, collider and layer state of items around the player.

        private const float DIAG_RADIUS = 4.0f;

        public static void DiagnoseInteractivity()
        {
            ModLogger.Info("──────── [DIAG] Item interaction ────────");

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null)
            {
                ModLogger.Info("[DIAG] Player not found.");
                return;
            }

            var instance = GetInstancePlayerIsIn();
            ModLogger.Info(instance == null
                ? "[DIAG] The player is not inside ANY clone scene."
                : $"[DIAG] Current clone: {instance.Config.ResolvedInstanceId}");

            DescribePlayerInteractionState();
            CensusSafes();
            DiagnoseCrosshair();

            if (instance != null)
                DiagnoseNearbyItems(instance, playerTransform.position);

            ModLogger.Info("──────── [DIAG] end ────────");
        }

        // What did the game itself pick? PlayerManager.ActiveInteraction is read while aiming: null means the object was never chosen.
        private static void DescribePlayerInteractionState()
        {
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null)
            {
                ModLogger.Info("[DIAG] No PlayerManager.");
                return;
            }

            string active = "NULL";
            try
            {
                var iInteraction = playerManager.ActiveInteraction;
                if (iInteraction != null)
                {
                    // Names the object as well as the type of the interaction the game picked.
                    active = "set";
                    try
                    {
                        var baseInteraction = iInteraction.TryCast<Il2CppTLD.Interactions.BaseInteraction>();
                        if (baseInteraction != null)
                            active = baseInteraction.GetIl2CppType().Name + " ('" + baseInteraction.gameObject.name + "')";
                    }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Reading the active interaction failed", exception); }
                }
            }
            catch (System.Exception exception) { active = "ERROR(" + exception.GetType().Name + ")"; }

            ModLogger.Info($"[DIAG] Player: activeInteraction={active} nearCrosshair={ReadOrReportFailure(() => playerManager.IsInteractionNearCrosshair.ToString())} controlMode={ReadOrReportFailure(() => playerManager.GetControlMode().ToString())} objectToPlace={ReadOrReportFailure(() => playerManager.m_ObjectToPlace == null ? "none" : playerManager.m_ObjectToPlace.name)}");

            // The mod forces InCustomizableSafehouse to true inside every clone; if that puts the crosshair on the wrong interaction it shows up here.
            try
            {
                var safehouseManager = GameManager.GetSafehouseManager();
                ModLogger.Info(safehouseManager == null
                    ? "[DIAG] No SafehouseManager."
                    : $"[DIAG] Safehouse: customizable={ReadOrReportFailure(() => safehouseManager.InCustomizableSafehouse().ToString())} customizing={ReadOrReportFailure(() => safehouseManager.IsCustomizing().ToString())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG] Safehouse state could not be read: {exception.Message}");
            }
        }

        // Counts the safes and says where each is: a clone merges the scene's variants, so an object present in several variants can end up in the building twice.
        private static void CensusSafes()
        {
            try
            {
                var safes = UnityEngine.Object.FindObjectsOfType<Il2Cpp.SafeCracking>(true);
                int count = safes == null ? 0 : safes.Length;

                ModLogger.Info($"[DIAG] SafeCracking count in the scene: {count}");
                if (safes == null) return;

                foreach (var safeCracking in safes)
                {
                    if (safeCracking == null || safeCracking.gameObject == null) continue;

                    GameObject gameObject = safeCracking.gameObject;

                    string owner = "(not in a clone)";
                    try
                    {
                        var instance = ModServices.InteriorRegistry.FindInstanceOwning(gameObject.transform);
                        if (instance != null) owner = instance.Config.ResolvedInstanceId;
                    }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Finding the building that owns the object failed", exception); }

                    string locked = "?";
                    try
                    {
                        var container = gameObject.GetComponent<Il2Cpp.Container>();
                        if (container != null) locked = container.IsSafeLocked().ToString();
                    }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Reading the container's lock failed", exception); }

                    Vector3 position = Vector3.zero;
                    try { position = gameObject.transform.position; } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] gameObject.transform.position failed", exception); }

                    ModLogger.Info($"[DIAG]   safe '{gameObject.name}' owner={owner} active={ReadOrReportFailure(() => gameObject.activeInHierarchy.ToString())} locked={locked} pos=({position.x:F2},{position.y:F2},{position.z:F2}) parent={ReadOrReportFailure(() => gameObject.transform.parent != null ? gameObject.transform.parent.name : "ROOT")} scene={ReadOrReportFailure(() => gameObject.scene.name)}");
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG] Safe census failed: {exception.Message}");
            }
        }

        private static void DiagnoseCrosshair()
        {
            var camera = GameManager.GetMainCamera();
            if (camera == null)
            {
                ModLogger.Info("[DIAG] Main camera not found, crosshair test skipped.");
                return;
            }

            Ray ray = new Ray(camera.transform.position, camera.transform.forward);
            RaycastHit[] hits = Physics.RaycastAll(ray, DIAG_RADIUS, Physics.AllLayers, QueryTriggerInteraction.Collide);

            if (hits == null || hits.Length == 0)
            {
                ModLogger.Info($"[DIAG] NO collider within {DIAG_RADIUS}m in front of the crosshair. (The collider of the item you are looking at may be disabled - see the list below.)");
                return;
            }

            // Sort near to far so the first blocker is obvious.
            var sorted = new List<RaycastHit>();
            foreach (var hit in hits) sorted.Add(hit);
            sorted.Sort(delegate (RaycastHit firstHit, RaycastHit secondHit) { return firstHit.distance.CompareTo(secondHit.distance); });

            ModLogger.Info($"[DIAG] The crosshair ray hit {sorted.Count} colliders (near to far):");
            for (int index = 0; index < sorted.Count; index++)
            {
                var collider = sorted[index].collider;
                if (collider == null) continue;

                GameObject gameObject = collider.gameObject;
                bool hasGear = gameObject.GetComponentInParent<Il2Cpp.GearItem>() != null;
                bool hasPlaceable = gameObject.GetComponentInParent<Il2CppTLD.Placement.Placeable>() != null;

                ModLogger.Info($"[DIAG]   {index + 1}. {gameObject.name} d={sorted[index].distance:F2}m layer={LayerMask.LayerToName(gameObject.layer)}({gameObject.layer}) trigger={collider.isTrigger} gear={hasGear} placeable={hasPlaceable} parent={(gameObject.transform.parent != null ? gameObject.transform.parent.name : "ROOT")}");

                if (index < DIAG_INTERACTION_HITS) DescribeInteractionState(gameObject);
            }
        }

        // Why is this object not interactive? Reports the container, safe-cracking and interaction values separately, each even when it cannot be read.
        private const int DIAG_INTERACTION_HITS = 3;

        private static void DescribeInteractionState(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                var objectGuid = gameObject.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (objectGuid != null)
                    ModLogger.Info($"[DIAG]      identity: guid={TextOrNone(ModServices.ModGuidRegistry.ModGuid(objectGuid))} pdid={TextOrNone(objectGuid.PDID)}");
            }
            catch (System.Exception exception) { ModLogger.Info($"[DIAG]      identity could not be read: {exception.Message}"); }

            // ── Container ─────────────────────────────────────────────────
            Il2Cpp.Container container = null;
            try { container = gameObject.GetComponentInParent<Il2Cpp.Container>(); }
            catch (System.Exception exception) { ModLogger.Info($"[DIAG]      Container lookup failed: {exception.Message}"); }

            if (container != null)
            {
                // Prints the whole component list of the container once, so a missing component shows at a glance.
                DescribeComponents(container.gameObject);
                DescribeColliders(container.gameObject);
                DescribeHoverIcons(container.gameObject);
                DescribeXPModeGate(container.gameObject);

                ModLogger.Info($"[DIAG]      Container '{container.gameObject.name}' componentEnabled={ReadOrReportFailure(() => container.enabled.ToString())} active={ReadOrReportFailure(() => container.gameObject.activeInHierarchy.ToString())} locked={ReadOrReportFailure(() => container.IsLocked().ToString())} safeLocked={ReadOrReportFailure(() => container.IsSafeLocked().ToString())} canNeverBeOpened={ReadOrReportFailure(() => container.CanNeverBeOpened().ToString())} hasSafe={ReadOrReportFailure(() => (container.GetSafe() != null).ToString())} inactiveInSave={ReadOrReportFailure(() => container.m_MarkedInactiveInSaveData.ToString())}");
            }

            // ── SafeCracking ──────────────────────────────────────────────
            Il2Cpp.SafeCracking safe = null;
            try { safe = gameObject.GetComponentInParent<Il2Cpp.SafeCracking>(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] gameObject.GetComponentInParent failed", exception); }
            if (safe == null && container != null) { try { safe = container.GetSafe(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] container.GetSafe failed", exception); } }

            if (safe != null)
            {
                // m_Tumblers and m_DialObject are built during Awake/Start; a safe whose clone never got through those answers every state question empty.
                ModLogger.Info($"[DIAG]      SafeCracking '{safe.gameObject.name}' componentEnabled={ReadOrReportFailure(() => safe.enabled.ToString())} active={ReadOrReportFailure(() => safe.gameObject.activeInHierarchy.ToString())} cracked={ReadOrReportFailure(() => safe.m_Cracked.ToString())} open={ReadOrReportFailure(() => safe.IsOpen().ToString())} difficulty={ReadOrReportFailure(() => safe.m_Difficulty.ToString())} tumblerCount={ReadOrReportFailure(() => safe.m_NumTumblers.ToString())} tumblers={ReadOrReportFailure(() => (safe.m_Tumblers == null ? "NULL" : safe.m_Tumblers.Length.ToString()))} dial={ReadOrReportFailure(() => (safe.m_DialObject == null ? "NULL" : "set"))} openClose={ReadOrReportFailure(() => (safe.m_OpenClose == null ? "NULL" : "set"))} panelRef={ReadOrReportFailure(() => (safe.m_SafeCracking == null ? "NULL" : "set"))} combination={ReadOrReportFailure(() => (safe.m_Combination == null ? "NULL" : safe.m_Combination.Length.ToString()))} rollsCombination={ReadOrReportFailure(() => safe.m_RollCombination.ToString())} dialTicks={ReadOrReportFailure(() => safe.m_NumTicksOnDial.ToString())} tumblerIndex={ReadOrReportFailure(() => safe.m_CurrentTumblerIndex.ToString())}");
            }

            // ── The interactions themselves ───────────────────────────────
            try
            {
                var interactions = gameObject.GetComponentsInParent<Il2CppTLD.Interactions.BaseInteraction>(true);
                if (interactions == null || interactions.Length == 0)
                {
                    ModLogger.Info("[DIAG]      NO interaction component (this object is not clickable in the first place).");
                    return;
                }

                foreach (var interaction in interactions)
                {
                    if (interaction == null) continue;

                    string typeName = "BaseInteraction";
                    try { typeName = interaction.GetIl2CppType().Name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] it.GetIl2CppType failed", exception); }

                    // HoverText is cached and filled only while the interaction is being looked at; the container's own GetHoverText() and the typed interaction's IsEnabled/CanInteract are read instead of the base class's.
                    string computed = "-", actionText = "-";
                    string ownEnabled = "-", ownCan = "-", ownActive = "-";

                    var containerInteraction = interaction.TryCast<Il2Cpp.ContainerInteraction>();
                    if (containerInteraction != null)
                    {
                        computed = ReadOrReportFailure(() => containerInteraction.GetHoverText());
                        actionText = ReadOrReportFailure(() => containerInteraction.GetInteractiveActionText());
                        ownEnabled = ReadOrReportFailure(() => containerInteraction.IsEnabled.ToString());
                        ownCan = ReadOrReportFailure(() => containerInteraction.CanInteract.ToString());
                        ownActive = ReadOrReportFailure(() => containerInteraction.IsActive.ToString());
                    }

                    ModLogger.Info($"[DIAG]      {typeName} '{ReadOrReportFailure(() => interaction.gameObject.name)}' componentEnabled={ReadOrReportFailure(() => interaction.enabled.ToString())} [base] IsEnabled={ReadOrReportFailure(() => interaction.IsEnabled.ToString())} CanInteract={ReadOrReportFailure(() => interaction.CanInteract.ToString())} | [own] IsEnabled={ownEnabled} CanInteract={ownCan} IsActive={ownActive} | text='{ReadOrReportFailure(() => interaction.HoverText)}' computedText='{computed}' actionText='{actionText}'");
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      Interaction components could not be read: {exception.Message}");
            }
        }

        private static void DescribeComponents(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                var components = gameObject.GetComponents<Component>();
                if (components == null) return;

                var names = new List<string>();
                foreach (var component in components)
                {
                    if (component == null) { names.Add("(olu)"); continue; }

                    string typeName = "?";
                    try { typeName = component.GetIl2CppType().Name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] component.GetIl2CppType failed", exception); }

                    // A disabled Behaviour is worth marking - "the component is there" and
                    // "the component is running" are different statements.
                    try
                    {
                        var behaviour = component.TryCast<Behaviour>();
                        if (behaviour != null && !behaviour.enabled) typeName += "(disabled)";
                    }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Reading whether the component is enabled failed", exception); }

                    names.Add(typeName);
                }

                ModLogger.Info($"[DIAG]      components ({names.Count}): {string.Join(", ", names.ToArray())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      component list could not be read: {exception.Message}");
            }
        }

        // The safe carries a second collider (a BoxCollider beside the MeshCollider), so both are described.
        private static void DescribeColliders(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                var colliders = gameObject.GetComponents<Collider>();
                if (colliders == null || colliders.Length == 0) return;

                var parts = new List<string>();
                foreach (var collider in colliders)
                {
                    if (collider == null) continue;

                    string colliderTypeName = "?";
                    try { colliderTypeName = collider.GetIl2CppType().Name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] collider.GetIl2CppType failed", exception); }
                    parts.Add($"{colliderTypeName}(enabled={ReadOrReportFailure(() => collider.enabled.ToString())},trigger={ReadOrReportFailure(() => collider.isTrigger.ToString())})");
                }

                ModLogger.Info($"[DIAG]      colliders: {string.Join(", ", parts.ToArray())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      collider list could not be read: {exception.Message}");
            }
        }

        // Lists the icons the object asks the HUD to show; an empty list means no marker.
        private static void DescribeHoverIcons(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                var hoverIconsToShow = gameObject.GetComponent<Il2Cpp.HoverIconsToShow>();
                if (hoverIconsToShow == null)
                {
                    ModLogger.Info("[DIAG]      NO HoverIconsToShow.");
                    return;
                }

                var icons = hoverIconsToShow.m_HoverIcons;
                if (icons == null || icons.Length == 0)
                {
                    ModLogger.Info("[DIAG]      HoverIconsToShow: icon list is EMPTY.");
                    return;
                }

                var names = new List<string>();
                for (int index = 0; index < icons.Length; index++) names.Add(icons[index].ToString());

                ModLogger.Info($"[DIAG]      HoverIconsToShow ({icons.Length}): {string.Join(", ", names.ToArray())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      HoverIconsToShow could not be read: {exception.Message}");
            }
        }

        // DisableObjectForXPMode marks an object that does not exist on some difficulties; the mod must not switch such objects back on blindly.
        private static void DescribeXPModeGate(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                string mode = ReadOrReportFailure(() => Il2Cpp.ExperienceModeManager.GetCurrentExperienceModeType().ToString());

                var gate = gameObject.GetComponent<Il2Cpp.DisableObjectForXPMode>();
                if (gate == null)
                {
                    ModLogger.Info($"[DIAG]      XP mode={mode}, no DisableObjectForXPMode.");
                    return;
                }

                string modes = "(unreadable)";
                try
                {
                    var list = gate.m_XPModesToDisable;
                    if (list == null) modes = "NULL";
                    else
                    {
                        var names = new List<string>();
                        for (int index = 0; index < list.Count; index++) names.Add(list[index].ToString());
                        modes = names.Count == 0 ? "(empty)" : string.Join("/", names.ToArray());
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] Reading the interaction modes failed", exception); }

                ModLogger.Info($"[DIAG]      XP mode={mode} | DisableObjectForXPMode componentEnabled={ReadOrReportFailure(() => gate.enabled.ToString())} shouldDisableForThisMode={ReadOrReportFailure(() => gate.ShouldDisableForCurrentMode().ToString())} modesToDisable={modes} storySeparate={ReadOrReportFailure(() => gate.m_HandleStoryModesSeparately.ToString())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      XP mode gate could not be read: {exception.Message}");
            }
        }

        // A value that will not be read is still worth a word in the report.
        private static string ReadOrReportFailure(System.Func<string> read)
        {
            try
            {
                string answer = read();
                return string.IsNullOrEmpty(answer) ? "(empty)" : answer;
            }
            catch (System.Exception exception) { return "ERROR(" + exception.GetType().Name + ")"; }
        }

        private static string TextOrNone(string text)
        {
            return string.IsNullOrEmpty(text) ? "(none)" : text;
        }

        private static void DiagnoseNearbyItems(SeamlessInteriorInstance instance, Vector3 playerPosition)
        {
            int total = 0, brokenCount = 0;

            foreach (var gear in ModServices.InteriorScan.Gear(instance.MasterInterior))
            {
                if (gear == null || gear.gameObject == null) continue;
                if (Vector3.Distance(gear.transform.position, playerPosition) > DIAG_RADIUS) continue;

                total++;

                GameObject gameObject = gear.gameObject;
                int colTotal = 0, colOn = 0;
                foreach (var collider in ModServices.InteriorScan.Colliders(gameObject))
                {
                    if (collider == null) continue;
                    colTotal++;
                    if (collider.enabled) colOn++;
                }

                int rendererCount = 0, enabledRendererCount = 0;
                foreach (var renderer in ModServices.InteriorScan.Renderers(gameObject))
                {
                    if (renderer == null) continue;
                    rendererCount++;
                    if (renderer.enabled) enabledRendererCount++;
                }

                // Visible but untouchable is exactly the failure mode described above.
                bool visible = gameObject.activeInHierarchy && enabledRendererCount > 0;
                bool touchable = gameObject.activeInHierarchy && colOn > 0;
                bool broken = visible && !touchable;
                if (broken) brokenCount++;

                string placeableState = "none";
                var placeable = gameObject.GetComponent<Il2CppTLD.Placement.Placeable>();
                if (placeable != null)
                {
                    try { placeableState = Il2CppTLD.Placement.PlaceableManager.GetPlacementState(placeable).ToString(); }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[DIAG] DiagnoseNearbyItems failed", exception); placeableState = "unreadable"; }
                    if (placeable.m_Invalidated) placeableState += " (invalidated)";
                }

                ModLogger.Info($"[DIAG]   {(broken ? ">>> COLLIDER KAPALI <<< " : "")}{gameObject.name} active={gameObject.activeInHierarchy} collider={colOn}/{colTotal} renderer={enabledRendererCount}/{rendererCount} layer={LayerMask.LayerToName(gameObject.layer)}({gameObject.layer}) gearComp={gear.enabled} placeable={placeableState}");
            }

            ModLogger.Info($"[DIAG] There are {total} items within {DIAG_RADIUS}m, {brokenCount} of them are VISIBLE BUT THEIR COLLIDER IS DISABLED.");
            ModLogger.Info("[DIAG] F10 = instantly repair the disabled colliders in this clone.");
        }
    }
}
