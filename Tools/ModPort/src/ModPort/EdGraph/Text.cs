using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort.EdGraph;

/// <summary>
/// An FText as written by FText::SerializeText (Text.cpp, UE 4.26). Only the history types that appear in Blueprint
/// pins are modelled; anything else raises <see cref="FormatException"/>.
/// </summary>
public abstract record Text(uint Flags)
{
    public static Text Read(AssetBinaryReader r, Versions v)
    {
        var flags = r.ReadUInt32();
        var history = r.ReadSByte();
        return history switch
        {
            -1 => new None(flags, v.CultureInvariantText, v.CultureInvariantText && r.ReadBooleanInt() ? r.ReadFString() : null),
            0 => new Base(flags, r.ReadFString(), r.ReadFString(), r.ReadFString()),
            1 or 3 => new NamedFormat(
                flags,
                history,
                Read(r, v),
                [.. Enumerable.Range(0, r.ReadInt32()).Select(_ => new NamedArgument(r.ReadFString(), Argument.Read(r, v, history == 1 || v.TextArgumentIsVariant)))]),
            2 => new OrderedFormat(flags, Read(r, v), [.. Enumerable.Range(0, r.ReadInt32()).Select(_ => Argument.Read(r, v, true))]),
            11 => new StringTable(flags, r.ReadFName(), r.ReadFString()),
            _ => throw new FormatException($"unsupported text history {history} at {r.BaseStream.Position - 1}"),
        };
    }

    public void Write(AssetBinaryWriter w, Versions v)
    {
        w.Write(Flags);
        WriteBody(w, v);
    }

    protected abstract void WriteBody(AssetBinaryWriter w, Versions v);

    /// <summary>Re-bind any FNames to <paramref name="asset"/>'s name map.</summary>
    public abstract Text Rebind(UAsset asset);

    /// <summary>No history. <paramref name="HasFlag"/>: the culture-invariant flag exists in this layout.</summary>
    public sealed record None(uint Flags, bool HasFlag, FString? Invariant) : Text(Flags)
    {
        protected override void WriteBody(AssetBinaryWriter w, Versions v)
        {
            w.Write((sbyte)-1);
            if (v.CultureInvariantText)
            {
                w.WriteBooleanInt(Invariant is not null);
                if (Invariant is not null)
                {
                    w.Write(Invariant);
                }
            }
        }

        public override Text Rebind(UAsset asset) => this;

        public override string ToString() => Invariant?.Value ?? "";
    }

    public sealed record Base(uint Flags, FString? Namespace, FString? Key, FString? Source) : Text(Flags)
    {
        protected override void WriteBody(AssetBinaryWriter w, Versions v)
        {
            w.Write((sbyte)0);
            w.Write(Namespace);
            w.Write(Key);
            w.Write(Source);
        }

        public override Text Rebind(UAsset asset) => this;

        public override string ToString() => Source?.Value ?? "";
    }

    public sealed record NamedArgument(FString? Name, Argument Value);

    /// <summary>History 1 (NamedFormat) and 3 (ArgumentDataFormat) share a layout.</summary>
    public sealed record NamedFormat(uint Flags, sbyte History, Text Format, IReadOnlyList<NamedArgument> Arguments) : Text(Flags)
    {
        protected override void WriteBody(AssetBinaryWriter w, Versions v)
        {
            w.Write(History);
            Format.Write(w, v);
            w.Write(Arguments.Count);
            foreach (var a in Arguments)
            {
                w.Write(a.Name);
                a.Value.Write(w, v);
            }
        }

        public override Text Rebind(UAsset asset) => this with
        {
            Format = Format.Rebind(asset),
            Arguments = [.. Arguments.Select(a => a with { Value = a.Value.Rebind(asset) })],
        };

        public override string ToString() => $"FORMAT({Format}, {{{string.Join(", ", Arguments.Select(a => $"{a.Name}: {a.Value}"))}}})";

        public bool Equals(NamedFormat? other) =>
            other is not null && Flags == other.Flags && History == other.History && Format.Equals(other.Format)
            && Arguments.SequenceEqual(other.Arguments);

        public override int GetHashCode() => HashCode.Combine(Flags, History, Format, Arguments.Count);
    }

    public sealed record OrderedFormat(uint Flags, Text Format, IReadOnlyList<Argument> Arguments) : Text(Flags)
    {
        protected override void WriteBody(AssetBinaryWriter w, Versions v)
        {
            w.Write((sbyte)2);
            Format.Write(w, v);
            w.Write(Arguments.Count);
            foreach (var a in Arguments)
            {
                a.Write(w, v);
            }
        }

        public override Text Rebind(UAsset asset) => this with
        {
            Format = Format.Rebind(asset),
            Arguments = [.. Arguments.Select(a => a.Rebind(asset))],
        };

        public override string ToString() => $"FORMAT({Format}, [{string.Join(", ", Arguments)}])";

        public bool Equals(OrderedFormat? other) =>
            other is not null && Flags == other.Flags && Format.Equals(other.Format) && Arguments.SequenceEqual(other.Arguments);

        public override int GetHashCode() => HashCode.Combine(Flags, Format, Arguments.Count);
    }

    public sealed record StringTable(uint Flags, FName Table, FString? Key) : Text(Flags)
    {
        protected override void WriteBody(AssetBinaryWriter w, Versions v)
        {
            w.Write((sbyte)11);
            w.Write(Table);
            w.Write(Key);
        }

        public override Text Rebind(UAsset asset) => this with { Table = Names.Rebind(Table, asset) };

        public override string ToString() => $"LOCTABLE({Table},{Key})";

        public bool Equals(StringTable? other) =>
            other is not null && Flags == other.Flags && Names.Same(Table, other.Table) && Equals(Key, other.Key);

        public override int GetHashCode() => HashCode.Combine(Flags, Table.ToString(), Key);
    }

    /// <summary>
    /// FFormatArgumentValue / FFormatArgumentData: a type tag and its payload. Before
    /// FEditorObjectVersion::TextFormatArgumentDataIsVariant, argument data had no tag and was always text.
    /// </summary>
    public sealed record Argument(sbyte Kind, object Value, bool Tagged = true)
    {
        public static Argument Read(AssetBinaryReader r, Versions v, bool tagged)
        {
            var kind = tagged ? r.ReadSByte() : (sbyte)4;
            return new Argument(
                kind,
                kind switch
                {
                    0 => r.ReadInt64(),
                    1 => r.ReadUInt64(),
                    2 => r.ReadSingle(),
                    3 => r.ReadDouble(),
                    4 => Text.Read(r, v),
                    5 => r.ReadByte(),
                    _ => throw new FormatException($"bad format argument type {kind}"),
                },
                tagged);
        }

        public void Write(AssetBinaryWriter w, Versions v)
        {
            if (Tagged)
            {
                w.Write(Kind);
            }
            switch (Value)
            {
                case long x:
                    w.Write(x);
                    break;
                case ulong x:
                    w.Write(x);
                    break;
                case float x:
                    w.Write(x);
                    break;
                case double x:
                    w.Write(x);
                    break;
                case Text t:
                    t.Write(w, v);
                    break;
                case byte x:
                    w.Write(x);
                    break;
                default:
                    throw new InvalidOperationException($"bad format argument value {Value.GetType()}");
            }
        }

        public Argument Rebind(UAsset asset) => Value is Text t ? this with { Value = t.Rebind(asset) } : this;

        public override string ToString() => Value.ToString() ?? "";
    }
}
