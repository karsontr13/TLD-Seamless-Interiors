using MelonLoader;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SeamlessInteriors
{
    // Registers the settings page when ModSettings is installed.
    internal static class ModSettingsRegistration
    {
        // The in-game settings page (ModSettings): MelonPreferences stays the only store, only player-facing options are shown, and the library is optional.

        public static bool IsModSettingsLoaded()
        {
            foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetName().Name == "ModSettings") return true;
            return false;
        }

        internal static void TryRegisterSettingsPage()
        {
            if (!IsModSettingsLoaded())
            {
                ModLogger.Info("[SETTINGS] ModSettings is not installed; the settings stay in MelonPreferences.cfg.");
                return;
            }
            try { RegisterSettingsPage(); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SETTINGS] The settings page could not be added", exception);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RegisterSettingsPage()
        {
            var page = new SettingsPage();
            page.CopyFromPreferences();
            page.AddToModSettings("Seamless Interiors");
            s_SettingsPage = page;
            ModLogger.Info("[SETTINGS] Settings page added (Options > Mod Settings).");
        }

        private static object s_SettingsPage;

        // Called where an entry may have changed behind the page (F7, F8, a scene load), so the page
        // shows the live value the next time it opens. Cheap: a handful of field copies.
        internal static void RefreshSettingsPage()
        {
            if (s_SettingsPage == null) return;
            try { RefreshSettingsPageNow(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SETTINGS] RefreshSettingsPageNow failed", exception); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshSettingsPageNow()
        {
            ((SettingsPage)s_SettingsPage).CopyFromPreferences();
        }
    }
}
