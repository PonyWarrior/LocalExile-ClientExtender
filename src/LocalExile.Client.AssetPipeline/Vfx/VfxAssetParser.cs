using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LocalExile.Client.AssetPipeline.Vfx;

/// <summary>
/// Validation report for a Path of Exile 3.29 VFX asset (<c>.pet</c>, <c>.epk</c>, or <c>.trl</c>).
/// </summary>
public sealed record VfxValidationResult(
    bool IsValid,
    string Format,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> ReferencedMaterials,
    IReadOnlyList<string>? ReferencedFiles = null);

/// <summary>
/// Represents one emitter block inside a Path of Exile 3.29 <c>.pet</c> particle system file.
/// </summary>
public sealed record PetEmitterBlock(
    string EmitterType,
    string MaterialPath,
    IReadOnlyList<KeyValuePair<string, string>> Properties);

/// <summary>
/// Represents a parsed Path of Exile 3.29 <c>.pet</c> particle system definition: an optional <c>version N</c> line
/// (<see cref="Version"/>, 0 when the file has none), the emitter count line, the emitter blocks, and an optional
/// trailing JSON block (<c>{"gpu_emitters": [...]}</c>) kept verbatim in <see cref="GpuJson"/>.
/// </summary>
public sealed record PetDocument(
    int Version,
    IReadOnlyList<PetEmitterBlock> Emitters,
    string? GpuJson = null);

/// <summary>
/// Represents a single render pass inside a Path of Exile 3.29 <c>.epk</c> effect pack JSON payload.
/// </summary>
public sealed record EpkRenderPass(
    bool IsMain,
    string Type,
    string Filename,
    IReadOnlyDictionary<string, object?>? ExtraFields = null);

/// <summary>
/// Represents one statement line of a Path of Exile 3.29 <c>.epk</c> effect pack, such as
/// <c>AttachedObject "&lt;root&gt;" "Metadata/.../x.ao"</c> or <c>ParticleEffect "grp_*" "Metadata/.../x.pet"</c>.
/// <see cref="Arguments"/> is the rest of the line as written (quotes kept).
/// </summary>
public sealed record EpkStatement(
    string Keyword,
    string Arguments);

/// <summary>
/// Represents a parsed Path of Exile 3.29 <c>.epk</c> effect pack definition: statement lines and an optional
/// <c>RenderPasses</c> JSON block.
/// </summary>
public sealed record EpkDocument(
    string HeaderKeyword,
    IReadOnlyList<EpkRenderPass> Passes,
    IReadOnlyList<EpkStatement>? Statements = null);

/// <summary>
/// Represents one trail block inside a Path of Exile 3.29 <c>.trl</c> ribbon/trail definition.
/// </summary>
public sealed record TrlTrailBlock(
    string MaterialPath,
    IReadOnlyList<KeyValuePair<string, string>> Properties);

/// <summary>
/// Represents a parsed Path of Exile 3.29 <c>.trl</c> trail effect definition, with the optional trailing JSON block
/// (<c>{"gpu_emitters": [...]}</c>) kept verbatim in <see cref="GpuJson"/>.
/// </summary>
public sealed record TrlDocument(
    int Version,
    IReadOnlyList<TrlTrailBlock> Trails,
    string? GpuJson = null);

/// <summary>
/// Pure-C# parser, validator, and UTF-16LE BOM+CRLF writer for Path of Exile 3.29.3d VFX assets:
/// <c>.pet</c> (particle emitters), <c>.epk</c> (effect packs), and <c>.trl</c> (ribbon trails).
/// The game's files are UTF-16LE with a BOM (<c>FF FE</c>). The writer uses CRLF; the reader also accepts bare LF,
/// which the game's own files use in their JSON blocks and sometimes throughout.
/// </summary>
public static class VfxAssetParser
{
    private static readonly Encoding Utf16LeWithBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    // Some of the game's own JSON blocks end an array with a trailing comma.
    private static readonly JsonDocumentOptions GameJsonOptions = new() { AllowTrailingCommas = true };

