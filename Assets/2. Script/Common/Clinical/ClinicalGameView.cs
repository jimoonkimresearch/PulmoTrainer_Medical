#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // The public fixed-resolution API saves custom resolutions. Instead, select
    // an aspect preset in the main Game view only for this clinical Play session.
    internal static class ClinicalGameView
    {
        private static Selection selection;
        private static bool landscape;

        internal static void SetLandscape(bool value)
        {
            landscape = value;
            // Let the current UI click/scene load finish before resizing its render target.
            EditorApplication.delayCall -= Apply;
            EditorApplication.delayCall += Apply;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= Reset;
            AssemblyReloadEvents.beforeAssemblyReload += Reset;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) Reset();
        }

        private static void Reset()
        {
            EditorApplication.delayCall -= Apply;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= Reset;
            Restore();
        }

        private static void Restore()
        {
            var saved = selection;
            selection = null;
            try { saved?.Restore(); }
            catch (Exception ex) { Debug.LogWarning("[PulmoTrainer] Game View 복원 실패: " + ex.GetBaseException().Message); }
        }

        private static void Apply()
        {
            try
            {
                var editor = typeof(EditorWindow).Assembly;
                var main = editor.GetType("UnityEditor.PlayModeView", true)
                    .GetMethod("GetMainPlayModeView", BindingFlags.Static | BindingFlags.NonPublic);
                var view = main.Invoke(null, null) as EditorWindow;
                // Don't open another window or take over a Device Simulator.
                if (view == null || view.GetType().FullName != "UnityEditor.GameView") return;

                var sizes = editor.GetType("UnityEditor.GameViewSizes", true);
                var instance = sizes.GetProperty("instance", BindingFlags.Static | BindingFlags.Public |
                    BindingFlags.FlattenHierarchy).GetValue(null);
                var group = sizes.GetProperty("currentGroup").GetValue(instance);
                if (selection != null && !selection.Matches(view, group)) Restore();
                selection ??= new Selection(view, group);
                selection.Select(landscape ? 16 : 9, landscape ? 9 : 16);
            }
            catch (Exception ex)
            {
                Restore();
                Debug.LogWarning("[PulmoTrainer] Game View를 수동으로 " + (landscape ? "16:9" : "9:16") +
                    "로 설정해 주세요. " + ex.GetBaseException().Message);
            }
        }

        // Isolate the Unity 6000.3 internal Game View API here. No per-frame polling.
        private sealed class Selection
        {
            private readonly EditorWindow view;
            private readonly object group, original;
            private readonly MethodInfo getCount, getSize, select;
            private readonly PropertyInfo lowResolution;
            private readonly List<object> temporary = new List<object>();

            internal Selection(EditorWindow view, object group)
            {
                this.view = view;
                this.group = group;
                getCount = group.GetType().GetMethod("GetTotalCount");
                getSize = group.GetType().GetMethod("GetGameViewSize");
                select = view.GetType().GetMethod("SizeSelectionCallback");
                original = At((int)view.GetType().GetProperty("selectedSizeIndex").GetValue(view));
                // On high-DPI monitors, render aspect presets at native pixel density.
                var type = view.GetType();
                var setting = type.GetProperty("lowResolutionForAspectRatios");
                if (type.GetProperty("forceLowResolutionAspectRatios")?.GetValue(view) is false &&
                    setting?.CanWrite == true && setting.GetValue(view) is true)
                    lowResolution = setting;
            }

            internal bool Matches(EditorWindow window, object sizes) => view == window && group == sizes;
            private int Count => (int)getCount.Invoke(group, null);
            private object At(int i) => getSize.Invoke(group, new object[] { i });

            private void Choose(int index)
            {
                // The dropdown callback also refits zoom and the render target.
                select.Invoke(view, new object[] { index, null });
                view.Repaint();
            }

            internal void Select(int width, int height)
            {
                lowResolution?.SetValue(view, false);
                var type = original.GetType();
                var kind = type.GetProperty("sizeType");
                object aspect = Enum.Parse(kind.PropertyType, "AspectRatio");
                var w = type.GetProperty("width");
                var h = type.GetProperty("height");
                int count = Count;
                for (int i = 0; i < count; i++)
                {
                    object size = At(i);
                    if (aspect.Equals(kind.GetValue(size)) && (int)w.GetValue(size) == width &&
                        (int)h.GetValue(size) == height)
                    {
                        Choose(i);
                        return;
                    }
                }

                // Standalone lacks a built-in portrait aspect. Never overwrite a user preset.
                object added = Activator.CreateInstance(type, aspect, width, height, "PulmoTrainer");
                group.GetType().GetMethod("AddCustomSize").Invoke(group, new[] { added });
                temporary.Add(added);
                Choose(count);
            }

            internal void Restore()
            {
                // Presets can be reordered during Play; identity is safer than a remembered index.
                int count = Count;
                if (view != null)
                {
                    lowResolution?.SetValue(view, true);
                    for (int i = 0; i < count; i++)
                        if (ReferenceEquals(At(i), original)) { Choose(i); break; }
                }
                if (temporary.Count == 0) return;
                var remove = group.GetType().GetMethod("RemoveCustomSize");
                for (int i = count - 1; i >= 0; i--)
                {
                    object size = At(i);
                    if (temporary.Exists(item => ReferenceEquals(item, size)))
                        remove.Invoke(group, new object[] { i });
                }
            }
        }
    }
}
#endif
