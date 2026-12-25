using System.Text.RegularExpressions;
using ModPort.EdGraph;
using UAssetAPI.ExportTypes;

namespace ModPort;

/// <summary>
/// A Sequence node's outputs (<c>then_0</c>, <c>then_1</c>, ...) run in order, so they merge as an ordered list of
/// what each output runs, not pin by pin. The new base's relative order is kept, and each output the mod added goes
/// where the mod put it relative to its neighbours: a hook the mod placed before a base output stays before it, and
/// a hook the mod appended stays last.
/// </summary>
public static partial class Sequences
{
    public const string NodeClass = "K2Node_ExecutionSequence";

    /// <summary>A Sequence node to rebuild in the new base: its outputs' targets, in merged order.</summary>
    public sealed record Plan(string Key, List<string> Base, List<string> Mod, List<string> Target, List<string> Merged);

    public static bool IsOutput(Pin p) => p.IsOutput && Then().IsMatch(p.Name.Value);

    public static int Number(Pin p) => int.Parse(Then().Match(p.Name.Value).Groups[1].Value);

    /// <summary>
    /// What each output runs, in output order, as <c>node key:pin name</c> (or <c>(unlinked then_N)</c>). Read
    /// before the transplant, while the donor's indices are still its own.
    /// </summary>
    public static List<string> Outputs(Model m, NormalExport node) =>
        Pins(m, node) is { } pins
            ? [.. pins.Where(IsOutput).OrderBy(Number).Select(p => p.Links.FirstOrDefault(l => l is not null) is { } l ? Endpoint(m, l) : $"(unlinked {p.Name})")]
            : [];

    /// <summary>Sequence nodes in all three assets whose outputs the mod changed, with their merged order.</summary>
    public static List<Plan> Of(Model baseline, Model donor, Model target) =>
    [
        .. donor.Objects
            .Where(o => o.Value.GetExportClassType()?.ToString() == NodeClass && baseline.Objects.ContainsKey(o.Key) && target.Objects.ContainsKey(o.Key))
            .Select(o => (o.Key, B: Outputs(baseline, baseline.Objects[o.Key]), M: Outputs(donor, o.Value)))
            .Where(s => !s.B.SequenceEqual(s.M))
            .Select(s =>
            {
                var t = Outputs(target, target.Objects[s.Key]);
                return new Plan(s.Key, s.B, s.M, t, Apply.MergeRefs(s.B, s.M, t));
            }),
    ];

    private static List<Pin>? Pins(Model m, NormalExport node) =>
        node.Extras is { Length: > 0 } ? PinCodec.Read(node.Extras, m.Asset, m.Versions).Pins?.OfType<Pin>().ToList() : null;

    private static string Endpoint(Model m, PinRef r)
    {
        var owner = (NormalExport)r.Owner.ToExport(m.Asset);
        var name = Pins(m, owner)?.FirstOrDefault(p => p.Id == r.Id)?.Name.Value ?? r.Id.ToString();
        return $"{m.Ref(r.Owner)}:{name}";
    }

    [GeneratedRegex(@"^then_(\d+)$")]
    private static partial Regex Then();
}
