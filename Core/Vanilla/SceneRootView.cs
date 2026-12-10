using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SeamlessInteriors
{
    internal static class SceneRootView
    {
        // Scene root view: mods walking the loaded scenes find what a vanilla game has loaded, never the interior scenes SI emptied into its clones.

        private static readonly List<object> s_RootViewHooks = new List<object>();
        private static bool s_RootViewFailed;
        private static bool s_ReportedRootView;

        private static int s_VisibleScenesFrame = -1;
        private static string s_VisibleScenesBuilding;
        private static readonly List<Scene> s_VisibleScenes = new List<Scene>();

        private static int s_RootsCacheFrame = -1;
        private static string s_RootsCacheBuilding;
        private static readonly Dictionary<int, GameObject[]> s_RootsCache = new Dictionary<int, GameObject[]>();
        private static readonly GameObject[] s_NoRoots = new GameObject[0];

        private delegate Il2CppReferenceArray<GameObject> RootsOriginal(ref Scene self);
        private delegate void RootsListOriginal(ref Scene self, Il2CppSystem.Collections.Generic.List<GameObject> rootGameObjects);
        private delegate int RootCountOriginal(ref Scene self);

        // All or nothing: a scene count that disagreed with GetSceneAt would be worse than no view.
        internal static void InstallSceneRootView(ConstructorInfo hookCtor)
        {
            try
            {
                const BindingFlags statics = BindingFlags.Public | BindingFlags.Static;
                const BindingFlags instance = BindingFlags.Public | BindingFlags.Instance;

                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, VanillaView.PropertyAccessor(typeof(SceneManager), "sceneCount", BindingFlags.Static, false), typeof(SceneRootView), nameof(SceneCountView)));
                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, typeof(SceneManager).GetMethod("GetSceneAt", statics, null, new[] { typeof(int) }, null), typeof(SceneRootView), nameof(SceneAtView)));
                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, typeof(SceneManager).GetMethod("GetSceneByName", statics, null, new[] { typeof(string) }, null), typeof(SceneRootView), nameof(SceneByNameView)));
                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, typeof(Scene).GetMethod("GetRootGameObjects", instance, null, Type.EmptyTypes, null), typeof(SceneRootView), nameof(RootsView)));
                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, typeof(Scene).GetMethod("GetRootGameObjects", instance, null,
                    new[] { typeof(Il2CppSystem.Collections.Generic.List<GameObject>) }, null), typeof(SceneRootView), nameof(RootsListView)));
                s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, VanillaView.PropertyAccessor(typeof(Scene), "rootCount", BindingFlags.Instance, false), typeof(SceneRootView), nameof(RootCountView)));

                MethodInfo loaded = VanillaView.PropertyAccessor(typeof(SceneManager), "loadedSceneCount", BindingFlags.Static, false);
                if (loaded != null) s_RootViewHooks.Add(VanillaView.HookWith(hookCtor, loaded, typeof(SceneRootView), nameof(LoadedSceneCountView)));

                ModLogger.Info("[SCENE-ROOT-VIEW] Installed: mods see the loaded scenes and their top-level objects as in the vanilla game.");
            }
            catch (Exception exception)
            {
                foreach (object hook in s_RootViewHooks)
                {
                    try { (hook as IDisposable)?.Dispose(); }
                    catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[SCENE-ROOT-VIEW] Releasing a root view hook failed", cleanupException); }
                }
                s_RootViewHooks.Clear();
                s_RootViewFailed = true;
                ModLogger.ErrorOnce($"[SCENE-ROOT-VIEW] Could not be installed: {((exception.InnerException ?? exception).Message)}", exception);
            }
        }

        // ─── SI's own reads, past the view ───

        internal static int RealSceneCount() { return VanillaView.ReadReal(() => SceneManager.sceneCount); }
        internal static Scene RealSceneAt(int index) { return VanillaView.ReadReal(() => SceneManager.GetSceneAt(index)); }
        internal static Scene RealSceneByName(string name) { return VanillaView.ReadReal(() => SceneManager.GetSceneByName(name)); }

        internal static GameObject[] RealRootObjects(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return s_NoRoots;
            Il2CppReferenceArray<GameObject> roots = VanillaView.ReadReal(() => scene.GetRootGameObjects());
            return roots != null ? (GameObject[])roots : s_NoRoots;
        }

        // ─── Hooks ───

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int SceneCountView(Func<int> originalFunction)
        {
            int real = originalFunction();
            return RootViewApplies(nameof(SceneCountView)) ? VisibleScenes().Count : real;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int LoadedSceneCountView(Func<int> originalFunction)
        {
            int real = originalFunction();
            if (!RootViewApplies(nameof(LoadedSceneCountView))) return real;

            int loaded = 0;
            foreach (Scene scene in VisibleScenes())
                if (scene.isLoaded) loaded++;
            return loaded;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Scene SceneAtView(Func<int, Scene> originalFunction, int index)
        {
            if (!RootViewApplies(nameof(SceneAtView))) return originalFunction(index);

            List<Scene> visible = VisibleScenes();
            return index >= 0 && index < visible.Count ? visible[index] : originalFunction(index);
        }

        // The building's interior name finds the region scene, which already reads as that interior.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Scene SceneByNameView(Func<string, Scene> originalFunction, string name)
        {
            Scene real = originalFunction(name);
            if (!RootViewApplies(nameof(SceneByNameView))) return real;

            SeamlessInteriorInstance inside = RootViewInstance();
            if (inside != null && name == inside.Config.InteriorSceneBaseName) return inside.MasterInterior.scene;

            foreach (Scene scene in VisibleScenes())
                if (scene.handle == real.handle) return real;
            return default(Scene);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Il2CppReferenceArray<GameObject> RootsView(RootsOriginal originalFunction, ref Scene self)
        {
            Il2CppReferenceArray<GameObject> real = originalFunction(ref self);
            if (real == null || !RootViewApplies(nameof(RootsView))) return real;

            GameObject[] view = RootsFor(self, real);
            return view != null ? new Il2CppReferenceArray<GameObject>(view) : real;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RootsListView(RootsListOriginal originalFunction, ref Scene self, Il2CppSystem.Collections.Generic.List<GameObject> rootGameObjects)
        {
            originalFunction(ref self, rootGameObjects);
            if (rootGameObjects == null || !RootViewApplies(nameof(RootsListView))) return;

            var real = new GameObject[rootGameObjects.Count];
            for (int index = 0; index < real.Length; index++) real[index] = rootGameObjects[index];

            GameObject[] view = RootsFor(self, real);
            if (view == null) return;

            rootGameObjects.Clear();
            foreach (GameObject root in view) rootGameObjects.Add(root);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RootCountView(RootCountOriginal originalFunction, ref Scene self)
        {
            int real = originalFunction(ref self);
            if (!RootViewApplies(nameof(RootCountView))) return real;

            GameObject[] view = RootsFor(self, RealRootObjects(self));
            return view != null ? view.Length : real;
        }

        // ─── What the mod is shown ───

        // Only another mod's call is answered from the view; a failure switches the view off for the session.
        private static bool RootViewApplies(string hook)
        {
            if (VanillaView.s_BypassSceneView || s_RootViewFailed || SeamlessInteriorsMod.ActiveInteriors.Count == 0) return false;

            try
            {
                long perf = PerfProbe.Begin();
                string caller = ObjectView.ModCaller(hook, true);
                PerfProbe.Scanned(PerfProbe.Scan.ViewCaller, 0, perf);
                if (caller == null) return false;

                if (!s_ReportedRootView)
                {
                    s_ReportedRootView = true;
                    ModLogger.Info($"[SCENE-ROOT-VIEW] {caller} looked through the loaded scenes and was shown {(RootViewBuilding() ?? "bolge")}, as inside it in the vanilla game.");
                }
                return true;
            }
            catch (Exception exception)
            {
                s_RootViewFailed = true;
                ModLogger.ErrorOnce("[SCENE-ROOT-VIEW] Switched off, mods now see the real scenes", exception);
                return false;
            }
        }

        // The building whose interior mods see: the one SI runs mod code for, else the player's while the view is on.
        private static string RootViewBuilding()
        {
            if (PlaceContext.InPlaceTick) return PlaceContext.s_TickPlace.Building;
            return VanillaView.IsSceneViewActive() ? VanillaView.s_EnteredSpaceId : null;
        }

        private static SeamlessInteriorInstance RootViewInstance()
        {
            string id = RootViewBuilding();
            SeamlessInteriorInstance instance;
            if (id == null || !SeamlessInteriorsMod.ActiveInteriors.TryGetValue(id, out instance) || instance == null || instance.MasterInterior == null) return null;
            return instance;
        }

        internal static void InvalidateRootViewCache()
        {
            s_VisibleScenesFrame = -1;
            s_RootsCacheFrame = -1;
        }

        // Inside, the region's sub-scenes are not loaded in the vanilla game either; other scenes stay.
        private static List<Scene> VisibleScenes()
        {
            string building = RootViewBuilding();
            int frame = Time.frameCount;
            if (frame == s_VisibleScenesFrame && building == s_VisibleScenesBuilding) return s_VisibleScenes;

            s_VisibleScenesFrame = frame;
            s_VisibleScenesBuilding = building;
            s_VisibleScenes.Clear();

            SeamlessInteriorInstance inside = RootViewInstance();
            string subScenes = inside != null ? inside.Config.ExteriorSceneName + "_" : null;

            bool previous = VanillaView.s_BypassSceneView;
            VanillaView.s_BypassSceneView = true;
            try
            {
                int count = SceneManager.sceneCount;
                for (int index = 0; index < count; index++)
                {
                    Scene scene = SceneManager.GetSceneAt(index);
                    string name = scene.name;
                    if (name != null && SeamlessInteriorsMod.IsInteriorLoadedAsCloneTemplate(name)) continue;
                    if (subScenes != null && name != null && name.StartsWith(subScenes, StringComparison.Ordinal)) continue;
                    s_VisibleScenes.Add(scene);
                }
            }
            finally
            {
                VanillaView.s_BypassSceneView = previous;
            }
            return s_VisibleScenes;
        }

        // Null when the mod may see the scene's roots as they are. Worked out once a frame per scene.
        private static GameObject[] RootsFor(Scene scene, GameObject[] real)
        {
            string building = RootViewBuilding();
            int frame = Time.frameCount;
            if (frame != s_RootsCacheFrame || building != s_RootsCacheBuilding)
            {
                s_RootsCache.Clear();
                s_RootsCacheFrame = frame;
                s_RootsCacheBuilding = building;
            }

            // A building load adds roots between two questions in one frame: no cache while it runs.
            GameObject[] view;
            if (SceneLoadReplay.s_LoadRootsBefore == null && s_RootsCache.TryGetValue(scene.handle, out view)) return view;

            // Asked before the bypass: with it on, the scene view reads as off and every building as outdoors.
            SeamlessInteriorInstance inside = RootViewInstance();
            long perf = PerfProbe.Begin();
            bool previous = VanillaView.s_BypassSceneView;
            VanillaView.s_BypassSceneView = true;
            try
            {
                view = BuildRootsView(scene, real, inside);
            }
            finally
            {
                VanillaView.s_BypassSceneView = previous;
            }
            PerfProbe.Scanned(PerfProbe.Scan.RootView, real.Length, perf);

            s_RootsCache[scene.handle] = view;
            return view;
        }

        // Inside: the clone's content, the game's SCRIPT_/Skill_ roots and loose roots in the building.
        // Outdoors: everything but the clones. SI's emptied template scenes hold nothing.
        private static GameObject[] BuildRootsView(Scene scene, GameObject[] real, SeamlessInteriorInstance inside)
        {
            string name = scene.name;
            if (name != null && SeamlessInteriorsMod.IsInteriorLoadedAsCloneTemplate(name)) return real.Length == 0 ? null : s_NoRoots;

            ObjectView.RefreshObjectViewRoots(inside);
            var roots = new List<GameObject>(real.Length);

            if (inside == null)
            {
                bool removed = false;
                foreach (GameObject root in real)
                {
                    if (root != null && ObjectView.s_ViewCloneRoots.ContainsKey(root.transform.GetInstanceID())) { removed = true; continue; }
                    roots.Add(root);
                }
                return removed ? roots.ToArray() : null;
            }

            string region = inside.Config.ExteriorSceneName;
            if (name != region)
                return name != null && name.StartsWith(region + "_", StringComparison.Ordinal) ? s_NoRoots : null;

            Transform master = inside.MasterInterior.transform;
            for (int index = 0; index < master.childCount; index++) roots.Add(master.GetChild(index).gameObject);

            foreach (GameObject root in real)
            {
                if (root == null) continue;
                int id = root.transform.GetInstanceID();
                if (ObjectView.s_ViewCloneRoots.ContainsKey(id)) continue;
                if (ObjectView.s_ViewSystemRoots.Contains(id) || inside.IsPositionInVolume(root.transform.position)
                    || SceneLoadReplay.s_LoadRootsBefore != null && !SceneLoadReplay.s_LoadRootsBefore.Contains(root.GetInstanceID())) roots.Add(root);
            }
            return roots.ToArray();
        }
    }
}
