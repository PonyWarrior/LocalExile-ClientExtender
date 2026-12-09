// Phase 0 prototype for the Passive Graph API RFC: rebuilds, from your own 3.29.3d client, the overlay used in the
// Phase 0 test. It adds one character node (graph id 30000) and one Atlas node (graph id 30001), each in a new group
// joined to one stock neighbour. Throwaway: fixed ids and anchors, no ledger, no merging with other mods.
// Usage: PassiveGraphPhase0 <clientDir> <outDir> [ooz_worker.mjs]
//        PassiveGraphPhase0 <clientDir> --roundtrip [ooz_worker.mjs]
using System.Security.Cryptography;
using System.Text.Json;
using GameServer.Data;
using LocalExile.Client.AssetPipeline.Dat64;

const uint CharId = 30000, AtlasId = 30001, CharAnchor = 57264, AtlasAnchor = 42692;
const string CharGraph = "Metadata/PassiveSkillGraph.psg", AtlasGraph = "Metadata/AtlasSkillGraphs/AtlasSkillGraph.psg";
const string Table = "Data/PassiveSkills.datc64";
// 3.29.3d inputs and the outputs they produced in the Phase 0 runs.
var expectedIn = new Dictionary<string, string>
{
    [Table] = "83763D4491F00D85500B6B998DD086472550650738D7A3F16353B5E3D4474020",
    [CharGraph] = "82D82CD3CD2DAD81606AF0DA9D18FCD53B2E92CF006550947D65A4F7E102DC32",
    [AtlasGraph] = "CF58DDD58781A613DB064BC8F17BABB56AEACFD2C3ED303B35FAD80A19F8DA88",
};
var expectedOut = new Dictionary<string, string>
{
    [Table] = "90E1959E8B7EEB4D99FDC33BBA0ED665BED99F380CE72941B21A22EBB3F29580",
    [CharGraph] = "DF41F2D7BE43DEC967E8D267EE4235EFEFF27D2919CAA45932B2BF93E6E84856",
    [AtlasGraph] = "BD589CF02574085A9A4BFB5C0745D9AE1DE973055358DEDD6D3C39D98FB14A8F",
};
static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

string client = args[0], outDir = args[1];
using var archive = GameArchiveReader.Open(client, args.Length > 2 ? args[2] : null);
var schema = Dat64SchemaRegistry.LoadDefault329();
var ps = schema.GetRequiredTable("PassiveSkills");
ps.TryResolveColumn("PassiveSkillGraphId", out var gidCol);
ps.TryResolveColumn("Id", out var idCol);
var table = Dat64Table.Parse(archive.ReadFile(Table));
var tableIds = Enumerable.Range(0, table.RowCount).Select(r => (uint)table.ReadUInt16(r, gidCol!.Offset)).ToHashSet();
var psgs = archive.ListPaths("Metadata/").Where(p => p.EndsWith(".psg", StringComparison.OrdinalIgnoreCase)).ToList();
var used = new HashSet<uint>(tableIds);
foreach (var p in psgs) used.UnionWith(PassiveSkillGraph.Read(archive.ReadFile(p)).Nodes.Keys);
Console.WriteLine($"PassiveSkills rows {table.RowCount}, sha256 {Sha(archive.ReadFile(Table))}");

if (outDir == "--roundtrip")
{
    foreach (var p in psgs)
    {
        var raw = archive.ReadFile(p);
        var g = PassiveSkillGraph.Read(raw);
        var ids = g.Nodes.Keys.ToList();
        Console.WriteLine($"{p}: {raw.Length} bytes sha256 {Sha(raw)} kind {g.Kind} groups {g.Groups.Count} nodes {ids.Count} " +
            $"maxId {ids.Max()} notInPassiveSkills {ids.Count(i => !tableIds.Contains(i))} identical {raw.AsSpan().SequenceEqual(g.Write())}");
    }
    return;
}

foreach (var (path, hash) in expectedIn)
    if (Sha(archive.ReadFile(path)) != hash) Console.WriteLine($"WARNING: {path} is not the 3.29.3d input; outputs will differ.");
foreach (var id in new[] { CharId, AtlasId })
    if (used.Contains(id)) throw new InvalidOperationException($"Graph id {id} is already used by this client.");

double[] radii = [0, 82, 162, 335, 493, 662, 846];
int[] o16 = [0, 30, 45, 60, 90, 120, 135, 150, 180, 210, 225, 240, 270, 300, 315, 330];
int[] o40 = [0, 10, 20, 30, 40, 45, 50, 60, 70, 80, 90, 100, 110, 120, 130, 135, 140, 150, 160, 170,
    180, 190, 200, 210, 220, 225, 230, 240, 250, 260, 270, 280, 290, 300, 310, 315, 320, 330, 340, 350];

