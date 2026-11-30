using System;
using System.Collections.Generic;
using System.Linq;

namespace WinPieGestures;

/// <summary>
/// 轮盘层树形分组与展示顺序辅助器（Issue #261）。
/// <para>
/// 层级嵌套仅用于管理归类（存储在可选字段 <see cref="WheelLayer.ParentLayerId"/> 中），
/// 不改变 <see cref="WheelProfile.Layers"/> 物理索引顺序与既有路由/下标引用语义。
/// </para>
/// </summary>
internal static class LayerHierarchyHelper
{
    internal sealed record LayerDisplayNode(WheelLayer Layer, int Index, int Depth, bool HasChildren, bool IsCollapsed);

    internal static WheelLayer? FindById(WheelProfile? profile, string? layerId)
    {
        if (profile?.Layers == null || string.IsNullOrWhiteSpace(layerId)) return null;
        foreach (var layer in profile.Layers)
        {
            if (layer != null && string.Equals(layer.LayerId, layerId, StringComparison.OrdinalIgnoreCase))
            {
                return layer;
            }
        }
        return null;
    }

    internal static bool CanSetParent(WheelProfile? profile, WheelLayer? child, WheelLayer? parent)
    {
        if (profile?.Layers == null || child == null || !profile.Layers.Contains(child)) return false;
        if (parent == null) return true;
        if (ReferenceEquals(child, parent) || !profile.Layers.Contains(parent)) return false;

        var visited = new HashSet<WheelLayer>(ReferenceEqualityComparer.Instance) { child };
        WheelLayer? cursor = parent;
        while (cursor != null)
        {
            if (!visited.Add(cursor)) return false;
            cursor = FindById(profile, cursor.ParentLayerId);
        }
        return true;
    }

    internal static bool TrySetParent(WheelProfile? profile, WheelLayer? child, WheelLayer? parent)
    {
        if (!CanSetParent(profile, child, parent) || child == null) return false;
        if (parent == null)
        {
            if (child.ParentLayerId == null) return false;
            child.ParentLayerId = null;
            return true;
        }

        string parentId = parent.EnsureLayerId();
        if (string.Equals(child.ParentLayerId, parentId, StringComparison.OrdinalIgnoreCase)) return false;
        child.ParentLayerId = parentId;
        return true;
    }

    internal static void PromoteChildrenOnDelete(WheelProfile? profile, WheelLayer? deleting)
    {
        if (profile?.Layers == null || deleting == null || string.IsNullOrWhiteSpace(deleting.LayerId)) return;
        string? fallbackParentId = string.Equals(deleting.ParentLayerId, deleting.LayerId, StringComparison.OrdinalIgnoreCase)
            ? null
            : deleting.ParentLayerId;
        foreach (var layer in profile.Layers)
        {
            if (layer == null || ReferenceEquals(layer, deleting)) continue;
            if (string.Equals(layer.ParentLayerId, deleting.LayerId, StringComparison.OrdinalIgnoreCase))
            {
                layer.ParentLayerId = fallbackParentId;
            }
        }
    }

    internal static void RemapClonedParentIds(WheelProfile source, WheelProfile clone, IReadOnlyDictionary<string, string> idMap)
    {
        if (source?.Layers == null || clone?.Layers == null || idMap.Count == 0) return;
        foreach (var layer in clone.Layers)
        {
            if (layer != null && layer.ParentLayerId is { Length: > 0 } oldPid && idMap.TryGetValue(oldPid, out var newPid))
            {
                layer.ParentLayerId = newPid;
            }
        }
    }

    internal static IReadOnlyList<string> CollectAncestorIds(WheelProfile? profile, WheelLayer? layer)
    {
        var result = new List<string>();
        if (profile?.Layers == null || layer == null) return result;
        var visited = new HashSet<WheelLayer>(ReferenceEqualityComparer.Instance) { layer };
        WheelLayer? cursor = FindById(profile, layer.ParentLayerId);
        while (cursor != null && visited.Add(cursor))
        {
            if (!string.IsNullOrWhiteSpace(cursor.LayerId))
            {
                result.Add(cursor.LayerId);
            }
            cursor = FindById(profile, cursor.ParentLayerId);
        }
        return result;
    }

