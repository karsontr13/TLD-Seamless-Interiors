#if SI_MULTIPLAYER
using Il2Cpp;
using MelonLoader;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SeamlessInteriors
{
    // 13bit Multiplayer shares one world per region, so it is shown the whole region and every room as present.
    // It has no API: its methods are patched by name, only while it is installed.
    internal static class MultiplayerCompat
    {
        private const string TAG = "[MULTIPLAYER]";
        private const string MOD_NAME = "13bit Multiplayer";
        // The hooks name this version's internals; another version could take them and still behave differently.
        private const string SUPPORTED_VERSION = "1.0.0";
        private const string WORLD_NAMESPACE = "TLDMultiplayer.Network.World.";
        private const string NETWORK_NAMESPACE = "TLDMultiplayer.Network.";
        // The mod's own code; the network library packed into it is left alone.
        private const string OWN_CODE_NAMESPACE = "TLDMultiplayer";

        internal static bool IsInstalled { get; private set; }
        internal static Assembly ModAssembly { get; private set; }

        private static Type s_WorldSyncType;
        private static PropertyInfo s_IsHost;
        // The mod keys a region's furniture records by their kind and the object's id.
        private const string FURNITURE_RECORD_KEY_PREFIX = "decoration|";
        private static object s_RegionRecord;
        private static long s_ModUpdateStart;
        private static string s_SettledRoomsRegion;
        private static int s_SettledRoomsGeneration;
        private static PropertyInfo s_RecordContainers;
        private static PropertyInfo s_RecordObjects;
        private static PropertyInfo s_HostWorldInfo;
        private static FieldInfo s_WorldInfoId;
        private static FieldInfo s_WorldLink;
        private static PropertyInfo s_WorldLinkHost;
        private static PropertyInfo s_WorldHostStore;
        private static PropertyInfo s_WorldStoreId;
        // SI's window changes travel as the mod's own object records: it stores and passes on kinds it does not know.
        private const string WINDOW_RECORD_KIND = "si_window";
        private const string WINDOW_ON = "1";
        private const string WINDOW_OFF = "0";
        // Stands between the state and the shared clock's hour at which the window was changed.
        private const char WINDOW_HOUR_SEPARATOR = '@';
        private static MethodInfo s_SharedClockHours;
        private static PropertyInfo s_WorldSyncInstance;
        private static MethodInfo s_SendObjectRecord;
        private static PropertyInfo s_ObjectRecordKind;
        private static PropertyInfo s_ObjectRecordGuid;
        private static PropertyInfo s_ObjectRecordData;
        private static bool s_ApplyingLiveRecord;
        private static MethodInfo s_FindLooseGear;
        private static PropertyInfo s_ItemRecordGuid;
        private static MethodInfo s_FindFurniture;
        private static MethodInfo s_SetDoor;

        // A door another player moved while its room was switched off, waiting for the room to show.
        private struct WaitingDoor
        {
            internal OpenClose Door;
            internal bool Open;
        }

        private static readonly Dictionary<string, WaitingDoor> s_WaitingDoors = new Dictionary<string, WaitingDoor>();
        private static readonly List<string> s_ReadyDoors = new List<string>();
        private static readonly List<CallRedirect> s_Redirects = new List<CallRedirect>();

        private const float WAITING_REPORT_SECONDS = 15f;
        private static float s_NextWaitingReport;
        private static bool s_ReportedReady;
        private static readonly HashSet<string> s_ReportedErrors = new HashSet<string>();

        // Called before the first building is built, so the build settings are already forced then.
        internal static void Detect()
        {
            foreach (MelonBase melon in MelonBase.RegisteredMelons)
            {
                if (melon == null || melon.Info == null || melon.Info.Name != MOD_NAME) continue;
                if (melon.Info.Version != SUPPORTED_VERSION)
                {
                    ModLogger.Error($"{TAG} {MOD_NAME} {melon.Info.Version} is not supported yet (only {SUPPORTED_VERSION}); playing both together can delete items and furniture.");
                    continue;
                }
                IsInstalled = true;
                ModAssembly = melon.GetType().Assembly;
                ModLogger.Info($"{TAG} {MOD_NAME} {melon.Info.Version} found: every building of a region is built and filled while it loads.");
            }
        }

        internal static void Install(HarmonyLib.Harmony harmony)
        {
            Detect();
            if (!IsInstalled) return;

            var missing = new List<string>();
            s_WorldSyncType = ModAssembly.GetType(WORLD_NAMESPACE + "WorldSync");
            Type decorationSyncType = ModAssembly.GetType(WORLD_NAMESPACE + "DecorationSync");
            Type objectSyncType = ModAssembly.GetType(WORLD_NAMESPACE + "ObjectSync");
            Type partnerCollisionType = ModAssembly.GetType(NETWORK_NAMESPACE + "PartnerCollision");

            RedirectGameCalls(harmony, missing);
            Type modType = ModAssembly.GetType(OWN_CODE_NAMESPACE + ".Main");
            foreach (string update in new[] { "OnUpdate", "OnLateUpdate" })
                Patch(harmony, modType, update, nameof(BeginModUpdate), null, missing, nameof(EndModUpdate));

            Type coopNetworkType = ModAssembly.GetType(NETWORK_NAMESPACE + "CoopNetwork");
            s_IsHost = coopNetworkType != null ? AccessTools.Property(coopNetworkType, "IsHost") : null;
            if (s_IsHost == null) missing.Add("CoopNetwork.IsHost");
            InstallContainerSharing(harmony, decorationSyncType, coopNetworkType, missing);

            InstallWindowSharing(harmony, objectSyncType, missing);
            Patch(harmony, decorationSyncType, "Baseline", null, nameof(ShareHostWindowsAfterBaseline), missing);

            RedirectActiveChecks(harmony, s_WorldSyncType, "IsLoose", missing);
            RedirectActiveChecks(harmony, decorationSyncType, "PoseOf", missing);
            RedirectActiveChecks(harmony, objectSyncType, "Apply", missing);

            Patch(harmony, s_WorldSyncType, "Update", nameof(HoldSyncUntilRoomsReady), null, missing);
            Patch(harmony, s_WorldSyncType, "FindContainer", nameof(FindContainerByItsId), null, missing);
            Patch(harmony, s_WorldSyncType, "OnGearPlaced", null, nameof(RehomePlacedGear), missing);
            Patch(harmony, s_WorldSyncType, "Spawn", null, nameof(RehomeSpawnedGear), missing);
            Patch(harmony, partnerCollisionType, "Update", null, nameof(ShowPartnerWhereTheyStand), missing);

            Patch(harmony, decorationSyncType, "Apply", null, nameof(RehomeMovedFurniture), missing);
            s_FindFurniture = decorationSyncType != null ? AccessTools.Method(decorationSyncType, "Find") : null;
            if (s_FindFurniture == null) missing.Add("DecorationSync.Find");

            s_SetDoor = objectSyncType != null ? AccessTools.Method(objectSyncType, "SetDoor") : null;
            Patch(harmony, objectSyncType, "SetDoor", nameof(HoldDoorOfHiddenRoom), null, missing);
            Patch(harmony, s_WorldSyncType, "ApplyPartnerLid", nameof(HoldLidOfHiddenRoom), null, missing);

            s_FindLooseGear = s_WorldSyncType != null ? AccessTools.Method(s_WorldSyncType, "FindLoose") : null;
            Type itemRecordType = ModAssembly.GetType(NETWORK_NAMESPACE + "ItemRecord");
            s_ItemRecordGuid = itemRecordType != null ? AccessTools.Property(itemRecordType, "Guid") : null;
            if (s_FindLooseGear == null) missing.Add("WorldSync.FindLoose");
            if (s_ItemRecordGuid == null) missing.Add("ItemRecord.Guid");

            if (missing.Count == 0)
                ModLogger.Info($"{TAG} Compatibility installed ({string.Join(", ", s_Redirects)}).");
            else
                ModLogger.Error($"{TAG} This version of {MOD_NAME} is not supported; playing both together can delete items and furniture. Missing: {string.Join(", ", missing)}");
        }

        // ─── Patching ───

        private static void Patch(HarmonyLib.Harmony harmony, Type type, string methodName, string prefixName, string postfixName, List<string> missing,
            string finalizerName = null)
        {
            string label = (type != null ? type.Name : "?") + "." + methodName;
            try
            {
                MethodInfo target = type != null ? AccessTools.Method(type, methodName) : null;
                if (target == null) { missing.Add(label); return; }
                harmony.Patch(target, prefixName != null ? Hook(prefixName) : null, postfixName != null ? Hook(postfixName) : null,
                    finalizer: finalizerName != null ? Hook(finalizerName) : null);
            }
            catch (Exception exception)
            {
                missing.Add($"{label} ({exception.Message})");
            }
        }

        private static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(MultiplayerCompat).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
        }

        private sealed class CallRedirect
        {
            internal string Label;
            internal MethodInfo Original;
            internal MethodInfo Replacement;
            internal int Methods;

            public override string ToString() { return $"{Label} in {Methods} methods"; }
        }

        private static void AddRedirect(string label, MethodInfo original, string replacementName, List<string> missing)
        {
            MethodInfo replacement = AccessTools.Method(typeof(SeamlessInteriorsMod), replacementName);
            if (original == null || replacement == null) { missing.Add(label); return; }
            s_Redirects.Add(new CallRedirect { Label = label, Original = original, Replacement = replacement });
        }

        // Inside a building SI shows mods the interior's scene name, and buildings of one type share guids.
        // Both would break the one shared world, so the mod's own reads are answered by SI.
        private static void RedirectGameCalls(HarmonyLib.Harmony harmony, List<string> missing)
        {
            AddRedirect("real scene name", AccessTools.PropertyGetter(typeof(GameManager), "m_ActiveScene"),
                nameof(SeamlessInteriorsMod.RealActiveSceneName), missing);
            AddRedirect("object ids", AccessTools.Method(typeof(ObjectGuid), "MaybeGetGuidFromGameObject", new[] { typeof(GameObject) }),
                nameof(SeamlessInteriorsMod.SharedGuidOf), missing);
            AddRedirect("id lookups", AccessTools.Method(typeof(Il2CppTLD.PDID.PdidTable), "GetGameObject", new[] { typeof(string) }),
                nameof(SeamlessInteriorsMod.FindBySharedGuid), missing);
            AddRedirect("fire lookups", AccessTools.Method(typeof(FireManager), "FindFireByGuid", new[] { typeof(string) }),
                nameof(SeamlessInteriorsMod.FindFireBySharedGuid), missing);

            Type[] types;
            try { types = ModAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException exception) { types = exception.Types; }

            foreach (Type type in types)
            {
                if (type == null || type.ContainsGenericParameters) continue;
                if (type.Namespace == null || !type.Namespace.StartsWith(OWN_CODE_NAMESPACE, StringComparison.Ordinal)) continue;
                foreach (MethodInfo method in type.GetMethods(AccessTools.allDeclared))
                {
                    if (method.ContainsGenericParameters || method.GetMethodBody() == null) continue;
                    try { RedirectCallsIn(harmony, method); }
                    catch (Exception exception) { missing.Add($"{type.Name}.{method.Name} ({exception.Message})"); }
                }
            }

            foreach (CallRedirect redirect in s_Redirects)
                if (redirect.Methods == 0) missing.Add(redirect.Label);
        }

        private static void RedirectCallsIn(HarmonyLib.Harmony harmony, MethodInfo method)
        {
            bool any = false;
            foreach (KeyValuePair<OpCode, object> instruction in PatchProcessor.ReadMethodBody(method))
            {
                foreach (CallRedirect redirect in s_Redirects)
                    if (redirect.Original.Equals(instruction.Value)) any = true;
            }
            if (!any) return;

            foreach (CallRedirect redirect in s_Redirects)
                if (Calls(method, redirect.Original)) redirect.Methods++;
            harmony.Patch(method, transpiler: Hook(nameof(AnswerGameCalls)));
        }

        private static bool Calls(MethodBase method, MethodInfo called)
        {
            foreach (KeyValuePair<OpCode, object> instruction in PatchProcessor.ReadMethodBody(method))
                if (called.Equals(instruction.Value)) return true;
            return false;
        }

        private static IEnumerable<CodeInstruction> AnswerGameCalls(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                foreach (CallRedirect redirect in s_Redirects)
                {
                    if (!redirect.Original.Equals(instruction.operand)) continue;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = redirect.Replacement;
                    break;
                }
                yield return instruction;
            }
        }

        // A closed room is switched off; its content still exists for the other players.
        private static void RedirectActiveChecks(HarmonyLib.Harmony harmony, Type type, string methodName, List<string> missing)
        {
            string label = (type != null ? type.Name : "?") + "." + methodName;
            try
            {
                MethodInfo target = type != null ? AccessTools.Method(type, methodName) : null;
                MethodInfo activeCheck = AccessTools.PropertyGetter(typeof(GameObject), "activeInHierarchy");
                if (target == null || !Calls(target, activeCheck)) { missing.Add(label); return; }
                harmony.Patch(target, transpiler: Hook(nameof(CountClosedRoomsAsPresent)));
            }
            catch (Exception exception)
            {
                missing.Add($"{label} ({exception.Message})");
            }
        }

        private static IEnumerable<CodeInstruction> CountClosedRoomsAsPresent(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceCall(instructions, AccessTools.PropertyGetter(typeof(GameObject), "activeInHierarchy"),
                AccessTools.Method(typeof(SeamlessInteriorsMod), nameof(SeamlessInteriorsMod.IsPresentForOtherPlayers)));
        }

        private static IEnumerable<CodeInstruction> ReplaceCall(IEnumerable<CodeInstruction> instructions, MethodInfo from, MethodInfo to)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                if (from.Equals(instruction.operand))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = to;
                }
                yield return instruction;
            }
        }

        // ─── Shared world ───

        // The mod compares the world with its record once per region; a room built or filled later would read as changes.
        // Until then the mod is told there is no world, so it also drops the previous region's state.
        private static void HoldSyncUntilRoomsReady(ref string __0)
        {
            if (__0 == null) return;

            string waitingFor;
            if (SeamlessInteriorsMod.AreRegionRoomsReady(__0, out waitingFor))
            {
                if (!s_ReportedReady) ModLogger.Info($"{TAG} Every building is ready; the world is shared.");
                s_ReportedReady = true;
                SettleRoomsOnce(__0);
                return;
            }

            s_ReportedReady = false;
            s_SettledRoomsRegion = null;
            if (Time.unscaledTime >= s_NextWaitingReport)
            {
                s_NextWaitingReport = Time.unscaledTime + WAITING_REPORT_SECONDS;
                ModLogger.Info($"{TAG} The world is not shared yet, waiting for {waitingFor}.");
            }
            __0 = null;
        }

        // Windows the host cleaned or opened before the region was shared are not in the shared record yet.
        private static void ShareHostWindowsAfterBaseline()
        {
            if (s_IsHost == null) return;
            try
            {
                if ((bool)s_IsHost.GetValue(null)) SeamlessInteriorsMod.ShareRegionWindowStates();
            }
            catch (Exception exception) { ReportOnce("host windows", exception); }
        }

        // The shared record of the region being entered, which the mod applies before it notes how the furniture stands.
        private static void RememberRegionRecord(object __1)
        {
            s_RegionRecord = __1;
        }

        // Before the mod first reads the region, once per load: the rooms get the random sets and boxes every player gets.
        private static void SettleRoomsOnce(string region)
        {
            if (s_SettledRoomsGeneration == SeamlessInteriorsMod.s_SceneGeneration && s_SettledRoomsRegion == region) return;
            try
            {
                string worldId = SharedWorldId();
                if (string.IsNullOrEmpty(worldId)) return;
                s_SettledRoomsGeneration = SeamlessInteriorsMod.s_SceneGeneration;
                s_SettledRoomsRegion = region;

                int pickedSets, keptSets;
                SeamlessInteriorsMod.SettleRoomLoot(worldId, out pickedSets, out keptSets);
                ModLogger.Info($"{TAG} Rooms settled by the shared world: {pickedSets} random sets picked, {keptSets} kept as searched; "
                    + SeamlessInteriorsMod.DescribeRoomContainers() + ".");
            }
            catch (Exception exception) { ReportOnce("room random sets", exception); }
        }

        // Runs after the mod applied the record and before it notes how the furniture stands, so nothing here is sent as a change.
        private static void ShowRecordedContainersBeforeBaseline()
        {
            if (s_RegionRecord == null || s_RecordContainers == null || s_RecordObjects == null) return;
            try
            {
                var sharedContainers = s_RecordContainers.GetValue(s_RegionRecord) as IDictionary;
                var sharedObjects = s_RecordObjects.GetValue(s_RegionRecord) as IDictionary;
                if (sharedContainers == null || sharedObjects == null) return;

                SeamlessInteriorsMod.ShowRecordedContainers(sharedContainers, sharedObjects, FURNITURE_RECORD_KEY_PREFIX);
                ModLogger.Info($"{TAG} With the shared record applied, {SeamlessInteriorsMod.DescribeRoomContainers()}.");
            }
            catch (Exception exception) { ReportOnce("recorded containers", exception); }
        }

        // A client is told the world's id when it joins; the host holds it in its own record.
        private static string SharedWorldId()
        {
            object hostWorld = s_HostWorldInfo.GetValue(null);
            if (hostWorld != null) return s_WorldInfoId.GetValue(hostWorld) as string;

            object worldLink = s_WorldLink.GetValue(null);
            object worldHost = worldLink != null ? s_WorldLinkHost.GetValue(worldLink) : null;
            object store = worldHost != null ? s_WorldHostStore.GetValue(worldHost) : null;
            return store != null ? s_WorldStoreId.GetValue(store) as string : null;
        }

        private static void InstallContainerSharing(HarmonyLib.Harmony harmony, Type decorationSyncType, Type coopNetworkType, List<string> missing)
        {
            Type sceneRecordType = ModAssembly.GetType(WORLD_NAMESPACE + "SceneRecord");
            s_RecordContainers = sceneRecordType != null ? AccessTools.Property(sceneRecordType, "Containers") : null;
            s_RecordObjects = sceneRecordType != null ? AccessTools.Property(sceneRecordType, "Objects") : null;
            if (s_RecordContainers == null || s_RecordObjects == null) missing.Add("SceneRecord");

            Type worldInfoType = ModAssembly.GetType(NETWORK_NAMESPACE + "WorldInfoData");
            s_HostWorldInfo = coopNetworkType != null ? AccessTools.Property(coopNetworkType, "HostWorld") : null;
            s_WorldInfoId = worldInfoType != null ? AccessTools.Field(worldInfoType, "WorldId") : null;
            s_WorldLink = coopNetworkType != null ? AccessTools.Field(coopNetworkType, "s_World") : null;
            Type worldLinkType = ModAssembly.GetType(WORLD_NAMESPACE + "WorldLink");
            Type worldHostType = ModAssembly.GetType(WORLD_NAMESPACE + "WorldHost");
            Type worldStoreType = ModAssembly.GetType(WORLD_NAMESPACE + "WorldStore");
            s_WorldLinkHost = worldLinkType != null ? AccessTools.Property(worldLinkType, "Host") : null;
            s_WorldHostStore = worldHostType != null ? AccessTools.Property(worldHostType, "Store") : null;
            s_WorldStoreId = worldStoreType != null ? AccessTools.Property(worldStoreType, "WorldId") : null;
            if (s_HostWorldInfo == null || s_WorldInfoId == null || s_WorldLink == null || s_WorldLinkHost == null
                || s_WorldHostStore == null || s_WorldStoreId == null) missing.Add("shared world id");

            Patch(harmony, s_WorldSyncType, "OnSceneSnapshot", nameof(RememberRegionRecord), null, missing);
            Patch(harmony, decorationSyncType, "Baseline", nameof(ShowRecordedContainersBeforeBaseline), null, missing);
        }

        private static void InstallWindowSharing(HarmonyLib.Harmony harmony, Type objectSyncType, List<string> missing)
        {
            Type objectRecordType = ModAssembly.GetType(NETWORK_NAMESPACE + "ObjectRecord");
            s_ObjectRecordKind = objectRecordType != null ? AccessTools.Property(objectRecordType, "Kind") : null;
            s_ObjectRecordGuid = objectRecordType != null ? AccessTools.Property(objectRecordType, "Guid") : null;
            s_ObjectRecordData = objectRecordType != null ? AccessTools.Property(objectRecordType, "Data") : null;
            s_WorldSyncInstance = s_WorldSyncType != null ? AccessTools.Property(s_WorldSyncType, "Instance") : null;
            s_SendObjectRecord = s_WorldSyncType != null ? AccessTools.Method(s_WorldSyncType, "SendObjectRecord") : null;
            if (s_ObjectRecordKind == null || s_ObjectRecordGuid == null || s_ObjectRecordData == null) missing.Add("ObjectRecord");
            if (s_WorldSyncInstance == null || s_SendObjectRecord == null) missing.Add("WorldSync.SendObjectRecord");
            Type evolveSyncType = ModAssembly.GetType(WORLD_NAMESPACE + "EvolveSync");
            s_SharedClockHours = evolveSyncType != null ? AccessTools.Method(evolveSyncType, "SharedHours") : null;
            if (s_SharedClockHours == null) missing.Add("EvolveSync.SharedHours");

            Patch(harmony, s_WorldSyncType, "OnObjectState", nameof(BeginLiveRecord), null, missing, nameof(EndLiveRecord));
            Patch(harmony, objectSyncType, "Apply", nameof(TakeWindowRecord), null, missing);
        }

        // The mod sends nothing outside a session, before the world is shared, or while it applies what it received.
        internal static void SendWindowState(string key, bool on, float hoursSinceChange)
        {
            if (s_WorldSyncInstance == null || s_SendObjectRecord == null || s_SharedClockHours == null) return;
            try
            {
                object worldSync = s_WorldSyncInstance.GetValue(null);
                if (worldSync == null) return;
                float changedAtHour = SharedClockHours() - hoursSinceChange;
                string data = (on ? WINDOW_ON : WINDOW_OFF) + WINDOW_HOUR_SEPARATOR + changedAtHour.ToString("R", CultureInfo.InvariantCulture);
                s_SendObjectRecord.Invoke(worldSync, new object[] { WINDOW_RECORD_KIND, key, data });
            }
            catch (Exception exception) { ReportOnce("window change", exception); }
        }

        private static float SharedClockHours()
        {
            return (float)s_SharedClockHours.Invoke(null, null);
        }

        private static void ApplyWindowRecord(string key, string data)
        {
            string[] parts = data.Split(WINDOW_HOUR_SEPARATOR);
            float? hoursSinceChange = null;
            float changedAtHour;
            if (parts.Length > 1 && s_SharedClockHours != null
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out changedAtHour))
                hoursSinceChange = Mathf.Max(0f, SharedClockHours() - changedAtHour);
            SeamlessInteriorsMod.ApplySharedWindowChange(key, WINDOW_ON.Equals(parts[0]), s_ApplyingLiveRecord, hoursSinceChange);
        }

        // A change made just now, as opposed to one read from the shared world when a region is entered.
        private static void BeginLiveRecord()
        {
            s_ApplyingLiveRecord = true;
        }

        private static void EndLiveRecord()
        {
            s_ApplyingLiveRecord = false;
        }

        private static bool TakeWindowRecord(object __0)
        {
            if (__0 == null || s_ObjectRecordKind == null || s_ObjectRecordGuid == null || s_ObjectRecordData == null) return true;
            try
            {
                if (!WINDOW_RECORD_KIND.Equals(s_ObjectRecordKind.GetValue(__0))) return true;
                var key = s_ObjectRecordGuid.GetValue(__0) as string;
                var data = s_ObjectRecordData.GetValue(__0) as string;
                if (key != null && data != null) ApplyWindowRecord(key, data);
                return false;
            }
            catch (Exception exception)
            {
                ReportOnce("window record", exception);
                return true;
            }
        }

        // The mod sees the real region, so SI's views and their check of who is asking are off while it updates.
        private static void BeginModUpdate(out bool __state)
        {
            s_ModUpdateStart = SeamlessInteriorsMod.PerfProbe.Begin();
            __state = SeamlessInteriorsMod.BeginRealView();
            ApplyWaitingDoors();
        }

        private static void EndModUpdate(bool __state)
        {
            SeamlessInteriorsMod.EndRealView(__state);
            SeamlessInteriorsMod.PerfProbe.Timed(SeamlessInteriorsMod.PerfProbe.CoopCall.ModUpdate, s_ModUpdateStart);
        }

        // The mod searches only switched-on objects and searches the whole scene again for each one it misses,
        // as every container of a closed room would; the id finds it at once.
        private static bool FindContainerByItsId(string __0, ref Container __result)
        {
            if (string.IsNullOrEmpty(__0)) return true;
            try
            {
                GameObject found = SeamlessInteriorsMod.FindBySharedGuid(__0);
                Container container = found != null ? found.GetComponent<Container>() : null;
                if (container == null) return true;
                __result = container;
                return false;
            }
            catch (Exception exception)
            {
                ReportOnce("container search", exception);
                return true;
            }
        }

        private static bool HoldDoorOfHiddenRoom(OpenClose __0, string __1, bool __2)
        {
            if (__0 == null || string.IsNullOrEmpty(__1)) return true;
            try
            {
                if (!SeamlessInteriorsMod.IsInHiddenRoom(__0.gameObject))
                {
                    s_WaitingDoors.Remove(__1);
                    return true;
                }
                s_WaitingDoors[__1] = new WaitingDoor { Door = __0, Open = __2 };
                return false;
            }
            catch (Exception exception)
            {
                ReportOnce("door in a hidden room", exception);
                return true;
            }
        }

        // The mod keeps a lid it has not played and asks again every frame, so skipping it is enough.
        private static bool HoldLidOfHiddenRoom(string __0)
        {
            if (string.IsNullOrEmpty(__0)) return true;
            try
            {
                GameObject container = SeamlessInteriorsMod.FindBySharedGuid(__0);
                return container == null || !SeamlessInteriorsMod.IsInHiddenRoom(container);
            }
            catch (Exception exception)
            {
                ReportOnce("container lid in a hidden room", exception);
                return true;
            }
        }

        private static void ApplyWaitingDoors()
        {
            if (s_WaitingDoors.Count == 0) return;
            try
            {
                s_ReadyDoors.Clear();
                foreach (var pair in s_WaitingDoors)
                    if (pair.Value.Door == null || !SeamlessInteriorsMod.IsInHiddenRoom(pair.Value.Door.gameObject)) s_ReadyDoors.Add(pair.Key);

                for (int index = 0; index < s_ReadyDoors.Count; index++)
                {
                    WaitingDoor waiting = s_WaitingDoors[s_ReadyDoors[index]];
                    s_WaitingDoors.Remove(s_ReadyDoors[index]);
                    if (waiting.Door != null) s_SetDoor.Invoke(null, new object[] { waiting.Door, s_ReadyDoors[index], waiting.Open });
                }
            }
            catch (Exception exception) { ReportOnce("waiting door", exception); }
        }

        // The object is asked of the co-op mod itself, so it is the one the mod just moved.
        private static void RehomeMovedFurniture(object __0)
        {
            if (__0 == null || s_FindFurniture == null || s_ObjectRecordGuid == null) return;
            try
            {
                var furniture = s_FindFurniture.Invoke(null, new[] { s_ObjectRecordGuid.GetValue(__0) }) as GameObject;
                SeamlessInteriorsMod.RehomeSharedFurniture(furniture);
            }
            catch (Exception exception) { ReportOnce("moved furniture", exception); }
        }

        private static void RehomeSpawnedGear(GearItem __result)
        {
            try { SeamlessInteriorsMod.RehomeSharedGear(__result); }
            catch (Exception exception) { ReportOnce("new item", exception); }
        }

        private static void RehomePlacedGear(object __1)
        {
            if (__1 == null || s_FindLooseGear == null || s_ItemRecordGuid == null) return;
            try
            {
                var gear = s_FindLooseGear.Invoke(null, new[] { s_ItemRecordGuid.GetValue(__1) }) as GearItem;
                SeamlessInteriorsMod.RehomeSharedGear(gear);
            }
            catch (Exception exception) { ReportOnce("placed item", exception); }
        }

        // ─── Partner figures ───

        // Runs every frame for every visible partner, right after the mod moved the figure.
        private static void ShowPartnerWhereTheyStand(int __0, GameObject __1)
        {
            if (__1 == null) return;
            try { SeamlessInteriorsMod.PlacePartnerFigureInView(__0, __1); }
            catch (Exception exception) { ReportOnce("partner figure", exception); }
        }

        private static void ReportOnce(string what, Exception exception)
        {
            if (s_ReportedErrors.Add(what + exception.GetType().Name))
                ModLogger.Warning($"{TAG} {what} failed: {exception}");
        }
    }
}
#else
namespace SeamlessInteriors
{
    // Player builds leave the 13bit Multiplayer compatibility out (developer builds: -p:SIMultiplayer=true).
    internal static class MultiplayerCompat
    {
        internal const bool IsInstalled = false;
        internal static System.Reflection.Assembly ModAssembly => null;
        internal static void Install(HarmonyLib.Harmony harmony) { }
    }
}
#endif
