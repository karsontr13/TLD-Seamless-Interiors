using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A shot through an open window lands outside: a rifle or revolver bullet is moved to where its line crosses the open window and carried to the building's window; bodies are carried the step before they cross.

        private const float SHOT_PAST_SHELL_GLASS = 0.03f;   // metres past where the view out starts
        private static bool s_ShotThroughFailed;
        private static BaseAi s_ShotAi;   // set while a sent-out bullet is in its Start
        internal static bool s_FleeSeesOutdoors;   // true inside BaseAi.ProcessFlee while the player is in a room
        private static bool s_ShotHeard;
        private static Vector3 s_ShotHeardAt;
        private static GameObject s_ShotSoundSource;
        private static readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<BaseAi, float>> s_ShotHp = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<BaseAi, float>>();
        private static WeaponSource s_ShotSource;

        // The nearest open window part this line crosses within maxT, or -1.
        private static int FindOpenWindowCrossing(Vector3 from, Vector3 direction, float maximumDistance, out float hitDistance, out Vector3 hit)
        {
            // On the fields: runs per projectile per frame while a window is open, and Unity's math leaves garbage (NoGarbageMath.cs).
            int best = -1; hitDistance = float.MaxValue; hit = new Vector3(0f, 0f, 0f);
            foreach (var sash in s_WindowSashes)
            {
                if (sash.Shown <= 0.5f || sash.Opening >= s_WindowPortalDelta.Count) continue;
                var opening = s_WindowPortalOpenings[sash.Opening];
                float facing = NoGarbageMath.Dot(direction, opening.Outward);
                if (facing < 0.05f) continue;
                float distanceAlongRay = NoGarbageMath.Dot(NoGarbageMath.Sub(opening.GlassCenter, from), opening.Outward) / facing;
                if (distanceAlongRay <= 0f || distanceAlongRay >= hitDistance || distanceAlongRay > maximumDistance) continue;
                Vector3 crossingPoint = NoGarbageMath.AddScaled(from, direction, distanceAlongRay);
                // Only the open part: under the raised sash, between its sides.
                Vector3 fromGlass = NoGarbageMath.Sub(crossingPoint, opening.GlassCenter);
                float rightCoordinate = NoGarbageMath.Dot(fromGlass, sash.Right);
                float upCoordinate = NoGarbageMath.Dot(fromGlass, sash.Up);
                if (!InBays(rightCoordinate, sash.Bays, sash.EdgeLeft, sash.EdgeRight, 0f) || upCoordinate < sash.EdgeBottom || upCoordinate > sash.EdgeBottom + sash.Slide * sash.Shown) continue;
                best = sash.Opening; hitDistance = distanceAlongRay; hit = crossingPoint;
            }
            int broken = FindBrokenPaneCrossing(from, direction, maximumDistance, ref hitDistance, ref hit);
            return broken >= 0 ? broken : best;
        }

        // How far a thing crossing window `opening` is carried: to just outside the building's own glass.
        private static Vector3 WindowCrossingShift(int opening)
        {
            float viewStart = opening < s_WindowPortalViewStart.Count ? s_WindowPortalViewStart[opening] : WINDOW_PORTAL_VIEW_STARTS_OUTSIDE_SHELL_GLASS;
            return s_WindowPortalDelta[opening] + s_WindowPortalOpenings[opening].Outward * (viewStart + SHOT_PAST_SHELL_GLASS);
        }

        // From outside in: a stone, torch or flare thrown at an open window lands in the room, continuing from just inside the room's glass.
        private const float THROWN_IN_PAST_ROOM_GLASS = 0.2f;
        // A room seen from outside has no collision, so it is made solid while a thrown object comes to rest and the object is then laid at rest as gear lies.
        private const float THROWN_IN_STILL_SPEED = 0.05f;
        private const float THROWN_IN_STILL_SECONDS = 0.5f;
        private const float THROWN_IN_MAXIMUM_SECONDS = 8f;
        private static readonly System.Collections.Generic.List<Rigidbody> s_ThrownIn = new System.Collections.Generic.List<Rigidbody>();
        private static readonly System.Collections.Generic.List<float> s_ThrownInSince = new System.Collections.Generic.List<float>();
        private static readonly System.Collections.Generic.List<float> s_ThrownInStill = new System.Collections.Generic.List<float>();
        private static OutsideInBuilding s_ThrownInRoom;

        internal static bool RoomHeldSolidForThrownIn(GameObject interior)
        {
            return s_ThrownIn.Count > 0 && s_ThrownInRoom != null && s_ThrownInRoom.Instance != null && s_ThrownInRoom.Instance.MasterInterior == interior;
        }

        private static void HoldRoomSolidFor(OutsideInBuilding outsideInBuilding, Rigidbody rigidbody)
        {
            if (!s_ThrownIn.Contains(rigidbody)) { s_ThrownIn.Add(rigidbody); s_ThrownInSince.Add(Time.time); s_ThrownInStill.Add(-1f); }
            s_ThrownInRoom = outsideInBuilding;
            foreach (var collider in outsideInBuilding.DisabledColliders) if (collider != null) collider.enabled = true;
            ShowThrownInView(outsideInBuilding, rigidbody, false);
        }

        // The view in draws only the room's layer, so a thrown flare's renderers join the room's layer and record; only parts with no solid collider move while in flight.
        private static void ShowThrownInView(OutsideInBuilding outsideInBuilding, Rigidbody rigidbody, bool atRest)
        {
            if (outsideInBuilding == null || rigidbody == null) return;
            foreach (var renderer in rigidbody.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                var gameObject = renderer.gameObject;
                if (gameObject.layer == outsideInBuilding.Layer) continue;
                if (!atRest && HasSolidCollider(gameObject)) continue;
                outsideInBuilding.Relayered.Add(renderer);
                outsideInBuilding.SavedLayers.Add(gameObject.layer);
                gameObject.layer = outsideInBuilding.Layer;
            }
        }

        private static bool HasSolidCollider(GameObject gameObject)
        {
            foreach (var collider in gameObject.GetComponents<Collider>()) if (collider != null && !collider.isTrigger) return true;
            return false;
        }

        // Every frame.
        private static void TickThrownIn()
        {
            if (s_ThrownIn.Count == 0) return;
            // Unity's null tests, math and Time.time leave garbage per call (NoGarbageMath.cs): read once, on the fields.
            float now = Time.time;
            for (int index = s_ThrownIn.Count - 1; index >= 0; index--)
            {
                var rigidbody = s_ThrownIn[index];
                bool alive = IsAliveDirect(rigidbody);
                bool done = !alive || rigidbody.isKinematic || now - s_ThrownInSince[index] > THROWN_IN_MAXIMUM_SECONDS;
                if (!done && NoGarbageMath.Length(rigidbody.velocity) < THROWN_IN_STILL_SPEED)
                {
                    if (s_ThrownInStill[index] < 0f) s_ThrownInStill[index] = now;
                    done = now - s_ThrownInStill[index] > THROWN_IN_STILL_SECONDS;
                }
                else if (!done) s_ThrownInStill[index] = -1f;
                if (!done) continue;
                if (alive)
                {
                    rigidbody.velocity = new Vector3(0f, 0f, 0f); rigidbody.angularVelocity = new Vector3(0f, 0f, 0f); rigidbody.isKinematic = true;
                    if (s_ThrownInRoom != null && s_ThrownInRoom.Borrowed) ShowThrownInView(s_ThrownInRoom, rigidbody, true);
                }
                s_ThrownIn.RemoveAt(index); s_ThrownInSince.RemoveAt(index); s_ThrownInStill.RemoveAt(index);
            }
            // The room handed back while something settled: its own restore puts the colliders right.
            if (s_ThrownInRoom == null || !s_ThrownInRoom.Borrowed) { s_ThrownIn.Clear(); s_ThrownInSince.Clear(); s_ThrownInStill.Clear(); }
            if (s_ThrownIn.Count == 0) s_ThrownInRoom = null;
        }

        private static bool FindOutsideOpenWindowCrossing(Vector3 from, Vector3 direction, float maximumDistance, out Vector3 inRoom, out int roomWindow, out OutsideInBuilding room)
        {
            inRoom = Vector3.zero; roomWindow = -1; room = null;
            float bestDistance = float.MaxValue;
            foreach (var held in s_OutsideSashes)
            foreach (var sash in SashesOf(held))
            {
                if (sash.Shown <= 0.5f) continue;
                foreach (var outsideInBuilding in s_OutsideInBuildings)
                {
                    if (outsideInBuilding == null || !outsideInBuilding.Borrowed || outsideInBuilding.InstanceId != held.InstanceId) continue;
                    if (outsideInBuilding.Instance == null || outsideInBuilding.Instance.Config == null || !outsideInBuilding.Instance.Config.IsParked) continue;
                    for (int apertureIndex = 0; apertureIndex < outsideInBuilding.ApertureRoomWindow.Count && apertureIndex < outsideInBuilding.Apertures.Count && apertureIndex < outsideInBuilding.ApertureOpenings.Count; apertureIndex++)
                    {
                        if (outsideInBuilding.ApertureRoomWindow[apertureIndex] != held.RoomWindow) continue;
                        var aperture = outsideInBuilding.Apertures[apertureIndex];
                        float facing = Vector3.Dot(direction, aperture.Outward);
                        if (facing > -0.05f) continue;   // only going in
                        float distanceAlongRay = Vector3.Dot(aperture.Center - from, aperture.Outward) / facing;
                        if (distanceAlongRay <= 0f || distanceAlongRay >= bestDistance || distanceAlongRay > maximumDistance) continue;
                        // The same place on the room's glass, judged by the room's own sash.
                        var opening = outsideInBuilding.ApertureOpenings[apertureIndex];
                        Vector3 crossingPoint = from + direction * distanceAlongRay + aperture.Delta;
                        float rightCoordinate = Vector3.Dot(crossingPoint - opening.GlassCenter, sash.Right);
                        float upCoordinate = Vector3.Dot(crossingPoint - opening.GlassCenter, sash.Up);
                        if (!InBays(rightCoordinate, sash.Bays, sash.EdgeLeft, sash.EdgeRight, 0f) || upCoordinate < sash.EdgeBottom || upCoordinate > sash.EdgeBottom + sash.Slide * sash.Shown) continue;
                        bestDistance = distanceAlongRay;
                        roomWindow = held.RoomWindow;
                        room = outsideInBuilding;
                        inRoom = opening.GlassCenter + sash.Right * rightCoordinate + sash.Up * upCoordinate - opening.Outward * THROWN_IN_PAST_ROOM_GLASS;
                    }
                }
            }
            return roomWindow >= 0;
        }

        private static bool AnyWindowOpenForShots()
        {
            foreach (var held in s_OutsideSashes) foreach (var sash in SashesOf(held)) if (sash.Shown > 0.5f) return true;
            foreach (var sash in s_WindowSashes) if (sash.Shown > 0.5f) return true;
            return AnyPaneBroken();
        }

        // The hall's casement opens on its own, apart from the first sash.
        private static System.Collections.Generic.IEnumerable<WindowSash> SashesOf(OutsideSash held)
        {
            if (held.Extra != null) { foreach (var windowSash in held.Extra) if (windowSash != null) yield return windowSash; }
            else if (held.Sash != null) yield return held.Sash;
        }

        internal static void MaybeSendShotThroughWindow(vp_Bullet bullet)
        {
            s_ShotAi = null;
            if (s_ShotThroughFailed || bullet == null || (!AnyWindowOpenForShots() && !AnyGlassToBreak())) return;
            try
            {
                Camera main = GameManager.GetMainCamera();
                if (main == null) return;
                Transform bulletTransform = bullet.transform;
                Vector3 direction = bulletTransform.forward, from = bulletTransform.position;
                // The line is judged from the eye, since the muzzle may already stand past the glass.
                Vector3 eye = from + direction * Vector3.Dot(main.transform.position - from, direction);

                BreakGlassOnShot(eye, direction, bullet.Range);
                if (!s_IsPlayerInsideClone) return;
                int best = FindOpenWindowCrossing(eye, direction, bullet.Range, out float distanceAlongRay, out Vector3 hit);
                if (best < 0) return;
                if (ShotBlockedInRoom(eye, direction, distanceAlongRay, s_WindowPortalOpenings[best].PaneRoot)) return;

                bulletTransform.position = hit + WindowCrossingShift(best);
                bullet.Range = Mathf.Max(bullet.Range - distanceAlongRay, 1f);
                ModLogger.Info($"[SHOT] Bullet sent out through open window {best}: {bulletTransform.position}");

                // The game judges the shooter by the player's position, so every animal's health is noted and compared afterwards to find what a shot hit.
                s_ShotSource = bullet.m_GunType == GunType.Revolver ? WeaponSource.Revolver : WeaponSource.Rifle;
                s_ShotHp.Clear();
                foreach (var baseAi in Object.FindObjectsOfType<BaseAi>())
                    if (baseAi != null && Vector3.Distance(baseAi.transform.position, bulletTransform.position) < bullet.Range)
                        s_ShotHp.Add(new System.Collections.Generic.KeyValuePair<BaseAi, float>(baseAi, baseAi.m_CurrentHP));
                s_ShotAi = s_ShotHp.Count > 0 ? s_ShotHp[0].Key : null;
                s_ShotHeard = true;
                s_ShotHeardAt = bulletTransform.position;
            }
            catch (System.Exception exception)
            {
                s_ShotThroughFailed = true;
                ModLogger.Warning($"[SHOT] Turned off after an error: {exception.Message}");
            }
        }

        // After the bullet's own hit: the struck animal runs or turns, and the rest hear the shot.
        internal static void AfterShotThroughWindow()
        {
            ReactToShotThroughWindow();
            if (!s_ShotHeard) return;
            s_ShotHeard = false;
            try
            {
                // Animals are told of the shot again from the window's outside by a source that is not the player.
                if (s_ShotSoundSource == null)
                {
                    s_ShotSoundSource = new GameObject("SI_WindowShotSound");
                    Object.DontDestroyOnLoad(s_ShotSoundSource);
                }
                s_ShotSoundSource.transform.position = s_ShotHeardAt;
                GameAudioManager.NotifyAiAudioEvent(s_ShotSoundSource, s_ShotHeardAt, GameAudioAiEvent.Gunshot);
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[SHOT] Shot sound: {exception.Message}");
            }
        }

        private static void ReactToShotThroughWindow()
        {
            if (s_ShotAi == null || s_ShotThroughFailed) { s_ShotHp.Clear(); return; }
            s_ShotAi = null;
            BaseAi baseAi = null;
            foreach (var pair in s_ShotHp)
                if (pair.Key != null && pair.Key.m_CurrentHP < pair.Value - 0.01f) { baseAi = pair.Key; break; }
            s_ShotHp.Clear();
            if (baseAi == null) { ModLogger.Info("[SHOT] No animal lost health."); return; }
            try
            {
                var before = baseAi.GetAiMode();
                if (before == AiMode.Dead || before == AiMode.Flee || before == AiMode.Struggle)
                {
                    ModLogger.Info($"[SHOT] {baseAi.name} struck ({before}).");
                    return;
                }
                baseAi.MaybeFleeOrAttackFromProjectileHit(s_ShotSource);
                // A turn to attack has no way to the player in the parked room, so it runs instead.
                var after = baseAi.GetAiMode();
                if (after != AiMode.Flee && after != AiMode.Dead)
                {
                    baseAi.SetFleeReason(BaseAi.AiFleeReason.Default);
                    baseAi.SetAiMode(AiMode.Flee);
                }
                ModLogger.Info($"[SHOT] {baseAi.name} struck: {before} -> {after} -> {baseAi.GetAiMode()}");
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[SHOT] Animal reaction: {exception.Message}");
            }
        }

        // The game's glass colliders taken out of open windows, to put back when they shut.
        private static readonly System.Collections.Generic.List<Collider> s_ShotGlassOff = new System.Collections.Generic.List<Collider>();

        // An arrow, stone or flare crossing an open window, or about to this step, is carried outside.
        // launch: the speed to judge by while the thing has none of its own yet. True once carried.
        internal static bool MaybeCarryProjectileThroughWindow(Component projectile, Vector3 launch = default)
        {
            // Called for every arrow, stone and flare each physics step: Unity's null tests and math leave
            // garbage, so IsAliveDirect and NoGarbageMath.cs until something actually crosses.
            if (s_ShotThroughFailed || !IsAliveDirect(projectile)) return false;
            if (!AnyWindowOpenForShots() && !AnyGlassToBreak()) return false;
            try
            {
                var rigidbody = projectile.GetComponent<Rigidbody>();
                if (!IsAliveDirect(rigidbody)) return false;
                // A nocked arrow or a stone in the hand moves with the player, not through the window.
                Transform playerTransform = GameManager.GetPlayerTransform();
                Camera camera = GameManager.GetMainCamera();
                Transform projTransform = projectile.transform;
                if ((IsAliveDirect(playerTransform) && projTransform.IsChildOf(playerTransform)) || (IsAliveDirect(camera) && projTransform.IsChildOf(camera.transform))) return false;
                // An arrow flies kinematic, on its own velocity, sweeping from its last place.
                var arrow = projectile.TryCast<ArrowItem>();
                bool isArrow = (object)arrow != null;   // TryCast's answer on a live projectile
                Vector3 current = projTransform.position;
                Vector3 rbVelocity = rigidbody.velocity;
                Vector3 velocity = isArrow ? arrow.m_LastVelocity : rbVelocity;
                // Just loosed it has no speed yet, and its first step hits the room's wall over the
                // window: it is judged on its release speed along its nose instead.
                if (isArrow && NoGarbageMath.SquaredLength(velocity) < 0.25f && NoGarbageMath.SquaredLength(rbVelocity) < 0.25f) velocity = NoGarbageMath.Scale(projTransform.forward, arrow.m_ReleaseVelocity);
                if (NoGarbageMath.SquaredLength(velocity) < 0.25f && NoGarbageMath.SquaredLength(rbVelocity) < 0.25f) velocity = launch;
                Vector3 from = current;
                if (isArrow)
                {
                    Vector3 last = arrow.m_LastPosition;
                    if (NoGarbageMath.SquaredLength(NoGarbageMath.Sub(last, current)) < 25f) from = last;
                }
                if (rigidbody.isKinematic && !isArrow) return false;
                if (NoGarbageMath.SquaredLength(velocity) < 0.25f) return false;

                // From its last place to three steps (frames, for a thrown thing) and a hand ahead.
                Vector3 to = NoGarbageMath.AddScaled(NoGarbageMath.AddScaled(current, velocity, System.Math.Max(Time.fixedDeltaTime, Time.deltaTime) * 3f), NoGarbageMath.Normalized(velocity), 0.5f);
                Vector3 segment = NoGarbageMath.Sub(to, from);
                float length = NoGarbageMath.Length(segment);
                if (length < 0.01f) return false;
                Vector3 segmentDirection = new Vector3(segment.x / length, segment.y / length, segment.z / length);
                bool canBreak = IsFastEnoughToBreakGlass(velocity);
                // Closed glass in the way breaks first, unless an open gap is nearer; then the thing flies on through it.
                if (canBreak && s_IsPlayerInsideClone)
                {
                    int struck = FindClosedGlassCrossing(from, segmentDirection, length, out float glassDistance, out Vector3 glassHit, out int part);
                    if (struck >= 0)
                    {
                        int nearerOpen = FindOpenWindowCrossing(from, segmentDirection, length, out float openDistance, out Vector3 openHit);
                        if (nearerOpen < 0 || glassDistance < openDistance) BreakRoomGlass(struck, part, glassHit);
                    }
                }
                int best = s_IsPlayerInsideClone ? FindOpenWindowCrossing(from, segmentDirection, length, out float distanceAlongRay, out Vector3 hit) : -1;
                if (best < 0)
                {
                    Vector3 inRoom; int roomWindow; OutsideInBuilding room;
                    if (!FindOutsideOpenWindowCrossing(from, segmentDirection, length, out inRoom, out roomWindow, out room))
                    {
                        if (!FindOutsideGlassCrossing(from, segmentDirection, length, out inRoom, out roomWindow, out room, out int aperture, out int breakPart, out float glassDistance)) return false;
                        if (breakPart != 0 && !canBreak) return false;
                        if (breakPart != 0) BreakGlassPart(room.InstanceId, roomWindow, aperture, breakPart, NoGarbageMath.AddScaled(from, segmentDirection, glassDistance));
                        if (IsPretendPaneKey(roomWindow)) return false;
                    }
                    HoldRoomSolidFor(room, rigidbody);
                    Vector3 inShift = inRoom - current;
                    rigidbody.position += inShift;
                    projectile.transform.position = inRoom;
                    // Swept from inside the room, or the sweep would cross the room's wall over the window.
                    if (arrow != null) arrow.m_LastPosition = inRoom;
                    ModLogger.Info($"[SHOT] {projectile.name} carried in from outside through room window {roomWindow}.");
                    return true;
                }

                Vector3 shift = WindowCrossingShift(best);
                rigidbody.position += shift;
                projectile.transform.position += shift;
                if (arrow != null)
                {
                    arrow.m_LastPosition += shift;
                    // Its trail goes along, so the streak starts at the building's window.
                    var pts = arrow.m_LinePoints;
                    if (pts != null) for (int index = 0; index < pts.Length; index++) pts[index] = pts[index] + shift;
                }
                ModLogger.Info($"[SHOT] {projectile.name} carried out through open window {best}.");
                return true;
            }
            catch (System.Exception exception)
            {
                s_ShotThroughFailed = true;
                ModLogger.Warning($"[SHOT] Turned off after an error: {exception.Message}");
                return false;
            }
        }

        // Thrown torches and flares have no physics step to watch, so each is followed for a few seconds after it leaves the hand.
        private const float THROWN_FOLLOW_SECONDS = 4f;
        private const float THROWN_LAUNCH_SPEED = 12f;   // metres a second, only until the throw's force lands
        private static readonly System.Collections.Generic.List<GearItem> s_Thrown = new System.Collections.Generic.List<GearItem>();
        private static readonly System.Collections.Generic.List<float> s_ThrownUntil = new System.Collections.Generic.List<float>();

        internal static void FollowThrownThroughWindow(GearItem item)
        {
            if (item == null || s_Thrown.Contains(item)) return;
            // Just let go, the force is not applied yet: judged as thrown along the eye.
            Camera camera = GameManager.GetMainCamera();
            Vector3 launch = camera != null ? camera.transform.forward * THROWN_LAUNCH_SPEED : Vector3.zero;
            if (MaybeCarryProjectileThroughWindow(item, launch)) return;
            s_Thrown.Add(item);
            s_ThrownUntil.Add(Time.time + THROWN_FOLLOW_SECONDS);
        }

        // Every frame.
        private static void TickThrownThroughWindows()
        {
            for (int index = s_Thrown.Count - 1; index >= 0; index--)
            {
                var item = s_Thrown[index];
                if (!IsAliveDirect(item) || Time.time > s_ThrownUntil[index] || MaybeCarryProjectileThroughWindow(item))
                {
                    s_Thrown.RemoveAt(index);
                    s_ThrownUntil.RemoveAt(index);
                }
            }
        }

        // Every frame after the sashes: while a window is open the glass collider is off and the raised sash carries a box of its own; shut, the glass is given back.
        private static void TickShotWindowColliders()
        {
            if (s_ShotThroughFailed) return;
            try
            {
                var wantOff = new System.Collections.Generic.List<Collider>();
                foreach (var sash in s_WindowSashes)
                {
                    if (!IsAliveDirect(sash.GameObject)) continue;   // Unity's null tests leave garbage (NoGarbageMath.cs)
                    KeepSashBlock(sash);
                    // A broken pane stops nothing: its sash's block goes with the glass.
                    bool broken = IsSashPaneBroken(sash);
                    var block = sash.GameObject.transform.Find("SI_SashBlock");
                    if (IsAliveDirect(block) && block.gameObject.activeSelf == broken) block.gameObject.SetActive(!broken);
                    // The hall's glass is one for the whole building: its collider stays, the open pane is crossed by the redirect.
                    if ((sash.Shown <= 0.01f && !IsPaneBroken(sash.Opening)) || sash.SharedGlass || sash.Opening >= s_WindowPortalOpenings.Count) continue;
                    AddGlassColliders(s_WindowPortalOpenings[sash.Opening].Glass, wantOff);
                }
                // A broken window with no sash at all.
                for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
                    if (IsPaneBroken(index) && !HasSharedGlass(index)) AddGlassColliders(s_WindowPortalOpenings[index].Glass, wantOff);
                for (int index = s_ShotGlassOff.Count - 1; index >= 0; index--)
                {
                    var collider = s_ShotGlassOff[index];
                    bool alive = IsAliveDirect(collider);
                    if (alive && wantOff.Contains(collider)) continue;
                    if (alive) collider.enabled = true;
                    s_ShotGlassOff.RemoveAt(index);
                }
                foreach (var collider in wantOff)
                    if (!s_ShotGlassOff.Contains(collider)) { collider.enabled = false; s_ShotGlassOff.Add(collider); }
            }
            catch (System.Exception exception)
            {
                s_ShotThroughFailed = true;
                foreach (var collider in s_ShotGlassOff) if (collider != null) collider.enabled = true;
                s_ShotGlassOff.Clear();
                ModLogger.Warning($"[SHOT] Turned off after an error: {exception.Message}");
            }
        }

        private static void AddGlassColliders(System.Collections.Generic.List<Renderer> glass, System.Collections.Generic.List<Collider> wantOff)
        {
            if (glass == null) return;
            foreach (var renderer in glass)
                if (IsAliveDirect(renderer))
                    foreach (var collider in renderer.GetComponents<Collider>())
                        if (IsAliveDirect(collider) && !collider.isTrigger && !wantOff.Contains(collider)) wantOff.Add(collider);
        }

        // A thin box over the sash's pane, riding with it.
        private static void KeepSashBlock(WindowSash sash)
        {
            if (IsAliveDirect(sash.GameObject.transform.Find("SI_SashBlock"))) return;
            var gameObject = new GameObject("SI_SashBlock");
            gameObject.layer = 0;
            var box = gameObject.AddComponent<BoxCollider>();
            PlaceOnSash(sash, gameObject, box, 0f, SASH_BLOCK_DEPTH);
        }

        private const float SASH_BLOCK_DEPTH = 0.03f;

        // A box over the sash's pane as a child of the sash, so it rides with it; grown by margin round its edges.
        private static void PlaceOnSash(WindowSash sash, GameObject gameObject, BoxCollider box, float margin, float depth)
        {
            var opening = s_WindowPortalOpenings[sash.Opening];
            float top = sash.RailTop > sash.Seam ? sash.RailTop : sash.Seam + 0.03f;
            gameObject.transform.SetParent(sash.GameObject.transform, false);
            Vector3 shut = opening.GlassCenter + sash.Right * ((sash.EdgeLeft + sash.EdgeRight) * 0.5f)
                         + sash.Up * ((sash.EdgeBottom + top) * 0.5f) + sash.Outward * sash.SashMid;
            if (sash.HingedPanes != null)
            {
                // A hinged sash's space is the window object's when shut.
                Transform paneRoot = sash.PaneRoot;
                gameObject.transform.localPosition = paneRoot.InverseTransformPoint(shut);
                gameObject.transform.localRotation = Quaternion.Inverse(paneRoot.rotation) * Quaternion.LookRotation(sash.Outward, sash.Up);
            }
            else
            {
                // Placed in world space for the shut sash, less the slide it already has.
                Vector3 slid = sash.Up * (sash.Slide * Mathf.Max(sash.Shown, 0f));
                gameObject.transform.position = shut + slid;
                gameObject.transform.rotation = Quaternion.LookRotation(sash.Outward, sash.Up);
            }
            Vector3 lossyScale = gameObject.transform.lossyScale;
            box.size = new Vector3((sash.EdgeRight - sash.EdgeLeft + margin * 2f) / Mathf.Max(lossyScale.x, 0.001f), (top - sash.EdgeBottom + margin * 2f) / Mathf.Max(lossyScale.y, 0.001f), depth / Mathf.Max(lossyScale.z, 0.001f));
        }

        // Something in the room between the eye and the window takes the shot itself.
        private static bool ShotBlockedInRoom(Vector3 eye, Vector3 direction, float distance, Transform window)
        {
            Transform player = GameManager.GetPlayerTransform();
            var hits = Physics.RaycastAll(eye, direction, distance, Utils.m_WeaponProjectileCollisionLayerMask, QueryTriggerInteraction.Ignore);
            foreach (var hit in hits)
            {
                Transform hitTransform = hit.collider != null ? hit.collider.transform : null;
                if (hitTransform == null) continue;
                if (player != null && hitTransform.IsChildOf(player)) continue;
                if (window != null && hitTransform.IsChildOf(window)) continue;
                // The window's own glass, frame and sash stand within a hand of its plane.
                if (hit.distance > distance - 0.15f) continue;
                return true;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(vp_Bullet), nameof(vp_Bullet.Start))]
    public class ShotThroughWindowPatch
    {
        // First, so that other mods judge the bullet's line from where it leaves the window, not from inside the parked room.
        [HarmonyPriority(Priority.First)]
        public static void Prefix(vp_Bullet __instance) { SeamlessInteriorsMod.MaybeSendShotThroughWindow(__instance); }
        public static void Postfix() { SeamlessInteriorsMod.AfterShotThroughWindow(); }
    }

    // ProcessFlee ends a flight as soon as the player is indoors, so while the player is in a room a fleeing animal is told the player is outdoors.
    [HarmonyPatch(typeof(BaseAi), nameof(BaseAi.ProcessFlee))]
    public class BaseAiFleePatch
    {
        public static void Prefix() { SeamlessInteriorsMod.s_FleeSeesOutdoors = SeamlessInteriorsMod.s_IsPlayerInsideClone; }
        public static void Postfix() { SeamlessInteriorsMod.s_FleeSeesOutdoors = false; }
    }

    // ProcessFlee asks the native method directly, past the managed hook in PlaceContext.
    [HarmonyPatch(typeof(Weather), nameof(Weather.IsIndoorEnvironment))]
    public class FleeSeesOutdoorsPatch
    {
        public static void Postfix(ref bool __result) { if (SeamlessInteriorsMod.s_FleeSeesOutdoors) __result = false; }
    }

    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.FixedUpdate))]
    public class ArrowThroughWindowPatch
    {
        public static void Prefix(ArrowItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }

    [HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.ReleaseThrownObject))]
    public class ThrownThroughWindowPatch
    {
        public static void Prefix(PlayerManager __instance, out GearItem __state) { __state = __instance.m_ThrownItem; }
        public static void Postfix(PlayerManager __instance, GearItem __state)
        {
            SeamlessInteriorsMod.FollowThrownThroughWindow(__state);
            if (__instance.m_ThrownItem != __state) SeamlessInteriorsMod.FollowThrownThroughWindow(__instance.m_ThrownItem);
        }
    }

    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.Fire))]
    public class ArrowFiredThroughWindowPatch
    {
        public static void Postfix(ArrowItem __instance)
        {
            SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance);
        }
    }

    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.LateUpdate))]
    public class ArrowThroughWindowLatePatch
    {
        public static void Prefix(ArrowItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }

    [HarmonyPatch(typeof(StoneItem), nameof(StoneItem.FixedUpdate))]
    public class StoneThroughWindowPatch
    {
        public static void Prefix(StoneItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }

    [HarmonyPatch(typeof(FlareGunRoundItem), nameof(FlareGunRoundItem.FixedUpdate))]
    public class FlareThroughWindowPatch
    {
        public static void Prefix(FlareGunRoundItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }
}