    internal static List<LayerDisplayNode> BuildDisplayOrder(WheelProfile? profile, IReadOnlySet<string>? collapsedLayerIds = null)
    {
        var result = new List<LayerDisplayNode>();
        if (profile?.Layers is not { Count: > 0 } layers) return result;

        var idLookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < layers.Count; i++)
        {
            var id = layers[i]?.LayerId;
            if (!string.IsNullOrWhiteSpace(id))
            {
                idLookup.TryAdd(id, i);
            }
        }

        // Resolve direct parent index per layer, breaking missing/self/cyclic links to root (-1)
        // so every layer always remains reachable in the UI.
        var parentOf = new int[layers.Count];
        for (int i = 0; i < layers.Count; i++)
        {
            var pid = layers[i]?.ParentLayerId;
            parentOf[i] = (!string.IsNullOrWhiteSpace(pid) && idLookup.TryGetValue(pid, out int pIdx) && pIdx != i) ? pIdx : -1;
        }

        for (int i = 0; i < layers.Count; i++)
        {
            if (parentOf[i] < 0) continue;
            var seen = new HashSet<int> { i };
            int cur = parentOf[i];
            while (cur >= 0)
            {
                if (!seen.Add(cur))
                {
                    parentOf[i] = -1;
                    break;
                }
                cur = parentOf[cur];
            }
        }

        var childrenMap = new List<int>[layers.Count];
        for (int i = 0; i < layers.Count; i++) childrenMap[i] = new List<int>();
        var roots = new List<int>();
        for (int i = 0; i < layers.Count; i++)
        {
            if (parentOf[i] >= 0) childrenMap[parentOf[i]].Add(i);
            else roots.Add(i);
        }

        var visited = new bool[layers.Count];
        void Visit(int index, int depth)
        {
            if (visited[index]) return;
            visited[index] = true;
            var layer = layers[index];
            var children = childrenMap[index];
            bool hasChildren = children.Count > 0;
            bool isCollapsed = hasChildren && !string.IsNullOrWhiteSpace(layer.LayerId) &&
                               collapsedLayerIds?.Contains(layer.LayerId) == true;
            result.Add(new LayerDisplayNode(layer, index, depth, hasChildren, isCollapsed));
            if (isCollapsed)
            {
                MarkHidden(children);
                return;
            }
            foreach (int childIdx in children)
            {
                Visit(childIdx, depth + 1);
            }
        }

        void MarkHidden(List<int> list)
        {
            foreach (int idx in list)
            {
                if (visited[idx]) continue;
                visited[idx] = true;
                MarkHidden(childrenMap[idx]);
            }
        }

        foreach (int r in roots) Visit(r, 0);
        for (int i = 0; i < layers.Count; i++)
        {
            if (!visited[i]) Visit(i, 0);
        }
        return result;
    }

    internal static int AutoGroupByPortals(WheelProfile? profile, PortalReferenceAnalyzer? graph)
    {
        if (profile?.Layers is not { Count: > 1 } layers || graph == null) return 0;
        int moved = 0;
        for (int i = 1; i < layers.Count; i++)
        {
            var target = layers[i];
            if (target == null || !string.IsNullOrWhiteSpace(target.ParentLayerId)) continue;
            var parentCandidate = graph.FindIncomingReferences(profile, target)
                .Where(r => r.Active && ReferenceEquals(r.Source.Profile, profile) && !ReferenceEquals(r.Source.Layer, target))
                .Select(r => r.Source.Layer)
                .FirstOrDefault(src => CanSetParent(profile, target, src));
            if (parentCandidate != null && TrySetParent(profile, target, parentCandidate))
            {
                moved++;
            }
        }
        return moved;
    }
}
