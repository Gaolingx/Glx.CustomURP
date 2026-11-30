using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// Adds SsrRayTracingGeometry to the selected MeshRenderers and hands out scene-unique 24-bit
// instance IDs. The RT scene only collects explicitly registered renderers, and a duplicated ID
// makes Collect drop the whole scene, so the ID pass keeps existing IDs and only replaces
// unset or colliding ones.
public static class RayTracingGeometryRegistration
{
    const string MenuPath = "Tools/Rendering/Register Ray Tracing Geometry";
    const int MaxInstanceId = 0xFFFFFF;

    [MenuItem(MenuPath, priority = 1)]
    static void RegisterSelection()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[RayTracingRegistration] Exit Play Mode before registering geometry.");
            return;
        }

        var targets = CollectRenderers(Selection.transforms, out int skipped);
        if (targets.Count == 0)
        {
            Debug.LogWarning("[RayTracingRegistration] Select at least one scene MeshRenderer first.");
            return;
        }

        Undo.SetCurrentGroupName("Register Ray Tracing Geometry");
        int undoGroup = Undo.GetCurrentGroup();

        var targetObjects = new HashSet<GameObject>();
        foreach (var renderer in targets) targetObjects.Add(renderer.gameObject);

        // IDs used outside the selection stay reserved; components inside it are revalidated so
        // an unset (0) or duplicated ID gets a fresh one.
        var reserved = new HashSet<int>();
        foreach (var geometry in Object.FindObjectsOfType<SsrRayTracingGeometry>(true))
        {
            if (geometry == null || targetObjects.Contains(geometry.gameObject)) continue;
            if (geometry.instanceId != 0) reserved.Add(geometry.instanceId);
        }

        var scenes = new HashSet<Scene>();
        var components = new List<SsrRayTracingGeometry>(targets.Count);
        int added = 0;
        foreach (var renderer in targets)
        {
            var gameObject = renderer.gameObject;
            var geometry = gameObject.GetComponent<SsrRayTracingGeometry>();
            if (geometry == null)
            {
                geometry = Undo.AddComponent<SsrRayTracingGeometry>(gameObject);
                ++added;
            }
            components.Add(geometry);
            scenes.Add(gameObject.scene);
        }

        int next = 1, assigned = 0;
        foreach (var geometry in components)
        {
            int id = geometry.instanceId;
            if (id != 0 && reserved.Add(id)) continue;
            id = TakeFreeId(ref next, reserved);
            if (id == 0)
            {
                Debug.LogError("[RayTracingRegistration] All 24-bit instance IDs are in use.");
                break;
            }
            Undo.RecordObject(geometry, "Assign Ray Tracing Instance ID");
            geometry.instanceId = id;
            EditorUtility.SetDirty(geometry);
            ++assigned;
        }

        foreach (var scene in scenes)
        {
            if (scene.IsValid()) EditorSceneManager.MarkSceneDirty(scene);
        }

        Undo.CollapseUndoOperations(undoGroup);
        Debug.Log($"[RayTracingRegistration] {components.Count} renderer(s): {added} component(s) added, " +
                  $"{assigned} instance ID(s) assigned, {skipped} skipped (no mesh).");
    }

    [MenuItem(MenuPath, true)]
    static bool ValidateRegisterSelection()
    {
        return !EditorApplication.isPlayingOrWillChangePlaymode && Selection.transforms.Length > 0;
    }

    // Includes inactive children because prefab roots commonly keep their renderers nested.
    static List<MeshRenderer> CollectRenderers(Transform[] roots, out int skipped)
    {
        var renderers = new List<MeshRenderer>();
        var seen = new HashSet<int>();
        skipped = 0;
        foreach (var root in roots)
        {
            if (root == null) continue;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer == null || EditorUtility.IsPersistent(renderer.gameObject)) continue;
                if (!renderer.gameObject.scene.IsValid()) continue;
                if (!seen.Add(renderer.GetInstanceID())) continue;
                if (!renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                {
                    ++skipped;
                    continue;
                }
                renderers.Add(renderer);
            }
        }
        return renderers;
    }

    static int TakeFreeId(ref int next, HashSet<int> reserved)
    {
        if (next < 1) next = 1;
        while (next <= MaxInstanceId && reserved.Contains(next)) ++next;
        if (next > MaxInstanceId) return 0;
        reserved.Add(next);
        return next++;
    }
}
