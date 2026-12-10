using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class CarriedDecorations
    {
        // Decorations the player carries must not be restored as standing in a building; the placement registry, not the hierarchy, says which are carried.

        // Reads the placement registry once into a plain set, so the per-object question is a HashSet lookup with no interop.
        private const float CARRIED_GUID_CACHE_SECONDS = 0.5f;

        private static readonly System.Collections.Generic.HashSet<string> s_CarriedGuids =
            new System.Collections.Generic.HashSet<string>();
        private static float s_CarriedGuidsBuiltAt = -999f;

        private static void RefreshCarriedGuids()
        {
            float now = Time.realtimeSinceStartup;
            if (now - s_CarriedGuidsBuiltAt < CARRIED_GUID_CACHE_SECONDS) return;
            s_CarriedGuidsBuiltAt = now;

            s_CarriedGuids.Clear();

            try
            {
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary == null) return;

                foreach (var entry in dictionary)
                {
                    var placeableInfo = entry.Value;
                    if (placeableInfo == null) continue;
                    if (placeableInfo.m_State != Il2CppTLD.Placement.PlacementState.OnPlayer) continue;

                    string key = entry.Key;
                    if (!string.IsNullOrEmpty(key)) s_CarriedGuids.Add(key);
                }
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CARRIED-DECOR] Placement record could not be read: {exception.Message}");
            }
        }

        // Is the player carrying this decoration right now?
        public static bool IsCarriedDecoration(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return false;

            RefreshCarriedGuids();
            return s_CarriedGuids.Contains(guid);
        }

        public static bool IsCarriedDecoration(Il2CppTLD.Placement.Placeable placeable)
        {
            if (placeable == null) return false;

            // The object is standing on the player: nothing needs to be asked of anyone.
            try { if (ModServices.PlayerRefs.IsPlayerRoot(placeable.transform.root)) return true; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[CARRIED-DECOR] Reading whether the piece stands on the player failed", exception); }

            string guid = null;
            try { guid = placeable.m_Guid; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[CARRIED-DECOR] IsCarriedDecoration failed", exception); return false; }

            return IsCarriedDecoration(guid);
        }

        // Houses of one type share guids, so each save records which building a carried piece was taken from.
        private const string CarriedOriginsEntry = "carried_origins";
        private const char CARRIED_ORIGIN_SEPARATOR = '=';
        private static readonly System.Collections.Generic.Dictionary<string, string> s_CarriedOrigins =
            new System.Collections.Generic.Dictionary<string, string>();
        private static string s_CarriedOriginsSession;

        // Read once per loaded save.
        private static void LoadCarriedOrigins()
        {
            if (!ModServices.Saves.Prepare() || s_CarriedOriginsSession == ModServices.Saves.SessionToken) return;
            s_CarriedOriginsSession = ModServices.Saves.SessionToken;
            s_CarriedOrigins.Clear();

            string text = ModServices.Saves.Read(CarriedOriginsEntry);
            if (text == null) return;
            foreach (string line in text.Split('\n'))
            {
                int separator = line.IndexOf(CARRIED_ORIGIN_SEPARATOR);
                if (separator > 0) s_CarriedOrigins[line.Substring(0, separator)] = line.Substring(separator + 1);
            }
        }

        // The inventory is asked, not the placement registry: furniture picked up from a room is not in the registry until a load.
        // A piece picked up in this session is still the building's own object; one restored by a load keeps its recorded origin.
        internal static void SaveCarriedOrigins()
        {
            LoadCarriedOrigins();
            var origins = new System.Collections.Generic.Dictionary<string, string>();
            try
            {
                var inventory = GameManager.GetInventoryComponent();
                var decorations = inventory != null ? inventory.m_DecorationItems : null;
                if (decorations == null) return;

                for (int index = 0; index < decorations.Count; index++)
                {
                    var decoration = decorations[index];
                    if (!ModServices.LiveObjectCheck.IsAlive(decoration)) continue;

                    var placeable = decoration.GetComponent<Il2CppTLD.Placement.Placeable>();
                    if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;

                    string origin = FindOwningBuildingId(placeable);
                    if (origin == null) s_CarriedOrigins.TryGetValue(placeable.m_Guid, out origin);
                    if (origin != null) origins[placeable.m_Guid] = origin;
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[CARRIED-DECOR] Where the carried furniture came from could not be recorded", exception);
                return;
            }

            s_CarriedOrigins.Clear();
            var lines = new System.Collections.Generic.List<string>();
            foreach (var pair in origins)
            {
                s_CarriedOrigins[pair.Key] = pair.Value;
                lines.Add(pair.Key + CARRIED_ORIGIN_SEPARATOR + pair.Value);
            }
            ModServices.Saves.Write(CarriedOriginsEntry, string.Join("\n", lines));
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[CARRIED-DECOR] {lines.Count} carried pieces recorded with the building they came from.");
        }

        private static string FindOwningBuildingId(Il2CppTLD.Placement.Placeable placeable)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (instance != null && instance.MasterInterior != null && RoomPlaceableSave.IsRoomsOwnObject(instance, placeable))
                    return instance.Config.ResolvedInstanceId;
            return null;
        }

        // Is this room's piece the one in the backpack? Not when the carried one is known to come from another building.
        internal static bool IsCarriedOutOfRoom(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            if (!IsCarriedDecoration(placeable)) return false;
            try { if (ModServices.PlayerRefs.IsPlayerRoot(placeable.transform.root)) return true; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[CARRIED-DECOR] Reading whether the piece stands on the player failed", exception); }

            LoadCarriedOrigins();
            string origin;
            return !s_CarriedOrigins.TryGetValue(placeable.m_Guid, out origin) || origin == instance.Config.ResolvedInstanceId;
        }

        // A carried decoration must not also stand in the world: checked once a second, switching off only the GameObject.
        private const float CARRIED_DECORATION_CHECK_INTERVAL = 1f;
        private static float s_NextCarriedDecorationCheck;

        // Named in the log for the first few, then counted. This hides objects the player
        // can see, so it has to be possible to tell that it happened.
        private const int CARRIED_DECORATION_LOG_LIMIT = 10;
        private static int s_CarriedDecorationsHidden;

        // Reused so the once-a-second check allocates nothing while there is nothing wrong,
        // which is the whole game except for the few seconds after a region rebuild.
        private static readonly System.Collections.Generic.List<GameObject> s_CarriedToHide =
            new System.Collections.Generic.List<GameObject>();

        // Hides an object only after it has looked wrong on two checks a second apart, so a decoration being placed is not hidden.
        private static readonly System.Collections.Generic.HashSet<int> s_CarriedSeenWrong =
            new System.Collections.Generic.HashSet<int>();
        private static readonly System.Collections.Generic.HashSet<int> s_CarriedSeenWrongPrevious =
            new System.Collections.Generic.HashSet<int>();

        public static void TickCarriedDecorationGuard()
        {
            float now = Time.realtimeSinceStartup;
            if (now < s_NextCarriedDecorationCheck) return;
            s_NextCarriedDecorationCheck = now + CARRIED_DECORATION_CHECK_INTERVAL;

            try
            {
                if (Il2CppTLD.Placement.PlaceableManager.s_IsDeserializing) return;
                if (SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress()) return;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[CARRIED-DECOR] TickCarriedDecorationGuard failed", exception); return; }

            GameObject beingPlaced = null;
            try
            {
                var playerManager = GameManager.GetPlayerManagerComponent();
                if (ModServices.LiveObjectCheck.IsAlive(playerManager)) beingPlaced = playerManager.m_ObjectToPlace;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[CARRIED-DECOR] Reading the object being placed failed", exception); }

            // Collect first, switch off after: deactivating changes the registry while it is walked.
            s_CarriedToHide.Clear();
            s_CarriedSeenWrong.Clear();
            bool beingPlacedAlive = ModServices.LiveObjectCheck.IsAlive(beingPlaced);

            try
            {
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary == null) return;

                foreach (var entry in dictionary)
                {
                    var placeableInfo = entry.Value;
                    if (placeableInfo == null) continue;
                    if (placeableInfo.m_State != Il2CppTLD.Placement.PlacementState.OnPlayer) continue;

                    var handle = placeableInfo.m_Handle;
                    // Unity's null tests and == leave garbage per object (NoGarbageMath.cs): LiveObjectCheck.IsAlive and pointers.
                    if (!ModServices.LiveObjectCheck.IsAlive(handle)) continue;
                    GameObject gameObject = handle.gameObject;
                    if (!ModServices.LiveObjectCheck.IsAlive(gameObject)) continue;
                    if (!gameObject.activeInHierarchy) continue;
                    if (beingPlacedAlive && gameObject.Pointer == beingPlaced.Pointer) continue;

                    int unityId = gameObject.GetInstanceID();
                    s_CarriedSeenWrong.Add(unityId);

                    // First sighting: remembered, not acted on.
                    if (s_CarriedSeenWrongPrevious.Contains(unityId)) s_CarriedToHide.Add(gameObject);
                }
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CARRIED-DECOR] Check failed: {exception.Message}");
                return;
            }

            s_CarriedSeenWrongPrevious.Clear();
            foreach (int unityId in s_CarriedSeenWrong) s_CarriedSeenWrongPrevious.Add(unityId);

            foreach (var gameObject in s_CarriedToHide)
            {
                if (gameObject == null) continue;

#if SI_MULTIPLAYER
                SharedLoot.s_FurnitureTakenFromRooms.Add(gameObject.GetInstanceID());
#endif
                try { gameObject.SetActive(false); }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[CARRIED-DECOR] '{gameObject.name}' could not be hidden", exception);
                    continue;
                }

                if (s_CarriedDecorationsHidden < CARRIED_DECORATION_LOG_LIMIT)
                    ModLogger.Info($"[CARRIED-DECOR] '{gameObject.name}' was standing in the world even though it is in the backpack, hidden.");

                s_CarriedDecorationsHidden++;
            }

            s_CarriedToHide.Clear();
        }
    }
}