    // Every emitter type and .epk statement keyword found in the 3.29.3d client's .pet and .epk files.
    private static readonly HashSet<string> KnownEmitterTypes = new(StringComparer.Ordinal)
    {
        "PointEmitter", "LineEmitter", "CylinderEmitter", "CircleEmitter", "SphereEmitter", "AxisAlignedBoxEmitter",
        "SphereSurfaceEmitter", "CircleAxisEmitter", "CylinderAxisEmitter",
    };

    private static readonly HashSet<string> KnownEpkKeywords = new(StringComparer.Ordinal)
    {
        "ParticleEffect", "TrailEffect", "AttachedObject", "AttachedObjectEx", "AttachedObjectBoneIndex",
        "ChildAttachedObject", "ParentOnlyEffects", "ApplyToAllPasses", "FadeDurations", "HideFirstPassAfterDelay",
        "HideFirstPassAfterDelayForDuration", "HideFirstPassUsingEPKParameter", "HideFirstPassUsingTimelineParameter",
        "HideFirstPassUsingDynamicParameter", "PlayMiscEffectPackOnBegin", "PlayMiscEffectPackOnEnd",
        "PlayMiscEffectPackAfterDelay",
    };

    #region .pet (Particle System)

    /// <summary>Parses a <c>.pet</c> particle system file from raw bytes.</summary>
    public static PetDocument ParsePet(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        string text = DecodeVfxText(bytes, ".pet", requireStrictEncoding, out List<string> encErrors);
        if (requireStrictEncoding && encErrors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", encErrors));
        }

        return ParsePetText(text);
    }

    /// <summary>Parses a <c>.pet</c> particle system document from decoded text.</summary>
    /// <exception cref="InvalidDataException">The text is not a .pet the client loads; among others when the emitter
    /// count line differs from the number of emitter blocks (the client stalls for minutes loading such a file).</exception>
    public static PetDocument ParsePetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = SplitLines(text);
        int idx = SkipBlankAndCommentLines(lines, 0);
        if (idx >= lines.Length)
        {
            throw new InvalidDataException("Empty .pet document (missing emitter count line).");
        }

        int version = 0;
        if (lines[idx].Trim().StartsWith("version", StringComparison.OrdinalIgnoreCase))
        {
            version = ParseVersionLine(lines[idx], ".pet");
            idx = SkipBlankAndCommentLines(lines, idx + 1);
        }

        string countLine = idx < lines.Length ? lines[idx].Trim() : string.Empty;
        if (!int.TryParse(countLine, NumberStyles.None, CultureInfo.InvariantCulture, out int declaredCount))
        {
            throw new InvalidDataException(
                $"Invalid .pet emitter count line '{countLine}' (expected the number of emitter blocks, such as '1').");
        }

        idx++;
        var emitters = new List<PetEmitterBlock>();
        string? gpuJson = null;

        while (idx < lines.Length)
        {
            idx = SkipBlankAndCommentLines(lines, idx);
            if (idx >= lines.Length)
            {
                break;
            }

            if (lines[idx].Trim() != "{")
            {
                throw new InvalidDataException($"Expected '{{' to start .pet emitter block at line {idx + 1}, found '{lines[idx].Trim()}'.");
            }

            if (IsJsonBlock(lines, idx))
            {
                if (gpuJson is not null)
                {
                    throw new InvalidDataException($"Second JSON block at line {idx + 1} in .pet document.");
                }

                (gpuJson, idx) = ExtractJsonBlock(lines, idx, ".pet");
                continue;
            }

            (List<string> blockLines, int nextIdx) = ExtractBraceBlock(lines, idx, ".pet");
            idx = nextIdx;

            string emitterType = string.Empty;
            string materialPath = string.Empty;
            var props = new List<KeyValuePair<string, string>>();

            foreach (string rawLine in blockLines)
            {
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (emitterType.Length == 0 && !trimmed.StartsWith('"') && !trimmed.Contains(' ') && !trimmed.Contains('\t'))
                {
                    emitterType = trimmed;
                    continue;
                }

                if (materialPath.Length == 0 && trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
                {
                    materialPath = trimmed[1..^1];
                    continue;
                }

                (string key, string val) = SplitKeyValue(trimmed);
                props.Add(new KeyValuePair<string, string>(key, val));
            }

            emitters.Add(new PetEmitterBlock(emitterType, materialPath, props));
        }

        if (declaredCount != emitters.Count)
        {
            throw new InvalidDataException(
                $".pet emitter count line says {declaredCount} but the file has {emitters.Count} emitter block(s); " +
                "the client stalls for minutes loading such a file.");
        }

        return new PetDocument(version, emitters, gpuJson);
    }

