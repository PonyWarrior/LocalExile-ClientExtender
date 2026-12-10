using System.Text;
using LocalExile.Client.AssetPipeline.Vfx;
using Xunit;

namespace LocalExile.Client.AssetPipeline.Tests;

// Synthetic samples shaped like the 3.29.3d client's own .pet/.trl/.epk files (UTF-16LE with a BOM; JSON blocks in LF).
public sealed class VfxGameGrammarTests
{
    private static byte[] Utf16(string text) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];

    private const string Emitter = "{\r\n\tPointEmitter\r\n\t\"Art/Particles/spark.mat\"\r\n\tlifetime 1.5\r\n}\r\n";
    private const string GpuJson = "{\n  \"gpu_emitters\": [\n    { \"name\": \"a\" },\n  ]\n}";

    [Fact]
    public void PetWithVersionLineIsValidAndKeepsTheVersion()
    {
        byte[] bytes = Utf16("version 4\r\n2\r\n" + Emitter + Emitter);

        VfxValidationResult r = VfxAssetParser.ValidatePet(bytes);
        PetDocument doc = VfxAssetParser.ParsePet(bytes);

        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Empty(r.Warnings);
        Assert.Equal(4, doc.Version);
        Assert.Equal(2, doc.Emitters.Count);
        Assert.Equal(["Art/Particles/spark.mat", "Art/Particles/spark.mat"], r.ReferencedMaterials);
    }

    [Fact]
    public void PetWithoutVersionLineHasVersionZero()
    {
        PetDocument doc = VfxAssetParser.ParsePet(Utf16("1\r\n" + Emitter));

        Assert.Equal(0, doc.Version);
        Assert.Equal("PointEmitter", Assert.Single(doc.Emitters).EmitterType);
        Assert.Equal(new KeyValuePair<string, string>("lifetime", "1.5"), Assert.Single(doc.Emitters[0].Properties));
    }

    [Theory]
    [InlineData("6\r\n" + Emitter, 6, 1)]
    [InlineData("version 2\r\n0\r\n" + Emitter, 0, 1)]
    [InlineData("1\r\n" + Emitter + Emitter, 1, 2)]
    public void PetCountLineThatDiffersFromTheBlocksIsAnError(string text, int declared, int actual)
    {
        VfxValidationResult r = VfxAssetParser.ValidatePet(Utf16(text));

        Assert.False(r.IsValid);
        Assert.Contains($"count line says {declared} but the file has {actual} emitter block(s)", Assert.Single(r.Errors));
        Assert.Throws<InvalidDataException>(() => VfxAssetParser.ParsePet(Utf16(text)));
    }

    [Theory]
    [InlineData("-1\r\n")]
    [InlineData("+1\r\n" + Emitter)]
    [InlineData("version x\r\n1\r\n" + Emitter)]
    [InlineData("PointEmitter\r\n")]
    public void PetWithABadHeaderIsAnError(string text)
    {
        Assert.False(VfxAssetParser.ValidatePet(Utf16(text)).IsValid);
    }

    [Fact]
    public void GpuOnlyPetInBareLfIsValidAndTheJsonIsNotCountedAsAnEmitter()
    {
        byte[] bytes = Utf16("version 5\n0\n" + GpuJson + "\n");

        VfxValidationResult r = VfxAssetParser.ValidatePet(bytes);
        PetDocument doc = VfxAssetParser.ParsePet(bytes);

        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Empty(r.Warnings);
        Assert.Empty(doc.Emitters);
        Assert.Contains("\"gpu_emitters\"", doc.GpuJson);
    }

    [Fact]
    public void PetEmittersFollowedByAJsonBlockRoundTrip()
    {
        PetDocument doc = VfxAssetParser.ParsePet(Utf16("version 3\r\n1\r\n" + Emitter + GpuJson + "\n"));
        PetDocument again = VfxAssetParser.ParsePet(VfxAssetParser.WritePet(doc));

        Assert.Equal(3, again.Version);
        Assert.Single(again.Emitters);
        Assert.Equal(doc.Emitters[0].Properties, again.Emitters[0].Properties);
        Assert.NotNull(again.GpuJson);
        Assert.Equal(doc.GpuJson!.ReplaceLineEndings(), again.GpuJson!.ReplaceLineEndings());
    }

    [Theory]
    [InlineData("1\r\n" + Emitter + "{\n  \"gpu_emitters\": [\n}\n")]
    [InlineData("0\r\n" + GpuJson + "\n" + GpuJson + "\n")]
    [InlineData("0\r\n" + GpuJson + "\nstray\n")]
    public void PetWithBrokenOrExtraJsonIsAnError(string text)
    {
        Assert.False(VfxAssetParser.ValidatePet(Utf16(text)).IsValid);
    }

    [Fact]
    public void PetWithNoEmittersAndNoJsonWarns()
    {
        VfxValidationResult r = VfxAssetParser.ValidatePet(Utf16("0\r\n"));

        Assert.True(r.IsValid);
        Assert.Contains("draws nothing", Assert.Single(r.Warnings));
    }

    [Fact]
    public void PetWithAnUnknownEmitterTypeWarns()
    {
        VfxValidationResult r = VfxAssetParser.ValidatePet(Utf16("1\r\n{\r\n\tBlobEmitter\r\n\t\"a/b.mat\"\r\n}\r\n"));

        Assert.True(r.IsValid);
        Assert.Contains("'BlobEmitter' is not one the game's own .pet files use", Assert.Single(r.Warnings));
    }

    [Fact]
    public void PetWriterWritesTheCountFromTheBlocksAndRejectsANegativeVersion()
    {
        var doc = new PetDocument(0, [new PetEmitterBlock("PointEmitter", "a/b.mat", [])]);

        string text = Encoding.Unicode.GetString(VfxAssetParser.WritePet(doc)[2..]);

        Assert.StartsWith("1\r\n{\r\n", text);
        Assert.Throws<ArgumentOutOfRangeException>(() => VfxAssetParser.WritePet(doc with { Version = -1 }));
    }

    [Fact]
    public void TrlJsonBlockIsNotCountedAndRoundTrips()
    {
        byte[] bytes = Utf16("1\r\nversion 3\r\n{\r\n\tmaterial \"a/t.mat\"\r\n\twidth 4\r\n}\r\n" + GpuJson + "\n");

        VfxValidationResult r = VfxAssetParser.ValidateTrl(bytes);
        TrlDocument doc = VfxAssetParser.ParseTrl(bytes);
        TrlDocument again = VfxAssetParser.ParseTrl(VfxAssetParser.WriteTrl(doc));

        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Single(doc.Trails);
        Assert.NotNull(doc.GpuJson);
        Assert.Equal("a/t.mat", Assert.Single(again.Trails).MaterialPath);
        Assert.NotNull(again.GpuJson);
    }

    [Fact]
    public void TrlWithNoTrailsAndNoJsonWarnsInsteadOfFailing()
    {
        VfxValidationResult r = VfxAssetParser.ValidateTrl(Utf16("0\r\nversion 3\r\n"));

        Assert.True(r.IsValid);
        Assert.Contains("zero trail blocks", Assert.Single(r.Warnings));
    }

    [Fact]
    public void EpkWithOnlyAnAttachedObjectIsValidAndListsTheFile()
    {
        byte[] bytes = Utf16("AttachedObject \"<root>\" \"Metadata/Effects/x/loop.ao\"\r\n");

        VfxValidationResult r = VfxAssetParser.ValidateEpk(bytes);

        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Empty(r.Warnings);
        Assert.Equal(["Metadata/Effects/x/loop.ao"], r.ReferencedFiles);
    }

    [Fact]
    public void EpkMixingRenderPassesAndStatementsRoundTrips()
    {
        const string text =
            "RenderPasses\r\n{\n  \"passes\": [\n    { \"is_main\": true, \"type\": \"Append\", \"filename\": \"\" },\n" +
            "    { \"is_main\": false, \"type\": \"StandAlone\", \"filename\": \"a/skin.mat\", \"apply_on_children\": false },\n  ]\n}\n" +
            "ParticleEffect \"grp_*\" \"Metadata/x/sand.pet\" \"limit\" 12 16\r\n" +
            "TrailEffect \"jnt_a\"\r\n\"Metadata/x/t.trl\"\r\n";

        VfxValidationResult r = VfxAssetParser.ValidateEpk(Utf16(text));
        EpkDocument doc = VfxAssetParser.ParseEpk(Utf16(text));
        EpkDocument again = VfxAssetParser.ParseEpk(VfxAssetParser.WriteEpk(doc));

        Assert.True(r.IsValid, string.Join(" | ", r.Errors));
        Assert.Contains("has no 'filename' material", Assert.Single(r.Warnings));
        Assert.Equal(["a/skin.mat"], r.ReferencedMaterials);
        Assert.Equal(["Metadata/x/sand.pet", "Metadata/x/t.trl"], r.ReferencedFiles);
        Assert.Equal(new EpkStatement("TrailEffect", "\"jnt_a\" \"Metadata/x/t.trl\""), doc.Statements![1]);
        Assert.Equal(2, again.Passes.Count);
        Assert.Equal(doc.Statements, again.Statements);
    }

    [Theory]
    [InlineData("\"Metadata/x.ao\"\r\n")]
    [InlineData("RenderPasses\r\nAttachedObject \"<root>\" \"a/b.ao\"\r\n")]
    [InlineData("{\n}\n")]
    [InlineData("RenderPasses\r\n{\n \"passes\": [\n}\n")]
    [InlineData("RenderPasses\r\n{\n}\nRenderPasses\r\n{\n}\n")]
    public void BrokenEpkIsAnError(string text)
    {
        Assert.False(VfxAssetParser.ValidateEpk(Utf16(text)).IsValid);
    }

    [Fact]
    public void EpkRenderPassesLineMustBeFollowedByJson()
    {
        VfxValidationResult r = VfxAssetParser.ValidateEpk(Utf16("RenderPasses\r\nAttachedObject \"<root>\" \"a/b.ao\"\r\n"));

        Assert.Contains("RenderPasses must be followed by a JSON object", Assert.Single(r.Errors));
    }

    [Fact]
    public void EpkWarnsOnAnUnknownStatementAndOnAnEmptyFile()
    {
        VfxValidationResult unknown = VfxAssetParser.ValidateEpk(Utf16("SpawnDragon \"a/b.ao\"\r\n"));
        VfxValidationResult empty = VfxAssetParser.ValidateEpk(Utf16("\r\n"));

        Assert.True(unknown.IsValid);
        Assert.Contains("'SpawnDragon' is not one the game's own .epk files use", Assert.Single(unknown.Warnings));
        Assert.True(empty.IsValid);
        Assert.Contains("shows nothing", Assert.Single(empty.Warnings));
    }
}
