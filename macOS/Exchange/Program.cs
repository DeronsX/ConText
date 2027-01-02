using ConText.Core;

// The helper never accesses the user's database. Only convert explicit files.
if (args.Length != 2 || !File.Exists(args[0]) || File.Exists(args[1])) return 2;
try
{
    var ext = args.Select(p => Path.GetExtension(p).ToLowerInvariant()).ToArray();
    if (ext is not ([".context", ".atext"] or [".atext", ".context"])) return 2;
    var lib = Exchange.Read(args[0]).Check();
    if (ext[1] == ".atext")
    {
        if (lib.Items.Any(x => !x.Folder && x.BodyEdited && x.Fields.Length > 0 ||
                x.Source == null && Variables.Dynamic(x.Text))) return 3;
        var bytes = AText.Export(lib);
        var test = AText.Import(bytes);
        var after = test.Items.ToDictionary(x => x.Id);
        if (after.Count != lib.Items.Count || lib.Items.Any(x => !after.TryGetValue(x.Id, out var y) ||
            x.Parent != y.Parent || x.Folder != y.Folder || x.Name != y.Name ||
            !x.Keys.SequenceEqual(y.Keys) || x.Text != y.Text || x.Fields.Length != y.Fields.Length)) return 3;
        using var file = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write);
        file.Write(bytes);
    }
    else Exchange.Write(args[1], lib);
    return 0;
}
catch (Exception) { return 1; }