// New group 260 units from the anchor, on whichever of 24 directions is furthest from every stock node.
byte[] Patch(string path, uint anchor, uint newId)
{
    var g = PassiveSkillGraph.Read(archive.ReadFile(path));
    var pos = new Dictionary<uint, (double X, double Y)>();
    foreach (var grp in g.Groups)
        foreach (var n in grp.Nodes)
        {
            int count = g.Orbits[(int)n.Orbit];
            double deg = count == 16 ? o16[n.OrbitIndex] : count == 40 ? o40[n.OrbitIndex] : 360.0 * n.OrbitIndex / Math.Max(count, 1);
            double a = Math.PI / 180 * deg, rad = radii[n.Orbit];
            pos[n.Id] = (grp.X + rad * Math.Sin(a), grp.Y - rad * Math.Cos(a));
        }
    var ap = pos[anchor];
    (double X, double Y) best = default; double bestD = -1;
    for (int i = 0; i < 24; i++)
    {
        double a = 2 * Math.PI * i / 24;
        var c = (X: ap.X + 260 * Math.Sin(a), Y: ap.Y - 260 * Math.Cos(a));
        double d = pos.Values.Min(p => Math.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y)));
        if (d > bestD) { bestD = d; best = c; }
    }
    Console.WriteLine($"{path}: anchor {anchor} at ({ap.X:F0},{ap.Y:F0}); node {newId} in a new group at ({(float)best.X},{(float)best.Y}), orbit 0, edge {newId} -> {anchor}");
    var groups = g.Groups.ToList();
    groups.Add(new PassiveSkillGraph.Group((float)best.X, (float)best.Y, 0, 0, 0, [new PassiveSkillGraph.Node(newId, 0, 0, [anchor])]));
    var bytes = new PassiveSkillGraph(g.Kind, g.Orbits, g.Roots, groups).Write();
    PassiveSkillGraph.Read(bytes);
    return bytes;
}

var outputs = new Dictionary<string, byte[]>
{
    [CharGraph] = Patch(CharGraph, CharAnchor, CharId),
    [AtlasGraph] = Patch(AtlasGraph, AtlasAnchor, AtlasId),
};

// PassiveSkills rows: clones of a stock "Spell Damage and Mana" node and of a stock Atlas "Map Drop Chance" node.
// Atlas rows must have an Id starting with "atlas_" for the LocalExile server to treat them as Atlas nodes.
Directory.CreateDirectory(outDir);
string patchPath = Path.Combine(outDir, "tree.datpatch.json");
File.WriteAllText(patchPath, JsonSerializer.Serialize(new
{
    schemaVersion = 1,
    modId = "passive-graph-phase0",
    tables = new Dictionary<string, object>
    {
        ["PassiveSkills"] = new
        {
            append = new object[]
            {
                new { key = "lece_test_char", cloneFromId = "spell_damage721",
                    fields = new Dictionary<string, object> { ["Id"] = "lece_test_char", ["Name"] = "LECE Test Node", ["PassiveSkillGraphId"] = CharId } },
                new { key = "atlas_lece_test", cloneFromId = "atlas_path_8",
                    fields = new Dictionary<string, object> { ["Id"] = "atlas_lece_test", ["Name"] = "LECE Test Atlas Node", ["PassiveSkillGraphId"] = AtlasId } },
            }
        }
    }
}, new JsonSerializerOptions { WriteIndented = true }));
string merged = Path.Combine(outDir, "merged");
DatPatchMerger.Merge(new ArchiveSource(archive), [DatPatchDocument.LoadFromFile(patchPath)], schema, merged);
outputs[Table] = File.ReadAllBytes(Path.Combine(merged, "Data", "PassiveSkills.datc64"));

foreach (var (rel, bytes) in outputs)
{
    string full = Path.Combine(outDir, "files", rel.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllBytes(full, bytes);
    string sha = Sha(bytes);
    Console.WriteLine($"{rel}: {bytes.Length} bytes sha256 {sha} {(sha == expectedOut[rel] ? "matches Phase 0" : "DIFFERS from Phase 0")}");
}

sealed class ArchiveSource(IGameArchiveReader archive) : IDat64Source
{
    public bool TryReadTable(string tableName, out byte[] bytes)
    {
        string name = tableName.EndsWith(".datc64", StringComparison.OrdinalIgnoreCase) ? tableName : tableName + ".datc64";
        return archive.TryReadFile("Data/" + name, out bytes);
    }
}