    /// <summary>Validates raw <c>.pet</c> bytes (UTF-16LE BOM+CRLF, version, balanced blocks, emitters, material paths).</summary>
    public static VfxValidationResult ValidatePet(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var materials = new List<string>();

        string text = DecodeVfxText(bytes, ".pet", requireStrictEncoding, out List<string> encErrors);
        errors.AddRange(encErrors);

        try
        {
            PetDocument doc = ParsePetText(text);
            if (doc.Emitters.Count == 0 && doc.GpuJson is null)
            {
                warnings.Add(".pet file contains no emitter blocks (it draws nothing).");
            }

            for (int i = 0; i < doc.Emitters.Count; i++)
            {
                PetEmitterBlock e = doc.Emitters[i];
                if (string.IsNullOrWhiteSpace(e.EmitterType))
                {
                    errors.Add($".pet emitter[{i}] is missing an emitter type identifier.");
                }
                else if (!KnownEmitterTypes.Contains(e.EmitterType))
                {
                    warnings.Add($".pet emitter[{i}] type '{e.EmitterType}' is not one the game's own .pet files use.");
                }

                if (string.IsNullOrWhiteSpace(e.MaterialPath))
                {
                    warnings.Add($".pet emitter[{i}] ('{e.EmitterType}') does not declare a quoted .mat material path.");
                }
                else
                {
                    materials.Add(e.MaterialPath);
                    if (!e.MaterialPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($".pet emitter[{i}] material path '{e.MaterialPath}' does not end with '.mat'.");
                    }
                }
            }
        }
        catch (InvalidDataException ex)
        {
            errors.Add(ex.Message);
        }

        return new VfxValidationResult(errors.Count == 0, "pet", errors, warnings, materials);
    }

