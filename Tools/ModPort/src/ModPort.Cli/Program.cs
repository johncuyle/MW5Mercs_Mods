using ModPort;

return args switch
{
    ["verify", .. var paths] => VerifyCommand(paths),
    ["diff", var b, var m] => DiffCommand(b, m),
    ["port", var b, var m, var n, var o] => PortCommand(b, m, n, o),
    ["keys", var a] => KeysCommand(a),
    ["dump", var a] => DumpCommand(a, null),
    ["dump", var a, var o] => DumpCommand(a, o),
    ["retarget", var i, var o, .. var moves] when moves.Length > 0 => RetargetCommand(i, o, moves),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: modport verify <file-or-dir>... | diff <base> <mod> | dump <asset> [<out.json>] | keys <asset> | port <base> <mod> <newbase> <out> | retarget <in> <out> <widget>=<panel>[@<after>]...");
    return 2;
}

static int VerifyCommand(string[] paths)
{
    var files = paths.SelectMany<string, string>(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.uasset", SearchOption.AllDirectories).Order() : [p]);
    int failed = 0, nodes = 0, assets = 0;
    foreach (var f in files)
    {
        Console.Error.WriteLine(f);
        Verify.Result r;
        try
        {
            r = Verify.Asset(f);
        }
        catch (Exception ex)
        {
            r = new Verify.Result(f, 0, [$"load: {ex.GetType().Name}: {ex.Message}"]);
        }
        assets++;
        nodes += r.Nodes;
        if (r.Failures.Count > 0)
        {
            failed++;
            Console.WriteLine($"FAIL {f}");
            foreach (var m in r.Failures.Take(5))
            {
                Console.WriteLine($"  {m}");
            }
        }
    }
    Console.WriteLine($"{assets} assets, {nodes} graph nodes, {failed} failed");
    return failed == 0 ? 0 : 1;
}

static int DiffCommand(string basePath, string modPath)
{
    var baseModel = Load(basePath);
    var modModel = Load(modPath);
    var d = Diff.Of(baseModel, modModel);
    string Sig(Model m, string k)
    {
        var e = m.Objects[k];
        string P(string n) => e.Data.FirstOrDefault(x => x.Name.ToString() == n)?.ToString() ?? "0";
        var outer = Refs.Path(m.Asset, e.OuterIndex);
        return $"{e.GetExportClassType()} in {outer} @({P("NodePosX")},{P("NodePosY")}) {e.ObjectName}";
    }
    Console.WriteLine($"added {d.Added.Count}, removed {d.Removed.Count}, changed {d.Changed.Count}, wires +{d.WiresAdded.Count} -{d.WiresRemoved.Count}");
    var sig = Environment.GetEnvironmentVariable("MODPORT_SIG") is "1";
    foreach (var k in d.Added)
    {
        Console.WriteLine(sig ? $"+ {Sig(modModel, k)}" : $"+ {k}");
    }
    foreach (var k in d.Removed)
    {
        Console.WriteLine(sig ? $"- {Sig(baseModel, k)}" : $"- {k}");
    }
    foreach (var c in d.Changed)
    {
        Console.WriteLine($"~ {c.Key} {c.Member}");
        if (Environment.GetEnvironmentVariable("MODPORT_VERBOSE") is "1")
        {
            Console.WriteLine($"    base: {c.Base}");
            Console.WriteLine($"    mod:  {c.Mod}");
        }
    }
    foreach (var w in d.WiresAdded)
    {
        Console.WriteLine($"w+ {w}");
    }
    foreach (var w in d.WiresRemoved)
    {
        Console.WriteLine($"w- {w}");
    }
    return 0;
}

static Model Load(string path) => new(new UAssetAPI.UAsset(path, UAssetAPI.UnrealTypes.EngineVersion.VER_UE4_26));

static int PortCommand(string basePath, string modPath, string newBasePath, string outPath)
{
    var baseline = Load(basePath);
    var diff = Diff.Of(baseline, Load(modPath));
    var target = Load(newBasePath);
    var r = Apply.Run(diff, baseline, Load(modPath), target);
    foreach (var c in r.Conflicts)
    {
        Console.WriteLine($"CONFLICT {c}");
    }
    foreach (var p in r.Problems.Distinct())
    {
        Console.WriteLine($"REVIEW {p}");
    }
    var broken = Verify.Consistency(target.Asset);
    foreach (var c in broken.Take(20))
    {
        Console.WriteLine($"INCONSISTENT {c}");
    }
    if (broken.Count > 0)
    {
        Console.WriteLine($"not written: {broken.Count} inconsistencies");
        return 2;
    }
    target.Asset.Write(outPath);
    Console.WriteLine($"wrote {outPath}: {r.Conflicts.Count} conflicts, {r.Problems.Count} to review");
    return r.Conflicts.Count + r.Problems.Count == 0 ? 0 : 1;
}

static int DumpCommand(string path, string? outPath)
{
    var json = Dump.Asset(Load(path));
    if (outPath is null)
    {
        Console.WriteLine(json);
    }
    else
    {
        File.WriteAllText(outPath, json);
    }
    return 0;
}

static int KeysCommand(string path)
{
    var m = Load(path);
    foreach (var (index, key) in m.Keys.OrderBy(kv => kv.Key))
    {
        Console.WriteLine($"{index}\t{m.Objects[key].GetExportClassType()}\t{key}");
    }
    return 0;
}

static int RetargetCommand(string inPath, string outPath, string[] moves)
{
    var model = Load(inPath);
    foreach (var move in moves)
    {
        var (widget, rest) = move.Split('=', 2) is [var w, var r] ? (w, r) : throw new ArgumentException($"expected <widget>=<panel>[@<after>]: {move}");
        var (panel, after) = rest.Split('@', 2) is [var p, var a] ? (p, a) : (rest, null);
        Retarget.Widget(model, widget, panel, after);
        Console.WriteLine($"moved {widget} to {panel}{(after is null ? "" : $" after {after}")}");
    }
    var broken = Verify.Consistency(model.Asset);
    if (broken.Count > 0)
    {
        broken.Take(20).ToList().ForEach(c => Console.WriteLine($"INCONSISTENT {c}"));
        return 2;
    }
    model.Asset.Write(outPath);
    return 0;
}
