using System;
using System.IO;
using System.Reflection;
using MelonLoader;
using MelonLoader.Utils;

namespace SeamlessInteriors
{
    // The item packages carried inside the DLL.
    internal static class EmbeddedItems
    {
        // The item packages carried inside this DLL, written to the Mods folder for ModComponent to load.
        private const string WINDOW_GLASS_PACKAGE_RESOURCE_SUFFIX = "SeamlessInteriorsWindowGlass.modcomponent";
        private const string WINDOW_GLASS_PACKAGE_FILE_NAME = "SeamlessInteriorsWindowGlass.modcomponent";

        // Every mod's early step runs before any mod's main one, so the package is on disk before ModComponent reads the folder.
        internal static void WriteItemPackages(MelonLogger.Instance logger)
        {
            WriteEmbeddedItemPackage(logger, WINDOW_GLASS_PACKAGE_RESOURCE_SUFFIX, WINDOW_GLASS_PACKAGE_FILE_NAME);
        }

        private static void WriteEmbeddedItemPackage(MelonLogger.Instance logger, string resourceSuffix, string fileName)
        {
            try
            {
                byte[] packageBytes = ReadEmbeddedResource(resourceSuffix);
                if (packageBytes == null)
                {
                    logger.Warning($"[ITEM-PACKAGE] '{fileName}' is not inside the DLL; its items will be missing.");
                    return;
                }
                string packagePath = Path.Combine(MelonEnvironment.ModsDirectory, fileName);
                if (File.Exists(packagePath) && SameBytes(File.ReadAllBytes(packagePath), packageBytes)) return;
                File.WriteAllBytes(packagePath, packageBytes);
                logger.Msg($"[ITEM-PACKAGE] Wrote '{fileName}' to the Mods folder.");
            }
            catch (Exception exception)
            {
                logger.Error($"[ITEM-PACKAGE] Could not write '{fileName}' to the Mods folder: {exception.Message}");
            }
        }

        private static byte[] ReadEmbeddedResource(string resourceSuffix)
        {
            Assembly assembly = typeof(SeamlessInteriorsMod).Assembly;
            foreach (string resourceName in assembly.GetManifestResourceNames())
            {
                if (!resourceName.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                using (Stream resourceStream = assembly.GetManifestResourceStream(resourceName))
                using (var memoryStream = new MemoryStream())
                {
                    resourceStream.CopyTo(memoryStream);
                    return memoryStream.ToArray();
                }
            }
            return null;
        }

        private static bool SameBytes(byte[] first, byte[] second)
        {
            if (first.Length != second.Length) return false;
            for (int index = 0; index < first.Length; index++)
                if (first[index] != second[index]) return false;
            return true;
        }
    }
}
