using System.Collections;
using System.Reflection;
using UAssetAPI;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace ModPort;

/// <summary>
/// Visits every <see cref="FPackageIndex"/> and <see cref="FName"/> reachable from an object (an export, a property
/// tree, decoded pins) by reflecting over UAssetAPI's public fields and properties. Each instance is visited once,
/// so the callbacks may rewrite it in place: both types are mutable classes in UAssetAPI.
/// </summary>
public sealed class Walker(Action<FPackageIndex> onIndex, Action<FName> onName)
{
    private static readonly Dictionary<Type, MemberInfo[]> Members = [];

    private readonly HashSet<object> seen = new(ReferenceEqualityComparer.Instance);

    public void Walk(object? o)
    {
        switch (o)
        {
            case null or string or FString or Guid or byte[] or Enum or UAsset or INameMap or Usmap or AncestryInfo:
                return;
            case FPackageIndex i:
                if (seen.Add(i))
                {
                    onIndex(i);
                }
                return;
            case FName n:
                if (seen.Add(n))
                {
                    onName(n);
                }
                return;
            case IDictionary d:
                if (seen.Add(d))
                {
                    foreach (DictionaryEntry e in d)
                    {
                        Walk(e.Key);
                        Walk(e.Value);
                    }
                }
                return;
            case IEnumerable e:
                if (seen.Add(e))
                {
                    foreach (var x in e)
                    {
                        Walk(x);
                    }
                }
                return;
        }
        var t = o.GetType();
        if (t.IsPrimitive || t.Namespace is not { } ns || !(ns.StartsWith("UAssetAPI") || ns.StartsWith("ModPort")))
        {
            return;
        }
        if (!t.IsValueType && !seen.Add(o))
        {
            return;
        }
        foreach (var m in MembersOf(t))
        {
            Walk(((FieldInfo)m).GetValue(o));
        }
    }

    /// <summary>
    /// Public instance fields, plus the backing fields of auto-properties (record members included) declared anywhere
    /// in the type hierarchy. Computed properties are skipped: they derive from fields that are walked anyway.
    /// </summary>
    private static MemberInfo[] MembersOf(Type t)
    {
        lock (Members)
        {
            if (!Members.TryGetValue(t, out var members))
            {
                const BindingFlags declared = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                var hierarchy = new List<Type>();
                for (var b = t; b is not null && b != typeof(object); b = b.BaseType)
                {
                    hierarchy.Add(b);
                }
                members = Members[t] = [
                    .. t.GetFields(BindingFlags.Instance | BindingFlags.Public),
                    .. hierarchy.SelectMany(b => b.GetFields(declared)).Where(f => f.Name.EndsWith(">k__BackingField")),
                ];
            }
            return members;
        }
    }
}