    /// <summary>Serializes a <see cref="PetDocument"/> as strict PoE 3.29 UTF-16LE BOM + CRLF bytes.</summary>
    public static byte[] WritePet(PetDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(doc), "PetDocument.Version must be 0 (no 'version' line) or positive.");
        }

        var sb = new StringBuilder();
        if (doc.Version > 0)
        {
            sb.Append("version ").Append(doc.Version.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }

        sb.Append(doc.Emitters.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        foreach (PetEmitterBlock emitter in doc.Emitters)
        {
            sb.Append("{\r\n");
            if (!string.IsNullOrWhiteSpace(emitter.EmitterType))
            {
                sb.Append('\t').Append(emitter.EmitterType).Append("\r\n");
            }

            if (!string.IsNullOrWhiteSpace(emitter.MaterialPath))
            {
                sb.Append("\t\"").Append(emitter.MaterialPath).Append("\"\r\n");
            }

            foreach (var (key, value) in emitter.Properties)
            {
                if (string.IsNullOrEmpty(value))
                {
                    sb.Append('\t').Append(key).Append("\r\n");
                }
                else
                {
                    sb.Append('\t').Append(key).Append(' ').Append(value).Append("\r\n");
                }
            }

            sb.Append("}\r\n");
        }

        AppendGpuJson(sb, doc.GpuJson);
        return WriteUtf16LeWithBom(sb.ToString());
    }

    #endregion

    #region .epk (Effect Pack)

    /// <summary>Parses a <c>.epk</c> effect pack file from raw bytes.</summary>
    public static EpkDocument ParseEpk(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        string text = DecodeVfxText(bytes, ".epk", requireStrictEncoding, out List<string> encErrors);
        if (requireStrictEncoding && encErrors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", encErrors));
        }

        return ParseEpkText(text);
    }

    /// <summary>Parses a <c>.epk</c> effect pack document from decoded text: statement lines (keyword, then its
    /// arguments; a line starting with a quote continues the previous statement) and an optional <c>RenderPasses</c>
    /// line followed by a JSON object.</summary>
    public static EpkDocument ParseEpkText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = SplitLines(text);
        var statements = new List<EpkStatement>();
        var passes = new List<EpkRenderPass>();
        string header = string.Empty;

        int idx = SkipBlankAndCommentLines(lines, 0);
        while (idx < lines.Length)
        {
            string line = lines[idx].Trim();
            if (line.StartsWith('"'))
            {
                if (statements.Count == 0)
                {
                    throw new InvalidDataException($"Line {idx + 1} of the .epk document starts with a quote but follows no statement.");
                }

                EpkStatement previous = statements[^1];
                statements[^1] = previous with { Arguments = $"{previous.Arguments} {line}".Trim() };
                idx = SkipBlankAndCommentLines(lines, idx + 1);
                continue;
            }

            int sep = line.IndexOfAny([' ', '\t']);
            string keyword = sep < 0 ? line : line[..sep];
            string arguments = sep < 0 ? string.Empty : line[(sep + 1)..].Trim();
            if (keyword == "{")
            {
                throw new InvalidDataException($"Line {idx + 1} of the .epk document opens a block that follows no RenderPasses line.");
            }

            if (keyword != "RenderPasses")
            {
                statements.Add(new EpkStatement(keyword, arguments));
                idx = SkipBlankAndCommentLines(lines, idx + 1);
                continue;
            }

            if (header.Length > 0)
            {
                throw new InvalidDataException($"Second RenderPasses block at line {idx + 1} in .epk document.");
            }

            header = keyword;
            idx = SkipBlankAndCommentLines(lines, idx + 1);
            if (arguments.Length > 0 || idx >= lines.Length || lines[idx].Trim() != "{")
            {
                throw new InvalidDataException("Invalid .epk document: RenderPasses must be followed by a JSON object on the next line.");
            }

            (string json, int nextIdx) = ExtractJsonBlock(lines, idx, ".epk");
            passes.AddRange(ParseRenderPasses(json));
            idx = SkipBlankAndCommentLines(lines, nextIdx);
        }

        return new EpkDocument(header, passes, statements);
    }

    private static List<EpkRenderPass> ParseRenderPasses(string json)
    {
        var passes = new List<EpkRenderPass>();
        using JsonDocument doc = JsonDocument.Parse(json, GameJsonOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Invalid .epk JSON root: expected an object.");
        }

        if (doc.RootElement.TryGetProperty("passes", out JsonElement passesEl) &&
            passesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement passEl in passesEl.EnumerateArray())
            {
                if (passEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                bool isMain = passEl.TryGetProperty("is_main", out JsonElement im) && im.ValueKind == JsonValueKind.True;
                string type = passEl.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
                string filename = passEl.TryGetProperty("filename", out JsonElement f) ? f.GetString() ?? string.Empty : string.Empty;

                Dictionary<string, object?>? extras = null;
                foreach (JsonProperty prop in passEl.EnumerateObject())
                {
                    if (prop.Name is "is_main" or "type" or "filename")
                    {
                        continue;
                    }

                    extras ??= new Dictionary<string, object?>(StringComparer.Ordinal);
                    extras[prop.Name] = ConvertJsonElement(prop.Value);
                }

                passes.Add(new EpkRenderPass(isMain, type, filename, extras));
            }
        }

        return passes;
    }

    /// <summary>Validates raw <c>.epk</c> bytes (UTF-16LE BOM, statements, RenderPasses JSON, referenced paths).</summary>
    public static VfxValidationResult ValidateEpk(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var materials = new List<string>();
        var files = new List<string>();

        string text = DecodeVfxText(bytes, ".epk", requireStrictEncoding, out List<string> encErrors);
        errors.AddRange(encErrors);

        try
        {
            EpkDocument doc = ParseEpkText(text);
            if (doc.Passes.Count == 0 && doc.Statements is not { Count: > 0 })
            {
                warnings.Add(".epk document declares no statements or render passes (it shows nothing).");
            }

            for (int i = 0; i < doc.Passes.Count; i++)
            {
                EpkRenderPass pass = doc.Passes[i];
                if (string.IsNullOrWhiteSpace(pass.Type))
                {
                    errors.Add($".epk pass[{i}] is missing required 'type'.");
                }

                if (string.IsNullOrWhiteSpace(pass.Filename))
                {
                    // The game ships a main "Append" pass with an empty filename (varashta/epk/ethereal_look.epk).
                    warnings.Add($".epk pass[{i}] has no 'filename' material.");
                }
                else
                {
                    materials.Add(pass.Filename);
                }
            }

            foreach (EpkStatement statement in doc.Statements ?? [])
            {
                if (!KnownEpkKeywords.Contains(statement.Keyword))
                {
                    warnings.Add($".epk statement '{statement.Keyword}' is not one the game's own .epk files use.");
                }

                // Quoted arguments holding a '/' are file paths (.ao, .pet, .trl, .fmt); the others are bone names.
                foreach (string quoted in QuotedTokens(statement.Arguments))
                {
                    if (quoted.Contains('/'))
                    {
                        files.Add(quoted);
                    }
                }
            }
        }
        catch (InvalidDataException ex)
        {
            errors.Add(ex.Message);
        }

        return new VfxValidationResult(errors.Count == 0, "epk", errors, warnings, materials, files);
    }

    /// <summary>Serializes an <see cref="EpkDocument"/> as strict PoE 3.29 UTF-16LE BOM + CRLF bytes: the
    /// <c>RenderPasses</c> block (when there are passes or no statements), then the statement lines.</summary>
    public static byte[] WriteEpk(EpkDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var sb = new StringBuilder();
        IReadOnlyList<EpkStatement> statements = doc.Statements ?? [];
        if (doc.Passes.Count > 0 || statements.Count == 0)
        {
            string header = string.IsNullOrWhiteSpace(doc.HeaderKeyword) ? "RenderPasses" : doc.HeaderKeyword.Trim();
            var passObjs = new List<Dictionary<string, object?>>(doc.Passes.Count);
            foreach (EpkRenderPass p in doc.Passes)
            {
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["is_main"] = p.IsMain,
                    ["type"] = p.Type,
                    ["filename"] = p.Filename,
                };
                if (p.ExtraFields is not null)
                {
                    foreach (var (k, v) in p.ExtraFields)
                    {
                        dict[k] = v;
                    }
                }

                passObjs.Add(dict);
            }

            var rootObj = new Dictionary<string, object?> { ["passes"] = passObjs };
            string json = NormalizeCrlf(JsonSerializer.Serialize(rootObj, IndentedJsonOptions));
            sb.Append(header).Append("\r\n").Append(json).Append("\r\n");
        }

        foreach (EpkStatement statement in statements)
        {
            sb.Append(statement.Keyword);
            if (!string.IsNullOrWhiteSpace(statement.Arguments))
            {
                sb.Append(' ').Append(statement.Arguments.Trim());
            }

            sb.Append("\r\n");
        }

        return WriteUtf16LeWithBom(sb.ToString());
    }

    #endregion

    #region .trl (Trail Effect)

    /// <summary>Parses a <c>.trl</c> trail effect file from raw bytes.</summary>
    public static TrlDocument ParseTrl(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        string text = DecodeVfxText(bytes, ".trl", requireStrictEncoding, out List<string> encErrors);
        if (requireStrictEncoding && encErrors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", encErrors));
        }

        return ParseTrlText(text);
    }

    /// <summary>Parses a <c>.trl</c> trail effect document from decoded text.</summary>
    public static TrlDocument ParseTrlText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = SplitLines(text);
        int idx = SkipBlankAndCommentLines(lines, 0);
        if (idx >= lines.Length)
        {
            throw new InvalidDataException("Empty .trl document.");
        }

        int? declaredCount = null;
        int version = 2;

        // Real 3.29 .trl files begin with an optional integer count line followed by "version N" (or directly "version N").
        string first = lines[idx].Trim();
        if (int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount))
        {
            declaredCount = parsedCount;
            idx = SkipBlankAndCommentLines(lines, idx + 1);
        }

        if (idx < lines.Length && lines[idx].Trim().StartsWith("version", StringComparison.OrdinalIgnoreCase))
        {
            version = ParseVersionLine(lines[idx], ".trl");
            idx++;
        }

        var trails = new List<TrlTrailBlock>();
        string? gpuJson = null;
        while (idx < lines.Length)
        {
            idx = SkipBlankAndCommentLines(lines, idx);
            if (idx >= lines.Length)
            {
                break;
            }

            if (lines[idx].Trim() != "{")
            {
                throw new InvalidDataException($"Expected '{{' to start .trl block at line {idx + 1}, found '{lines[idx].Trim()}'.");
            }

            if (IsJsonBlock(lines, idx))
            {
                if (gpuJson is not null)
                {
                    throw new InvalidDataException($"Second JSON block at line {idx + 1} in .trl document.");
                }

                (gpuJson, idx) = ExtractJsonBlock(lines, idx, ".trl");
                continue;
            }

            (List<string> blockLines, int nextIdx) = ExtractBraceBlock(lines, idx, ".trl");
            idx = nextIdx;

            string materialPath = string.Empty;
            var props = new List<KeyValuePair<string, string>>();
            foreach (string rawLine in blockLines)
            {
                string trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                (string key, string val) = SplitKeyValue(trimmed);
                if (string.Equals(key, "material", StringComparison.OrdinalIgnoreCase))
                {
                    materialPath = Unquote(val);
                }
                else
                {
                    props.Add(new KeyValuePair<string, string>(key, val));
                }
            }

            trails.Add(new TrlTrailBlock(materialPath, props));
        }

        if (declaredCount.HasValue && declaredCount.Value != trails.Count)
        {
            throw new InvalidDataException(
                $".trl declared trail count ({declaredCount.Value}) does not match parsed block count ({trails.Count}).");
        }

        return new TrlDocument(version, trails, gpuJson);
    }

    /// <summary>Validates raw <c>.trl</c> bytes (UTF-16LE BOM+CRLF, count/version header, balanced blocks, material paths).</summary>
    public static VfxValidationResult ValidateTrl(ReadOnlySpan<byte> bytes, bool requireStrictEncoding = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var materials = new List<string>();

        string text = DecodeVfxText(bytes, ".trl", requireStrictEncoding, out List<string> encErrors);
        errors.AddRange(encErrors);

        try
        {
            TrlDocument doc = ParseTrlText(text);
            if (doc.Trails.Count == 0 && doc.GpuJson is null)
            {
                warnings.Add(".trl file contains zero trail blocks (it draws nothing).");
            }

            for (int i = 0; i < doc.Trails.Count; i++)
            {
                TrlTrailBlock trail = doc.Trails[i];
                if (string.IsNullOrWhiteSpace(trail.MaterialPath))
                {
                    warnings.Add($".trl block[{i}] does not specify a 'material' path.");
                }
                else
                {
                    materials.Add(trail.MaterialPath);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            errors.Add(ex.Message);
        }

        return new VfxValidationResult(errors.Count == 0, "trl", errors, warnings, materials);
    }

    /// <summary>Serializes a <see cref="TrlDocument"/> as strict PoE 3.29 UTF-16LE BOM + CRLF bytes.</summary>
    public static byte[] WriteTrl(TrlDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Version <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(doc), "TrlDocument.Version must be positive.");
        }

        var sb = new StringBuilder();
        sb.Append(doc.Trails.Count.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("version ").Append(doc.Version.ToString(CultureInfo.InvariantCulture)).Append("\r\n");

        foreach (TrlTrailBlock trail in doc.Trails)
        {
            sb.Append("{\r\n");
            if (!string.IsNullOrWhiteSpace(trail.MaterialPath))
            {
                sb.Append("\tmaterial \"").Append(trail.MaterialPath).Append("\"\r\n");
            }

            foreach (var (key, value) in trail.Properties)
            {
                if (string.IsNullOrEmpty(value))
                {
                    sb.Append('\t').Append(key).Append("\r\n");
                }
                else
                {
                    sb.Append('\t').Append(key).Append(' ').Append(value).Append("\r\n");
                }
            }

            sb.Append("}\r\n");
        }

        AppendGpuJson(sb, doc.GpuJson);
        return WriteUtf16LeWithBom(sb.ToString());
    }

    #endregion

    #region Shared Helpers

    /// <summary>Validates a <c>.pet</c>, <c>.epk</c>, or <c>.trl</c> file by extension.</summary>
    public static VfxValidationResult ValidateFile(string path, bool requireStrictEncoding = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        byte[] bytes = File.ReadAllBytes(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pet" => ValidatePet(bytes, requireStrictEncoding),
            ".epk" => ValidateEpk(bytes, requireStrictEncoding),
            ".trl" => ValidateTrl(bytes, requireStrictEncoding),
            string ext => throw new ArgumentException($"Unsupported VFX extension '{ext}' (expected .pet, .epk, or .trl).", nameof(path)),
        };
    }

    private static string DecodeVfxText(ReadOnlySpan<byte> bytes, string ext, bool requireStrictEncoding, out List<string> encodingErrors)
    {
        encodingErrors = [];
        if (bytes.Length == 0)
        {
            encodingErrors.Add($"{ext} file is empty.");
            return string.Empty;
        }

        bool hasUtf16Bom = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
        string decoded;
        if (hasUtf16Bom)
        {
            if ((bytes.Length & 1) != 0)
            {
                encodingErrors.Add($"{ext} UTF-16LE file has odd byte length ({bytes.Length}).");
                return string.Empty;
            }

            decoded = Encoding.Unicode.GetString(bytes[2..]);
        }
        else
        {
            if (requireStrictEncoding)
            {
                encodingErrors.Add($"{ext} must be UTF-16LE with BOM (0xFF 0xFE) per PoE 3.29 strict text encoding rules.");
            }

            decoded = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }

        return decoded;
    }

    private static int ParseVersionLine(string line, string ext)
    {
        string[] parts = line.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !parts[0].Equals("version", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0)
        {
            throw new InvalidDataException($"Invalid {ext} version header '{line.Trim()}'.");
        }

        return version;
    }

    // The game appends a JSON object ({"gpu_emitters": [...]}) to many .pet and .trl files; its first line is a key.
    private static bool IsJsonBlock(string[] lines, int openLineIndex)
    {
        int next = SkipBlankAndCommentLines(lines, openLineIndex + 1);
        return next < lines.Length && lines[next].TrimStart().StartsWith('"');
    }

    // Reads the JSON object that starts on lines[openLineIndex] ("{") by counting braces outside strings, and checks
    // that it parses. Returns the object's text (lines joined with LF) and the index of the line after it.
    private static (string Json, int NextIndex) ExtractJsonBlock(string[] lines, int openLineIndex, string ext)
    {
        var sb = new StringBuilder();
        int depth = 0;
        bool inString = false;
        for (int i = openLineIndex; i < lines.Length; i++)
        {
            string line = lines[i];
            for (int c = 0; c < line.Length; c++)
            {
                char ch = line[c];
                if (inString)
                {
                    if (ch == '\\')
                    {
                        c++;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                }
                else if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '{')
                {
                    depth++;
                }
                else if (ch == '}' && --depth == 0)
                {
                    if (line[(c + 1)..].Trim().Length > 0)
                    {
                        throw new InvalidDataException($"Text after the JSON block on line {i + 1} in {ext} document.");
                    }

                    string json = sb.Append(line, 0, c + 1).ToString();
                    try
                    {
                        using JsonDocument _ = JsonDocument.Parse(json, GameJsonOptions);
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException($"Malformed JSON block at line {openLineIndex + 1} in {ext} document: {ex.Message}", ex);
                    }

                    return (json, i + 1);
                }
            }

            sb.Append(line).Append('\n');
        }

        throw new InvalidDataException($"Unclosed JSON block starting at line {openLineIndex + 1} in {ext} document.");
    }

    private static void AppendGpuJson(StringBuilder sb, string? gpuJson)
    {
        if (!string.IsNullOrWhiteSpace(gpuJson))
        {
            sb.Append(NormalizeCrlf(gpuJson.Trim())).Append("\r\n");
        }
    }

    private static IEnumerable<string> QuotedTokens(string arguments)
    {
        int start = -1;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] != '"')
            {
                continue;
            }

            if (start < 0)
            {
                start = i + 1;
            }
            else
            {
                yield return arguments[start..i];
                start = -1;
            }
        }
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static int SkipBlankAndCommentLines(string[] lines, int start)
    {
        int i = start;
        while (i < lines.Length)
        {
            string t = lines[i].Trim();
            if (t.Length > 0 && !t.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }

            i++;
        }

        return i;
    }

    private static (List<string> Body, int NextIndex) ExtractBraceBlock(string[] lines, int openLineIndex, string ext)
    {
        var body = new List<string>();
        int depth = 0;
        for (int i = openLineIndex; i < lines.Length; i++)
        {
            string t = lines[i].Trim();
            if (t == "{")
            {
                depth++;
                if (depth > 1)
                {
                    body.Add(lines[i]);
                }
            }
            else if (t == "}")
            {
                depth--;
                if (depth == 0)
                {
                    return (body, i + 1);
                }

                body.Add(lines[i]);
            }
            else
            {
                body.Add(lines[i]);
            }
        }

        throw new InvalidDataException($"Unclosed '{{' block starting at line {openLineIndex + 1} in {ext} document.");
    }

    private static (string Key, string Value) SplitKeyValue(string line)
    {
        int sep = line.IndexOfAny([' ', '\t', '=']);
        if (sep < 0)
        {
            return (line, string.Empty);
        }

        string key = line[..sep].Trim();
        string rest = line[(sep + 1)..].Trim();
        if (rest.StartsWith('='))
        {
            rest = rest[1..].Trim();
        }

        return (key, rest);
    }

    private static string Unquote(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1]
            : trimmed;
    }

    private static object? ConvertJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out long l) ? l : el.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => JsonSerializer.Deserialize<object>(el.GetRawText()),
    };

    private static string NormalizeCrlf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static byte[] WriteUtf16LeWithBom(string text)
    {
        byte[] preamble = Utf16LeWithBom.GetPreamble();
        byte[] body = Utf16LeWithBom.GetBytes(text);
        byte[] output = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, output, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, output, preamble.Length, body.Length);
        return output;
    }

    #endregion
}
