using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─────────────────────────────────────────────────────────────────
        // CLONE SCENE ITEM INTERACTION (collider) REPAIR AND DIAGNOSTICS
        //
        // PROBLEM: while a clone scene is hidden, SetObjectVisualState disables BOTH
        // the Renderers AND the Colliders of every GearItem / Placeable
        // (see SeamlessInteriorsMod.Spawning.cs). But the way back is NOT THE SAME
        // for the two:
        //
        //   - Renderers are re-enabled UNCONDITIONALLY in THREE places:
        //       * end of Run() (Main.cs)
        //       * TryBatchUpdateEnvironment (Environment.cs)
        //       * on walking through a door (PortalPatches)
        //     All of these say "enable EVERY Renderer under MasterInterior".
        //
        //   - Colliders were re-enabled ONLY inside SetInteriorItemsVisible(instance,
        //     true), and that path skipped any item not activeInHierarchy at the time.
        //
        // Result: once an item's collider stays off (another instance thought the item
        // was in its own volume and disabled it, or its hierarchy was inactive at the
        // moment of re-enabling), one of the bulk renderer paths still makes it
        // VISIBLE, but with the collider off the player's crosshair never hits it: the
        // item can be seen, yet not picked up and not selectable in placement (Y) mode.
        //
        // FIX: re-enable colliders as unconditionally as renderers, plus a safety net
        // that periodically repairs the clone the player is standing in.
        // ─────────────────────────────────────────────────────────────────

        // ─────────────────────────────────────────────────────────────────
        // THE REPAIR READS THE DEBT, IT DOES NOT SEARCH FOR IT
        //
        // This used to walk every GearItem and every Placeable in the building and ask
        // each one's colliders "did we switch you off?". The answer was yes for a
        // handful and no for thousands, and finding that out cost 8500 component scans
        // and 220 ms per door transition on a full base.
        //
        // The question only has one honest source: s_CollidersWeDisabled, which IS the
        // list of colliders this mod owes. Reading it directly gives the same colliders
        // - the old scan could never have re-enabled one that was not in the set, since
        // WeDisabled() gated every single decision - at a cost that follows the debt
        // instead of the size of the base.
        //
        // MEASURED on a 15-building Mystery Lake save: 9627 colliders in the clones, 1190
        // of them off, 1086 of those owed by this mod (the other 104 the scene ships
        // disabled - exactly what WeDisabled protects). The list held 4836 entries, so
        // 3750 were dead: colliders destroyed with the objects the gear restore replaces.
        //
        // DEAD ENTRIES ARE DROPPED, LIVE ONES ARE NOT. The set is deliberately kept for
        // the whole session (see s_CollidersWeDisabled) because a building can be hidden
        // when a scene reset lands, and forgetting the debt would strand its colliders off
        // for good. A destroyed collider is the one case where there is genuinely nothing
        // left to owe, so clearing those keeps the intent and stops the list growing.
        //
        // The filters the old pass applied are kept one for one: only this building's
        // objects, never anything the player is carrying, and - when the caller asks for
        // it - only objects that are actually live in the hierarchy.
        // ─────────────────────────────────────────────────────────────────
        public static int RestoreInteriorItemColliders(SeamlessInteriorInstance instance, bool onlyActive = false)
        {
            if (instance == null || instance.MasterInterior == null) return 0;
            if (s_CollidersWeDisabled.Count == 0) return 0;

            Transform masterTransform = instance.MasterInterior.transform;
            int repaired = 0;

            // Collected first: the loop settles the debt, and settling it writes to the
            // very dictionary being walked.
            s_ColliderDebtScratch.Clear();
            foreach (var pair in s_CollidersWeDisabled)
            {
                Collider collider = pair.Value;

                // Destroyed with its scene: nothing to give back, and nothing to keep.
                if (collider == null) { s_ColliderDebtSettled.Add(pair.Key); continue; }

                // Someone else already switched it on - the debt is paid, by them.
                if (collider.enabled) { s_ColliderDebtSettled.Add(pair.Key); continue; }

                Transform transform = collider.transform;
                if (!transform.IsChildOf(masterTransform)) continue;             // another building's debt
                if (PlayerRefs.IsPlayerRoot(transform.root)) continue;   // never touch carried gear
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
                s_CollidersWeDisabled.Remove(s_ColliderDebtSettled[index]);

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
            foreach (var instance in ActiveInteriors.Values)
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

        // ─────────────────────────────────────────────────────────────────
        // DIAGNOSTICS (F9)
        //
        // Answers "why is this item not interactive?" in a single log dump: every
        // hit in front of the crosshair, plus the active / collider / layer state of
        // the items around the player.
        // ─────────────────────────────────────────────────────────────────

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

        // ─────────────────────────────────────────────────────────────────
        // WHAT DID THE GAME ITSELF PICK?
        //
        // The per-object report below says whether an interaction is WILLING. It does not
        // say whether the game ever OFFERED it, and those are two different failures with
        // the same symptom on screen. The safe in the clone answers CanInteract=True and
        // still cannot be clicked, which means the object is not the part that is
        // refusing - something between the crosshair and it is.
        //
        // PlayerManager.ActiveInteraction is the game's own answer to "what is the player
        // looking at right now". Read while aiming at the object, it splits the problem in
        // one line: NULL means the object was never chosen, and anything else means it was
        // chosen and the failure is further along.
        // ─────────────────────────────────────────────────────────────────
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
                    // Naming the OBJECT matters as much as naming the type: "the game
                    // picked a ContainerInteraction" and "the game picked the safe's
                    // ContainerInteraction" are different answers.
                    active = "set";
                    try
                    {
                        var baseInteraction = iInteraction.TryCast<Il2CppTLD.Interactions.BaseInteraction>();
                        if (baseInteraction != null)
                            active = baseInteraction.GetIl2CppType().Name + " ('" + baseInteraction.gameObject.name + "')";
                    }
                    catch { }
                }
            }
            catch (System.Exception exception) { active = "ERROR(" + exception.GetType().Name + ")"; }

            ModLogger.Info($"[DIAG] Player: activeInteraction={active} nearCrosshair={ReadOrReportFailure(() => playerManager.IsInteractionNearCrosshair.ToString())} controlMode={ReadOrReportFailure(() => playerManager.GetControlMode().ToString())} objectToPlace={ReadOrReportFailure(() => playerManager.m_ObjectToPlace == null ? "yok" : playerManager.m_ObjectToPlace.name)}");

            // The mod forces InCustomizableSafehouse to true inside every clone so that
            // decorating works there at all. If that is what is putting the crosshair on
            // the wrong interaction, it shows up here first.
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

        // ─────────────────────────────────────────────────────────────────
        // HOW MANY SAFES ARE THERE, ACTUALLY?
        //
        // The setup log answered the question it was asked - SafeCracking.Start is
        // entered AND left, so the safe's setup runs in full and the empty combination
        // and missing dial are normal for a safe nobody has started cracking - and it
        // showed something nobody was looking for:
        //
        //   SafeCracking.Awake 'CONTAINER_SafeB'
        //   SafeCracking.Awake 'CONTAINER_SafeB (1)'
        //
        // TWO of them. The locker that works has no twin. A clone is built by merging
        // the interior scene's variants (base / _SANDBOX / _DLC01) under one
        // MasterInterior, so an object present in more than one variant ends up in the
        // building twice, in the same place, both fully alive.
        //
        // Two overlapping interactive containers is a real reason for the crosshair to
        // settle on neither, and it fits the one result that never made sense: calling
        // PerformInteraction by hand works, because that skips the choosing entirely.
        //
        // This counts them and says where each one is. If the two sit on top of each
        // other, that is the bug; if they are metres apart, this is a second safe in the
        // building and the hunt continues.
        // ─────────────────────────────────────────────────────────────────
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
                        var instance = FindInstanceOwning(gameObject.transform);
                        if (instance != null) owner = instance.Config.ResolvedInstanceId;
                    }
                    catch { }

                    string locked = "?";
                    try
                    {
                        var container = gameObject.GetComponent<Il2Cpp.Container>();
                        if (container != null) locked = container.IsSafeLocked().ToString();
                    }
                    catch { }

                    Vector3 position = Vector3.zero;
                    try { position = gameObject.transform.position; } catch { }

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

        // ─────────────────────────────────────────────────────────────────
        // WHY IS THIS OBJECT NOT INTERACTIVE?
        //
        // The collider report above answers one half of the question: can the crosshair's
        // ray reach the object at all. It cannot answer the other half - whether the game
        // is WILLING to offer an interaction - and for anything more complicated than a
        // loose item that is where the answer lives.
        //
        // A combination safe is three things at once: a Container, a SafeCracking, and a
        // ContainerInteraction that asks both of them whether it may run. Any one of the
        // three saying no leaves an object that looks exactly like a dead prop - solid,
        // visible, and impossible to click - which is indistinguishable from a missing
        // collider from the player's side of the screen, and was not distinguishable from
        // the log either.
        //
        // Every value is read on its own and reported even when it cannot be read: a line
        // saying which question threw is still an answer.
        // ─────────────────────────────────────────────────────────────────
        private const int DIAG_INTERACTION_HITS = 3;

        private static void DescribeInteractionState(GameObject gameObject)
        {
            if (gameObject == null) return;

            try
            {
                var objectGuid = gameObject.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (objectGuid != null)
                    ModLogger.Info($"[DIAG]      identity: guid={TextOrNone(ModGuid(objectGuid))} pdid={TextOrNone(objectGuid.PDID)}");
            }
            catch (System.Exception exception) { ModLogger.Info($"[DIAG]      identity could not be read: {exception.Message}"); }

            // ── Container ─────────────────────────────────────────────────
            Il2Cpp.Container container = null;
            try { container = gameObject.GetComponentInParent<Il2Cpp.Container>(); }
            catch (System.Exception exception) { ModLogger.Info($"[DIAG]      Container lookup failed: {exception.Message}"); }

            if (container != null)
            {
                // THE WHOLE COMPONENT LIST, ONCE.
                //
                // A safe and a locker are built the same way and behave differently, so
                // the difference is either in a value or in the parts list. Values have
                // been checked one at a time and all of them match; the parts list has
                // not been looked at at all. Printed side by side, one missing component
                // is the entire answer and needs no further round trip.
                DescribeComponents(container.gameObject);
                DescribeColliders(container.gameObject);
                DescribeHoverIcons(container.gameObject);
                DescribeXPModeGate(container.gameObject);

                ModLogger.Info($"[DIAG]      Container '{container.gameObject.name}' componentEnabled={ReadOrReportFailure(() => container.enabled.ToString())} active={ReadOrReportFailure(() => container.gameObject.activeInHierarchy.ToString())} locked={ReadOrReportFailure(() => container.IsLocked().ToString())} safeLocked={ReadOrReportFailure(() => container.IsSafeLocked().ToString())} canNeverBeOpened={ReadOrReportFailure(() => container.CanNeverBeOpened().ToString())} hasSafe={ReadOrReportFailure(() => (container.GetSafe() != null).ToString())} inactiveInSave={ReadOrReportFailure(() => container.m_MarkedInactiveInSaveData.ToString())}");
            }

            // ── SafeCracking ──────────────────────────────────────────────
            Il2Cpp.SafeCracking safe = null;
            try { safe = gameObject.GetComponentInParent<Il2Cpp.SafeCracking>(); } catch { }
            if (safe == null && container != null) { try { safe = container.GetSafe(); } catch { } }

            if (safe != null)
            {
                // m_Tumblers / m_DialObject are built during Awake/Start. A safe whose
                // clone never got through those is the shape of failure this is looking
                // for: the component is there, the object is there, and every question
                // about its state comes back empty.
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

                foreach (var it in interactions)
                {
                    if (it == null) continue;

                    string typeName = "BaseInteraction";
                    try { typeName = it.GetIl2CppType().Name; } catch { }

                    // HoverText is the CACHED text, and it is only filled while the
                    // interaction is the one the player is looking at - so on a broken
                    // object it is empty as a CONSEQUENCE of never being chosen, which
                    // says nothing about why. The container's own GetHoverText() is the
                    // question worth asking: an interaction that cannot produce a line of
                    // text is one the game has no way to offer.
                    //
                    // ASK THE REAL CLASS, NOT THE BASE ONE.
                    //
                    // ContainerInteraction declares its OWN IsEnabled and CanInteract.
                    // Reading them through a BaseInteraction-typed reference can answer
                    // with the base implementation instead of the override - which is
                    // exactly what "both the broken safe and the working locker say
                    // True" looks like. The typed reading below is the one that counts;
                    // where the two disagree, the base answer was never the truth.
                    string computed = "-", actionText = "-";
                    string ownEnabled = "-", ownCan = "-", ownActive = "-";

                    var containerInteraction = it.TryCast<Il2Cpp.ContainerInteraction>();
                    if (containerInteraction != null)
                    {
                        computed = ReadOrReportFailure(() => containerInteraction.GetHoverText());
                        actionText = ReadOrReportFailure(() => containerInteraction.GetInteractiveActionText());
                        ownEnabled = ReadOrReportFailure(() => containerInteraction.IsEnabled.ToString());
                        ownCan = ReadOrReportFailure(() => containerInteraction.CanInteract.ToString());
                        ownActive = ReadOrReportFailure(() => containerInteraction.IsActive.ToString());
                    }

                    ModLogger.Info($"[DIAG]      {typeName} '{ReadOrReportFailure(() => it.gameObject.name)}' componentEnabled={ReadOrReportFailure(() => it.enabled.ToString())} [base] IsEnabled={ReadOrReportFailure(() => it.IsEnabled.ToString())} CanInteract={ReadOrReportFailure(() => it.CanInteract.ToString())} | [own] IsEnabled={ownEnabled} CanInteract={ownCan} IsActive={ownActive} | text='{ReadOrReportFailure(() => it.HoverText)}' computedText='{computed}' actionText='{actionText}'");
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
                    try { typeName = component.GetIl2CppType().Name; } catch { }

                    // A disabled Behaviour is worth marking - "the component is there" and
                    // "the component is running" are different statements.
                    try
                    {
                        var behaviour = component.TryCast<Behaviour>();
                        if (behaviour != null && !behaviour.enabled) typeName += "(disabled)";
                    }
                    catch { }

                    names.Add(typeName);
                }

                ModLogger.Info($"[DIAG]      components ({names.Count}): {string.Join(", ", names.ToArray())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      component list could not be read: {exception.Message}");
            }
        }

        // The safe carries a second collider the locker does not have (a BoxCollider next
        // to the MeshCollider), and the crosshair ray reports the object twice because of
        // it. Which of the two the game's own pick lands on is not something the hit list
        // above can show, so both are described here.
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
                    try { colliderTypeName = collider.GetIl2CppType().Name; } catch { }
                    parts.Add($"{colliderTypeName}(enabled={ReadOrReportFailure(() => collider.enabled.ToString())},trigger={ReadOrReportFailure(() => collider.isTrigger.ToString())})");
                }

                ModLogger.Info($"[DIAG]      colliders: {string.Join(", ", parts.ToArray())}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[DIAG]      collider list could not be read: {exception.Message}");
            }
        }

        // "No icon, no marker, no interaction at all" is the report, and this component is
        // literally the list of icons the object asks the HUD to show. An empty list here
        // would be that sentence in data.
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

        // THE SAFE CARRIES A SWITCH THE LOCKER DOES NOT.
        //
        // DisableObjectForXPMode is the game saying "this object does not exist on some
        // difficulties", and this playthrough is Stalker. The component sits on the safe
        // with its own enabled flag already false, which is what a component that has
        // done its job and stepped aside looks like - and whatever it did, it did in the
        // ORIGINAL scene, before the mod cloned anything.
        //
        // The mod then switches the clone's objects back on in several places without
        // knowing why they were off. A safe the game meant to remove for this difficulty
        // would come back visible and solid, with the thing that was supposed to keep it
        // out of the interaction system no longer running. That is exactly the shape of
        // "it is there, it answers every question correctly, and the game will not look
        // at it".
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
                        modes = names.Count == 0 ? "(bos)" : string.Join("/", names.ToArray());
                    }
                }
                catch { }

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
                return string.IsNullOrEmpty(answer) ? "(bos)" : answer;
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

            foreach (var gear in InteriorScan.Gear(instance.MasterInterior))
            {
                if (gear == null || gear.gameObject == null) continue;
                if (Vector3.Distance(gear.transform.position, playerPosition) > DIAG_RADIUS) continue;

                total++;

                GameObject gameObject = gear.gameObject;
                int colTotal = 0, colOn = 0;
                foreach (var collider in InteriorScan.Colliders(gameObject))
                {
                    if (collider == null) continue;
                    colTotal++;
                    if (collider.enabled) colOn++;
                }

                int rendTotal = 0, rendOn = 0;
                foreach (var renderer in InteriorScan.Renderers(gameObject))
                {
                    if (renderer == null) continue;
                    rendTotal++;
                    if (renderer.enabled) rendOn++;
                }

                // Visible but untouchable is exactly the failure mode described above.
                bool visible = gameObject.activeInHierarchy && rendOn > 0;
                bool touchable = gameObject.activeInHierarchy && colOn > 0;
                bool broken = visible && !touchable;
                if (broken) brokenCount++;

                string placeableState = "none";
                var placeable = gameObject.GetComponent<Il2CppTLD.Placement.Placeable>();
                if (placeable != null)
                {
                    try { placeableState = Il2CppTLD.Placement.PlaceableManager.GetPlacementState(placeable).ToString(); }
                    catch { placeableState = "unreadable"; }
                    if (placeable.m_Invalidated) placeableState += " (invalidated)";
                }

                ModLogger.Info($"[DIAG]   {(broken ? ">>> COLLIDER KAPALI <<< " : "")}{gameObject.name} active={gameObject.activeInHierarchy} collider={colOn}/{colTotal} renderer={rendOn}/{rendTotal} layer={LayerMask.LayerToName(gameObject.layer)}({gameObject.layer}) gearComp={gear.enabled} placeable={placeableState}");
            }

            ModLogger.Info($"[DIAG] There are {total} items within {DIAG_RADIUS}m, {brokenCount} of them are VISIBLE BUT THEIR COLLIDER IS DISABLED.");
            ModLogger.Info("[DIAG] F10 = instantly repair the disabled colliders in this clone.");
        }
    }
}
