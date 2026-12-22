// ACadSharp 3.8.67 regression (DomCR/ACadSharp#1447, fixed on master after the
// 3.8.67 release): for a DXF without subclass markers (R12 exports, files
// without $ACADVER) the reader looks a group code up only in the entity's own
// subclass map. Codes declared on a parent subclass map are dropped, so an
// ARC keeps radius and angles but comes back with its center (AcDbCircle) at
// (0,0). While reading, the parent maps are folded into the derived map; the
// map cache is cleared afterwards so the merge never outlives the read.

using System.Reflection;
using ACadSharp;
using ACadSharp.Attributes;
using ACadSharp.Entities;

namespace BkCad.Io;

internal static class AcadSharpLegacyMaps
{
    // DXF maps live in a process-wide static cache shared by reader and
    // writer, so ACadSharp file I/O in BkCad.Io runs one at a time.
    internal static readonly object Gate = new();

    private static readonly MethodInfo CreateMap = typeof(DxfMap).GetMethod("Create", Type.EmptyTypes)!;

    internal static void Patch()
    {
        DxfMap.ClearCache();
        foreach (var type in typeof(Entity).Assembly.GetTypes())
        {
            if (type.IsAbstract || !type.IsPublic || !typeof(Entity).IsAssignableFrom(type)) continue;
            if (type.GetCustomAttribute<DxfSubClassAttribute>() is not { ClassName: { } ownName }) continue;
            var map = (DxfMap)CreateMap.MakeGenericMethod(type).Invoke(null, null)!;
            if (!map.SubClasses.TryGetValue(ownName, out var own)) continue;
            // Reverse insertion order: nearest parent subclass first, common
            // AcDbEntity codes already read by the common entity path.
            var keys = map.SubClasses.Keys.Reverse().ToList();
            foreach (var key in keys)
            {
                if (key == ownName || key == "AcDbEntity") continue;
                foreach (var kv in map.SubClasses[key].DxfProperties)
                    own.DxfProperties.TryAdd(kv.Key, kv.Value);
            }
        }
    }

    internal static void Restore() => DxfMap.ClearCache();
}
