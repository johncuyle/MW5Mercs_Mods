using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort.EdGraph;

/// <summary>
/// Lossless reader/writer for the pin array UAssetAPI leaves in a graph node's <c>Extras</c>. Mirrors EdGraphPin.cpp
/// (UE 4.26): UEdGraphPin::SerializeAsOwningNode, SerializePin, Serialize and FEdGraphPinType::Serialize.
/// </summary>
public static class PinCodec
{
    public static NodePins Read(byte[] extras, UAsset asset) => Read(extras, asset, Versions.Of(asset));

    public static NodePins Read(byte[] extras, UAsset asset, Versions v)
    {
        if (!v.PinsInNode)
        {
            return new NodePins(null, extras);
        }
        using var r = new AssetBinaryReader(new MemoryStream(extras), asset);
        var pins = Enumerable.Range(0, r.ReadInt32()).Select(_ => ReadOwnedPin(r, v)).ToList();
        var trailing = r.ReadBytes((int)(extras.Length - r.BaseStream.Position));
        return ReadUserPins(trailing, asset, v) is { } user ? new NodePins(pins, [], user) : new NodePins(pins, trailing);
    }

    /// <summary>
    /// K2Node_EditablePinBase::Serialize appends <c>TArray&lt;FUserPinInfo&gt;</c>: per pin its name, type, desired
    /// direction and default value. Null unless the bytes are exactly that (other subclasses append other data).
    /// Checked against the 4.26 corpus: every node with trailing bytes is an EditablePinBase and decodes exactly.
    /// </summary>
    private static List<UserPin>? ReadUserPins(byte[] trailing, UAsset asset, Versions v)
    {
        if (trailing.Length < 4)
        {
            return null;
        }
        try
        {
            using var r = new AssetBinaryReader(new MemoryStream(trailing), asset);
            var count = r.ReadInt32();
            if (count < 0 || count > trailing.Length)
            {
                return null;
            }
            var user = new List<UserPin>(count);
            for (var i = 0; i < count; i++)
            {
                var name = Label.Read(r, v);
                var type = ReadPinType(r, v);
                var direction = r.ReadByte();
                if (direction > 1)
                {
                    return null;
                }
                user.Add(new UserPin(name, type, direction, r.ReadFString()));
            }
            return r.BaseStream.Position == trailing.Length ? user : null;
        }
        catch (Exception ex) when (ex is FormatException or EndOfStreamException or ArgumentException or IOException)
        {
            return null;
        }
    }

    public static byte[] Write(NodePins node, UAsset asset) => Write(node, asset, Versions.Of(asset));

    public static byte[] Write(NodePins node, UAsset asset, Versions v)
    {
        using var ms = new MemoryStream();
        using (var w = new AssetBinaryWriter(ms, asset))
        {
            if (node.Pins is not null)
            {
                if (!v.PinsInNode)
                {
                    throw new InvalidOperationException("asset predates in-node pins");
                }
                w.Write(node.Pins.Count);
                foreach (var p in node.Pins)
                {
                    WriteOwnedPin(w, p, v);
                }
            }
            if (node.User is not null)
            {
                w.Write(node.User.Count);
                foreach (var u in node.User)
                {
                    u.Name.Write(w, v);
                    WritePinType(w, u.Type, v);
                    w.Write(u.Direction);
                    w.Write(u.Default);
                }
            }
            w.Write(node.Trailing);
        }
        return ms.ToArray();
    }

    /// <summary>A natively serialized FEdGraphPinType struct property (UAssetAPI keeps it as raw bytes).</summary>
    public static PinType ReadPinType(byte[] raw, UAsset asset, Versions v)
    {
        using var r = new AssetBinaryReader(new MemoryStream(raw), asset);
        var t = ReadPinType(r, v);
        return r.BaseStream.Position == raw.Length ? t : throw new FormatException($"{raw.Length - r.BaseStream.Position} bytes left after pin type");
    }

    public static byte[] WritePinType(PinType t, UAsset asset, Versions v)
    {
        using var ms = new MemoryStream();
        using (var w = new AssetBinaryWriter(ms, asset))
        {
            WritePinType(w, t, v);
        }
        return ms.ToArray();
    }

    private static bool ReadBool(AssetBinaryReader r)
    {
        var v = r.ReadUInt32();
        return v <= 1 ? v == 1 : throw new FormatException($"bad bool {v} at {r.BaseStream.Position - 4}");
    }

    private static FPackageIndex ReadIndex(AssetBinaryReader r) => new(r.ReadInt32());

    private static void Write(AssetBinaryWriter w, FPackageIndex i) => w.Write(i.Index);

    private static TerminalType ReadTerminal(AssetBinaryReader r, Versions v) => new(
        Label.Read(r, v),
        Label.Read(r, v),
        ReadIndex(r),
        ReadBool(r),
        ReadBool(r),
        v.UObjectWrapper && ReadBool(r));

    private static void WriteTerminal(AssetBinaryWriter w, TerminalType t, Versions v)
    {
        t.Category.Write(w, v);
        t.SubCategory.Write(w, v);
        Write(w, t.SubCategoryObject);
        w.WriteBooleanInt(t.IsConst);
        w.WriteBooleanInt(t.IsWeakPointer);
        if (v.UObjectWrapper)
        {
            w.WriteBooleanInt(t.IsUObjectWrapper);
        }
    }

