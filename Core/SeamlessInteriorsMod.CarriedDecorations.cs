using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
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
                    var info = entry.Value;
                    if (info == null) continue;
                    if (info.m_State != Il2CppTLD.Placement.PlacementState.OnPlayer) continue;

                    string key = entry.Key;
                    if (!string.IsNullOrEmpty(key)) s_CarriedGuids.Add(key);
                }
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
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
            try { if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) return true; }
            catch { }

            string guid = null;
            try { guid = placeable.m_Guid; }
            catch { return false; }

            return IsCarriedDecoration(guid);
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
            catch { return; }

            GameObject beingPlaced = null;
            try
            {
                var playerManager = GameManager.GetPlayerManagerComponent();
                if (IsAliveDirect(playerManager)) beingPlaced = playerManager.m_ObjectToPlace;
            }
            catch { }

            // Collect first, switch off after: deactivating changes the registry while it is walked.
            s_CarriedToHide.Clear();
            s_CarriedSeenWrong.Clear();
            bool beingPlacedAlive = IsAliveDirect(beingPlaced);

            try
            {
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary == null) return;

                foreach (var entry in dictionary)
                {
                    var info = entry.Value;
                    if (info == null) continue;
                    if (info.m_State != Il2CppTLD.Placement.PlacementState.OnPlayer) continue;

                    var handle = info.m_Handle;
                    // Unity's null tests and == leave garbage per object (NoGarbageMath.cs): IsAliveDirect and pointers.
                    if (!IsAliveDirect(handle)) continue;
                    GameObject gameObject = handle.gameObject;
                    if (!IsAliveDirect(gameObject)) continue;
                    if (!gameObject.activeInHierarchy) continue;
                    if (beingPlacedAlive && gameObject.Pointer == beingPlaced.Pointer) continue;

                    int id = gameObject.GetInstanceID();
                    s_CarriedSeenWrong.Add(id);

                    // First sighting: remembered, not acted on.
                    if (s_CarriedSeenWrongPrevious.Contains(id)) s_CarriedToHide.Add(gameObject);
                }
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[CARRIED-DECOR] Check failed: {exception.Message}");
                return;
            }

            s_CarriedSeenWrongPrevious.Clear();
            foreach (int id in s_CarriedSeenWrong) s_CarriedSeenWrongPrevious.Add(id);

            foreach (var gameObject in s_CarriedToHide)
            {
                if (gameObject == null) continue;

                try { gameObject.SetActive(false); }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[CARRIED-DECOR] '{gameObject.name}' could not be hidden: {exception.Message}");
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
