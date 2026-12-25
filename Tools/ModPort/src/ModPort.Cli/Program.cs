using ModPort;

return args switch
{
    ["verify", .. var paths] => VerifyCommand(paths),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: modport verify <file-or-dir>...");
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