    /// <summary>EPinContainerType: None, Array, Set, Map.</summary>
    private static (byte Container, TerminalType? Value) ReadContainer(AssetBinaryReader r, Versions v)
    {
        if (v.ContainerType)
        {
            var c = r.ReadByte();
            return (c, c == 3 ? ReadTerminal(r, v) : null);
        }
        TerminalType? value = null;
        bool isMap = false, isSet = false;
        if (v.AdvancedContainers)
        {
            isMap = ReadBool(r);
            value = isMap ? ReadTerminal(r, v) : null;
            isSet = ReadBool(r);
        }
        var isArray = ReadBool(r);
        return ((byte)(isArray ? 1 : isSet ? 2 : isMap ? 3 : 0), value);
    }

    private static void WriteContainer(AssetBinaryWriter w, PinType t, Versions v)
    {
        if (v.ContainerType)
        {
            w.Write(t.Container);
        }
        else if (v.AdvancedContainers)
        {
            w.WriteBooleanInt(t.Container == 3);
        }
        if (t.Container == 3)
        {
            WriteTerminal(w, t.Value ?? throw new InvalidOperationException("map pin without a value type"), v);
        }
        if (!v.ContainerType)
        {
            if (v.AdvancedContainers)
            {
                w.WriteBooleanInt(t.Container == 2);
            }
            w.WriteBooleanInt(t.Container == 1);
        }
    }

    public static PinType ReadPinType(AssetBinaryReader r, Versions v)
    {
        var category = Label.Read(r, v);
        var subCategory = Label.Read(r, v);
        var subObject = ReadIndex(r);
        var (container, value) = ReadContainer(r, v);
        return new PinType(
            category,
            subCategory,
            subObject,
            container,
            value,
            IsReference: ReadBool(r),
            IsWeakPointer: ReadBool(r),
            Member: new MemberReference(ReadIndex(r), r.ReadFName(), r.ReadGuid()),
            IsConst: ReadBool(r),
            IsUObjectWrapper: v.UObjectWrapper && ReadBool(r));
    }

    public static void WritePinType(AssetBinaryWriter w, PinType t, Versions v)
    {
        t.Category.Write(w, v);
        t.SubCategory.Write(w, v);
        Write(w, t.SubCategoryObject);
        WriteContainer(w, t, v);
        w.WriteBooleanInt(t.IsReference);
        w.WriteBooleanInt(t.IsWeakPointer);
        Write(w, t.Member.Parent);
        w.Write(t.Member.Name);
        w.Write(t.Member.Guid);
        w.WriteBooleanInt(t.IsConst);
        if (v.UObjectWrapper)
        {
            w.WriteBooleanInt(t.IsUObjectWrapper);
        }
    }

    private static PinRef? ReadPinRef(AssetBinaryReader r) => ReadBool(r) ? null : new PinRef(ReadIndex(r), r.ReadGuid());

    private static void WritePinRef(AssetBinaryWriter w, PinRef? p)
    {
        w.WriteBooleanInt(p is null);
        if (p is not null)
        {
            Write(w, p.Owner);
            w.Write(p.Id);
        }
    }

    private static List<PinRef?> ReadPinRefs(AssetBinaryReader r) => [.. Enumerable.Range(0, r.ReadInt32()).Select(_ => ReadPinRef(r))];

    private static void WritePinRefs(AssetBinaryWriter w, IReadOnlyList<PinRef?> refs)
    {
        w.Write(refs.Count);
        foreach (var p in refs)
        {
            WritePinRef(w, p);
        }
    }

    private static Pin? ReadOwnedPin(AssetBinaryReader r, Versions v)
    {
        if (ReadBool(r))
        {
            return null;
        }
        return new Pin(
            RefOwner: ReadIndex(r),
            RefId: r.ReadGuid(),
            Owner: ReadIndex(r),
            Id: r.ReadGuid(),
            Name: Label.Read(r, v),
            FriendlyName: Text.Read(r, v),
            Tooltip: r.ReadFString(),
            Direction: r.ReadByte(),
            Type: ReadPinType(r, v),
            Default: r.ReadFString(),
            AutogeneratedDefault: r.ReadFString(),
            DefaultObject: ReadIndex(r),
            DefaultText: Text.Read(r, v),
            Links: ReadPinRefs(r),
            SubPins: ReadPinRefs(r),
            Parent: ReadPinRef(r),
            Passthrough: ReadPinRef(r),
            PersistentGuid: r.ReadGuid(),
            Bits: r.ReadUInt32());
    }

    private static void WriteOwnedPin(AssetBinaryWriter w, Pin? p, Versions v)
    {
        w.WriteBooleanInt(p is null);
        if (p is null)
        {
            return;
        }
        Write(w, p.RefOwner);
        w.Write(p.RefId);
        Write(w, p.Owner);
        w.Write(p.Id);
        p.Name.Write(w, v);
        p.FriendlyName.Write(w, v);
        w.Write(p.Tooltip);
        w.Write(p.Direction);
        WritePinType(w, p.Type, v);
        w.Write(p.Default);
        w.Write(p.AutogeneratedDefault);
        Write(w, p.DefaultObject);
        p.DefaultText.Write(w, v);
        WritePinRefs(w, p.Links);
        WritePinRefs(w, p.SubPins);
        WritePinRef(w, p.Parent);
        WritePinRef(w, p.Passthrough);
        w.Write(p.PersistentGuid);
        w.Write(p.Bits);
    }
}
