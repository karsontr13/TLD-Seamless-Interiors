using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class VanillaIndex
    {
        // ─── Taken in Run, while the clone still holds the untouched scene template ───
        public static void CaptureVanillaFacts(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;
            var vanillaRoomFacts = new VanillaRoomFacts
            {
                Id = instance.Config.ResolvedInstanceId,
                Scene = instance.Config.InteriorSceneBaseName,
                Region = instance.Config.ExteriorSceneName
            };
            Transform root = instance.MasterInterior.transform;
            try
            {
                // Gear and loot pickers the game must count as spawned (see BuildSpawnedInOldSavesList).
                foreach (var gearItem in instance.MasterInterior.GetComponentsInChildren<GearItem>(true))
                    if (gearItem != null) AddId(vanillaRoomFacts.SceneIds, gearItem.GetComponent<ObjectGuid>());
                foreach (var randomSpawnObject in instance.MasterInterior.GetComponentsInChildren<RandomSpawnObject>(true))
                    if (randomSpawnObject != null) AddId(vanillaRoomFacts.SceneIds, randomSpawnObject.GetComponent<ObjectGuid>());

                foreach (var container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                {
                    if (container == null) continue;
                    var containerFact = new ContainerFact
                    {
                        Guid = SceneGuidOf(container.GetComponent<ObjectGuid>()),
                        Name = SaveText.CleanGearName(container.gameObject.name),
                        Position = root.InverseTransformPoint(container.transform.position),
                        Rotation = Quaternion.Inverse(root.rotation) * container.transform.rotation
                    };
                    // A container on movable furniture follows the furniture's saved transform.
                    var placeable = PlaceableAbove(container.transform, root);
                    if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid))
                    {
                        containerFact.PlaceableGuid = placeable.m_Guid;
                        containerFact.RelativePosition = placeable.transform.InverseTransformPoint(container.transform.position);
                        containerFact.RelativeRotation = Quaternion.Inverse(placeable.transform.rotation) * container.transform.rotation;
                    }
                    if (containerFact.Guid != null) vanillaRoomFacts.Containers.Add(containerFact);
                }

                foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
                {
                    if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid) || vanillaRoomFacts.Placeables.ContainsKey(placeable.m_Guid)) continue;
                    if (StableGuids.HasStableGuid(placeable) || RoomPlaceableSave.IsSpawnedPlaceable(instance, placeable)) continue;
                    var data = placeable.Serialize();
                    string serialized = data != null ? Utils.SerializeObject(data) : null;
                    if (string.IsNullOrEmpty(serialized)) continue;
                    vanillaRoomFacts.Placeables[placeable.m_Guid] = new PlaceableFact
                    {
                        Guid = placeable.m_Guid,
                        Name = SaveText.ExtractString(serialized, "\"m_Name\":\"", "\""),
                        Addressable = SaveText.ExtractString(serialized, "\"m_Addressable\":\"", "\"")
                    };
                }

                foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Fire>(true))
                {
                    if (fire == null) continue;
                    var stove = StoveAbove(fire.transform);
                    string guid = RoomFireSave.GetFireKey(fire);
                    if (stove == null || string.IsNullOrEmpty(guid)) continue;
                    vanillaRoomFacts.Fires.Add(new FireFact
                    {
                        Guid = guid,
                        StovePosition = root.InverseTransformPoint(stove.transform.position),
                        FirePosition = root.InverseTransformPoint(fire.transform.position),
                        FireRotation = Quaternion.Inverse(root.rotation) * fire.transform.rotation
                    });
                }

                // The room's extent, from its meshes' positions; tells which building a world position belongs to.
                bool any = false;
                foreach (var meshRenderer in instance.MasterInterior.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (meshRenderer == null) continue;
                    Vector3 localPosition = root.InverseTransformPoint(meshRenderer.transform.position);
                    if (!any) { vanillaRoomFacts.BoundsMinimum = vanillaRoomFacts.BoundsMaximum = localPosition; any = true; }
                    else { vanillaRoomFacts.BoundsMinimum = Vector3.Min(vanillaRoomFacts.BoundsMinimum, localPosition); vanillaRoomFacts.BoundsMaximum = Vector3.Max(vanillaRoomFacts.BoundsMaximum, localPosition); }
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[UNINSTALL] {vanillaRoomFacts.Id}: scene facts could not be read", exception);
                return;
            }
            instance.VanillaFacts = vanillaRoomFacts;
        }

        // At the end of Run and at every save: the clone's place and the vanilla key, then the file.
        public static void UpdateVanillaFacts(SeamlessInteriorInstance instance)
        {
            var vanillaRoomFacts = instance?.VanillaFacts;
            if (vanillaRoomFacts == null || instance.MasterInterior == null || !instance.RunCompleted) return;
            Transform root = instance.MasterInterior.transform;
            vanillaRoomFacts.WorldToLocal = root.worldToLocalMatrix;
            vanillaRoomFacts.InverseRotation = Quaternion.Inverse(root.rotation);
            vanillaRoomFacts.HasTransform = true;
            vanillaRoomFacts.Key = VanillaExport.ResolveVanillaSceneKey(instance);
            if (string.IsNullOrEmpty(vanillaRoomFacts.Key)) return;
            if (vanillaRoomFacts.Doors.Count == 0 && string.IsNullOrEmpty(instance.Config.LegacySceneKeyOverride)) CaptureDoorFacts(instance, vanillaRoomFacts);
            BorrowSceneFacts(vanillaRoomFacts);

            // Some rooms (TrailerE) get their contents after Run; taken again once, while nothing has moved yet.
            if (vanillaRoomFacts.Containers.Count == 0 && vanillaRoomFacts.Placeables.Count == 0 && !instance.VanillaFactsRetaken && !instance.ContentHydrated)
            {
                instance.VanillaFactsRetaken = true;
                CaptureVanillaFacts(instance);
                if (instance.VanillaFacts == null || instance.VanillaFacts == vanillaRoomFacts) return;
                instance.VanillaFacts.WorldToLocal = vanillaRoomFacts.WorldToLocal;
                instance.VanillaFacts.InverseRotation = vanillaRoomFacts.InverseRotation;
                instance.VanillaFacts.HasTransform = true;
                instance.VanillaFacts.Key = vanillaRoomFacts.Key;
                vanillaRoomFacts = instance.VanillaFacts;
                if (vanillaRoomFacts.Containers.Count == 0 && vanillaRoomFacts.Placeables.Count == 0) return;
            }

            string text = WriteFacts(vanillaRoomFacts);
            string known;
            if (s_WrittenFacts.TryGetValue(vanillaRoomFacts.Id, out known) && known == text) return;
            string path = GetLocalFactsPath(vanillaRoomFacts.Id);
            try
            {
                if (!File.Exists(path) || File.ReadAllText(path) != text)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, text);
                }
                s_WrittenFacts[vanillaRoomFacts.Id] = text;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[UNINSTALL] {vanillaRoomFacts.Id}: index not written", exception);
            }
        }

        private static readonly Dictionary<string, string> s_WrittenFacts = new Dictionary<string, string>();

        // A building copied from another one of the same scene has no PDIDs of its own; the scene's ids are
        // the same in every copy, so they come from a building that has them. Key and place stay its own.
        public static void BorrowSceneFacts(VanillaRoomFacts vanillaRoomFacts)
        {
            if (vanillaRoomFacts == null || vanillaRoomFacts.SceneIds.Count > 0 || vanillaRoomFacts.Containers.Count > 0 || vanillaRoomFacts.Placeables.Count > 0) return;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (config.InteriorSceneBaseName != vanillaRoomFacts.Scene || config.ResolvedInstanceId == vanillaRoomFacts.Id) continue;
                SeamlessInteriorInstance other;
                VanillaRoomFacts source = ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out other) && other != null ? other.VanillaFacts : null;
                if (source == null || source.Placeables.Count == 0) source = FindVanillaFacts(config.ResolvedInstanceId);
                if (source == null || (source.Placeables.Count == 0 && source.Containers.Count == 0)) continue;

                foreach (string sceneId in source.SceneIds) vanillaRoomFacts.SceneIds.Add(sceneId);
                vanillaRoomFacts.Containers.AddRange(source.Containers);
                foreach (var pair in source.Placeables) vanillaRoomFacts.Placeables[pair.Key] = pair.Value;
                vanillaRoomFacts.Fires.AddRange(source.Fires);
                return;
            }
        }

        public static void UpdateAllVanillaFacts()
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values) UpdateVanillaFacts(instance);
        }

        // This machine's index first (it comes from the game as it is now), then the one shipped with the mod.
        public static VanillaRoomFacts FindVanillaFacts(string instanceId)
        {
            try
            {
                string path = GetLocalFactsPath(instanceId);
                if (File.Exists(path))
                {
                    var local = ReadFacts(File.ReadAllText(path));
                    if (local.Count > 0) return local[0];
                }
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] Reading the local facts file failed", exception); }
            VanillaRoomFacts shipped;
            return ShippedFacts().TryGetValue(instanceId, out shipped) ? shipped : null;
        }

        private static string GetLocalFactsPath(string instanceId)
        {
            return Path.Combine(Path.Combine(ModServices.ModPaths.DataDirectory(), "VanillaIndex"), instanceId + ".txt");
        }

        private static Dictionary<string, VanillaRoomFacts> s_ShippedFacts;

        private static Dictionary<string, VanillaRoomFacts> ShippedFacts()
        {
            if (s_ShippedFacts != null) return s_ShippedFacts;
            s_ShippedFacts = new Dictionary<string, VanillaRoomFacts>();
            try
            {
                var assembly = typeof(SeamlessInteriorsMod).Assembly;
                foreach (string name in assembly.GetManifestResourceNames())
                {
                    if (!name.EndsWith("VanillaIndex.txt", System.StringComparison.OrdinalIgnoreCase)) continue;
                    using (var stream = assembly.GetManifestResourceStream(name))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        foreach (var vanillaRoomFacts in ReadFacts(reader.ReadToEnd())) s_ShippedFacts[vanillaRoomFacts.Id] = vanillaRoomFacts;
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[UNINSTALL] The index shipped with the mod could not be read", exception);
            }
            return s_ShippedFacts;
        }

        // Every door of this building's scene at the building's spot, active or not: a random layout the save
        // did not pick still has its door there, under another RandomSpawnObject candidate.
        private const float DOOR_SPOT_RADIUS = 15f;

        private static void CaptureDoorFacts(SeamlessInteriorInstance instance, VanillaRoomFacts vanillaRoomFacts)
        {
            Il2CppSystem.Collections.Generic.List<LoadScene> doors = null;
            try { doors = LoadScene.m_LoadScenesList; } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] LoadScene.m_LoadScenesList failed", exception); }
            if (doors == null) return;

            var mine = new List<LoadScene>();
            LoadScene nearest = null;
            float nearestDistance = 60f;
            for (int index = 0; index < doors.Count; index++)
            {
                LoadScene loadScene = doors[index];
                if (loadScene == null || loadScene.gameObject == null || loadScene.m_SceneToLoad != vanillaRoomFacts.Scene || string.IsNullOrEmpty(loadScene.m_GUID)) continue;
                if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(loadScene.transform)) continue;
                mine.Add(loadScene);
                float distance = Vector3.Distance(loadScene.transform.position, instance.Config.FallbackPosition);
                if (distance < nearestDistance) { nearestDistance = distance; nearest = loadScene; }
            }
            if (nearest == null) return;

            var seen = new HashSet<string>();
            foreach (var loadScene in mine)
            {
                if (Vector3.Distance(loadScene.transform.position, nearest.transform.position) > DOOR_SPOT_RADIUS) continue;
                string pdid, name;
                VariantOf(loadScene.transform, out pdid, out name);
                if (!seen.Add(loadScene.m_GUID + "|" + pdid + "|" + name)) continue;
                vanillaRoomFacts.Doors.Add(new DoorFact
                {
                    Guid = loadScene.m_GUID, Instanced = loadScene.m_SceneCanBeInstanced, VariantPdid = pdid, VariantName = name,
                    Position = loadScene.transform.position, HasPosition = true
                });
            }
        }

        // The RandomSpawnObject candidate a door sits under, if any.
        private static Dictionary<int, KeyValuePair<string, string>> s_VariantCandidates;
        private static int s_VariantCandidatesGeneration = -1;

        private static void VariantOf(Transform transform, out string pdid, out string name)
        {
            pdid = null; name = null;
            if (s_VariantCandidates == null || s_VariantCandidatesGeneration != Spawning.s_SceneGeneration)
            {
                s_VariantCandidates = new Dictionary<int, KeyValuePair<string, string>>();
                s_VariantCandidatesGeneration = Spawning.s_SceneGeneration;
                foreach (var randomSpawnObject in Object.FindObjectsOfType<RandomSpawnObject>(true))
                {
                    if (randomSpawnObject == null || randomSpawnObject.m_ObjectList == null || ModServices.InteriorRegistry.IsUnderAnyMasterInterior(randomSpawnObject.transform)) continue;
                    string sceneGuid = SceneGuidOf(randomSpawnObject.GetComponent<ObjectGuid>());
                    if (sceneGuid == null) continue;
                    foreach (var gameObject in randomSpawnObject.m_ObjectList)
                        if (gameObject != null) s_VariantCandidates[gameObject.GetInstanceID()] = new KeyValuePair<string, string>(sceneGuid, gameObject.name);
                }
            }
            for (; transform != null; transform = transform.parent)
            {
                KeyValuePair<string, string> pair;
                if (s_VariantCandidates.TryGetValue(transform.gameObject.GetInstanceID(), out pair)) { pdid = pair.Key; name = pair.Value; return; }
            }
        }

        // Which candidates the region's own save picked: RandomSpawnObject id -> picked object names.
        public static Dictionary<string, HashSet<string>> ReadVariantChoices(string randomSpawnObjectBlob)
        {
            var result = new Dictionary<string, HashSet<string>>();
            if (string.IsNullOrEmpty(randomSpawnObjectBlob)) return result;
            var list = Utils.DeserializeObject<RandomSpawnObjectSaveList>(randomSpawnObjectBlob);
            if (list == null || list.m_SaveDataList == null) return result;
            foreach (var saveData in list.m_SaveDataList)
            {
                if (saveData == null || string.IsNullOrEmpty(saveData.m_PDID) || string.IsNullOrEmpty(saveData.m_ObjectName)) continue;
                HashSet<string> names;
                if (!result.TryGetValue(saveData.m_PDID, out names)) result[saveData.m_PDID] = names = new HashSet<string>();
                names.Add(saveData.m_ObjectName);
            }
            return result;
        }

        // ─── Helpers ───
        private static void AddId(HashSet<string> set, ObjectGuid objectGuid)
        {
            string sceneGuid = SceneGuidOf(objectGuid);
            if (sceneGuid != null) set.Add(sceneGuid);
        }

        // The scene's own id of an object: on a clone it often lives in PDID, and containers carry "_CLONE".
        private static string SceneGuidOf(ObjectGuid objectGuid)
        {
            if (objectGuid == null) return null;
            string sceneGuid = null;
            try { sceneGuid = !string.IsNullOrEmpty(ModServices.ModGuidRegistry.ModGuid(objectGuid)) ? ModServices.ModGuidRegistry.ModGuid(objectGuid) : objectGuid.PDID; } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] ModGuid failed", exception); }
            if (!string.IsNullOrEmpty(sceneGuid) && sceneGuid.EndsWith("_CLONE")) sceneGuid = sceneGuid.Substring(0, sceneGuid.Length - "_CLONE".Length);
            return string.IsNullOrEmpty(sceneGuid) ? null : sceneGuid;
        }

        // GetComponentInParent skips inactive objects, and the clone is inactive in Run.
        private static Il2CppTLD.Placement.Placeable PlaceableAbove(Transform transform, Transform stop)
        {
            for (; transform != null && transform != stop; transform = transform.parent)
            {
                var placeable = transform.GetComponent<Il2CppTLD.Placement.Placeable>();
                if (placeable != null) return placeable;
            }
            return null;
        }

        private static WoodStove StoveAbove(Transform transform)
        {
            for (; transform != null; transform = transform.parent)
            {
                var woodStove = transform.GetComponent<WoodStove>();
                if (woodStove != null) return woodStove;
            }
            return null;
        }

        // Text form, one record per line, fields split by '|': B building, M matrix, Q rotation, X bounds, I picker id, C container, P placeable, F fire, D door.
        private static string WriteFacts(VanillaRoomFacts vanillaRoomFacts)
        {
            var builder = new StringBuilder();
            builder.Append("B|").Append(vanillaRoomFacts.Id).Append('|').Append(vanillaRoomFacts.Scene).Append('|').Append(vanillaRoomFacts.Region).Append('|').Append(vanillaRoomFacts.Key).Append('\n');
            builder.Append("M");
            for (int index = 0; index < 16; index++) builder.Append(index == 0 ? "|" : " ").Append(FormatFloatText(vanillaRoomFacts.WorldToLocal[index]));
            builder.Append('\n');
            builder.Append("Q|").Append(FormatQuaternionText(vanillaRoomFacts.InverseRotation)).Append('\n');
            builder.Append("X|").Append(FormatVectorText(vanillaRoomFacts.BoundsMinimum)).Append('|').Append(FormatVectorText(vanillaRoomFacts.BoundsMaximum)).Append('\n');
            var ids = new List<string>(vanillaRoomFacts.SceneIds);
            ids.Sort(System.StringComparer.Ordinal);
            foreach (string sceneId in ids) builder.Append("I|").Append(sceneId).Append('\n');
            foreach (var containerFact in vanillaRoomFacts.Containers)
                builder.Append("C|").Append(containerFact.Guid).Append('|').Append(containerFact.Name).Append('|').Append(FormatVectorText(containerFact.Position)).Append('|').Append(FormatQuaternionText(containerFact.Rotation))
                  .Append('|').Append(containerFact.PlaceableGuid ?? "").Append('|').Append(FormatVectorText(containerFact.RelativePosition)).Append('|').Append(FormatQuaternionText(containerFact.RelativeRotation)).Append('\n');
            var guids = new List<string>(vanillaRoomFacts.Placeables.Keys);
            guids.Sort(System.StringComparer.Ordinal);
            foreach (string placeableGuid in guids)
            {
                var placeableFact = vanillaRoomFacts.Placeables[placeableGuid];
                builder.Append("P|").Append(placeableFact.Guid).Append('|').Append(placeableFact.Name ?? "").Append('|').Append(placeableFact.Addressable ?? "").Append('\n');
            }
            foreach (var fire in vanillaRoomFacts.Fires)
                builder.Append("F|").Append(fire.Guid).Append('|').Append(FormatVectorText(fire.StovePosition)).Append('|').Append(FormatVectorText(fire.FirePosition)).Append('|').Append(FormatQuaternionText(fire.FireRotation)).Append('\n');
            foreach (var doorFact in vanillaRoomFacts.Doors)
                builder.Append("D|").Append(doorFact.Guid).Append('|').Append(doorFact.Instanced ? "1" : "0").Append('|').Append(doorFact.VariantPdid ?? "").Append('|').Append(doorFact.VariantName ?? "")
                  .Append('|').Append(doorFact.HasPosition ? FormatVectorText(doorFact.Position) : "").Append('\n');
            return builder.ToString();
        }

        private static List<VanillaRoomFacts> ReadFacts(string text)
        {
            var result = new List<VanillaRoomFacts>();
            VanillaRoomFacts vanillaRoomFacts = null;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (line.Length < 2 || line[1] != '|') continue;
                string[] fields = line.Split('|');
                try
                {
                    switch (line[0])
                    {
                        case 'B':
                            vanillaRoomFacts = new VanillaRoomFacts { Id = fields[1], Scene = fields[2], Region = fields[3], Key = fields[4] };
                            result.Add(vanillaRoomFacts);
                            break;
                        case 'M':
                            {
                                string[] numbers = fields[1].Split(' ');
                                var matrix = new Matrix4x4();
                                for (int innerIndex = 0; innerIndex < 16; innerIndex++) matrix[innerIndex] = ParseFloat(numbers[innerIndex]);
                                vanillaRoomFacts.WorldToLocal = matrix;
                                vanillaRoomFacts.HasTransform = true;
                                break;
                            }
                        case 'Q': vanillaRoomFacts.InverseRotation = ParseQuaternion(fields[1]); break;
                        case 'X': vanillaRoomFacts.BoundsMinimum = ParseVector(fields[1]); vanillaRoomFacts.BoundsMaximum = ParseVector(fields[2]); break;
                        case 'I': vanillaRoomFacts.SceneIds.Add(fields[1]); break;
                        case 'C':
                            vanillaRoomFacts.Containers.Add(new ContainerFact
                            {
                                Guid = fields[1], Name = fields[2], Position = ParseVector(fields[3]), Rotation = ParseQuaternion(fields[4]),
                                PlaceableGuid = fields[5].Length > 0 ? fields[5] : null, RelativePosition = ParseVector(fields[6]), RelativeRotation = ParseQuaternion(fields[7])
                            });
                            break;
                        case 'P': vanillaRoomFacts.Placeables[fields[1]] = new PlaceableFact { Guid = fields[1], Name = fields[2], Addressable = fields[3] }; break;
                        case 'F':
                            vanillaRoomFacts.Fires.Add(new FireFact { Guid = fields[1], StovePosition = ParseVector(fields[2]), FirePosition = ParseVector(fields[3]), FireRotation = ParseQuaternion(fields[4]) });
                            break;
                        case 'D':
                            {
                                var door = new DoorFact
                                {
                                    Guid = fields[1], Instanced = fields[2] == "1",
                                    VariantPdid = fields[3].Length > 0 ? fields[3] : null, VariantName = fields[4].Length > 0 ? fields[4] : null
                                };
                                if (fields.Length > 5 && fields[5].Length > 0) { door.Position = ParseVector(fields[5]); door.HasPosition = true; }
                                vanillaRoomFacts.Doors.Add(door);
                                break;
                            }
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] ReadFacts failed", exception); /* a damaged line is skipped, the rest of the building still reads */ }
            }
            return result;
        }

        private static string FormatFloatText(float inputValue) { return inputValue.ToString("R", CultureInfo.InvariantCulture); }
        private static string FormatVectorText(Vector3 vector) { return FormatFloatText(vector.x) + " " + FormatFloatText(vector.y) + " " + FormatFloatText(vector.z); }
        private static string FormatQuaternionText(Quaternion rotation) { return FormatFloatText(rotation.x) + " " + FormatFloatText(rotation.y) + " " + FormatFloatText(rotation.z) + " " + FormatFloatText(rotation.w); }
        private static float ParseFloat(string text) { return float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture); }

        private static Vector3 ParseVector(string text)
        {
            string[] numbers = text.Split(' ');
            return new Vector3(ParseFloat(numbers[0]), ParseFloat(numbers[1]), ParseFloat(numbers[2]));
        }

        private static Quaternion ParseQuaternion(string text)
        {
            string[] numbers = text.Split(' ');
            return new Quaternion(ParseFloat(numbers[0]), ParseFloat(numbers[1]), ParseFloat(numbers[2]), ParseFloat(numbers[3]));
        }
    }
}
