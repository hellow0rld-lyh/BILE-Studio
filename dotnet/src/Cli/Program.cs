// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.Core;
using WC4.AnimationStudio.ProjectModel;

return AnimationStudioCli.Run(args, Console.Out, Console.Error);

public static class AnimationStudioCli
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        string command = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
        try
        {
            return command switch
            {
                "status" => ShowStatus(output),
                "sprite-api" when args.Length == 1 => SpriteApi(output),
                "sprite-edit" => SpriteEdit(args, output, error),
                "sprite-sample" => SpriteSample(args, output, error),
                "sprite-save" => SpriteSave(args, output, error),
                "sprite-import" => SpriteImport(args, output, error),
                "sprite-profile" => SpriteProfile(args, output, error),
                "sprite-pack-project" => SpritePackProject(args, output, error),
                "sprite-unpack-project" => SpriteUnpackProject(args, output, error),
                "sprite-atlas" => SpriteAtlas(args, output, error),
                "sprite-new" => SpriteNew(args, output, error),
                "sprite-verify-bundle" => SpriteVerifyBundle(args, output, error),
                "sprite-preflight" or "sprite-validate" or "sprite-plan" or "sprite-bin" or "sprite-zip" => SpriteAuthoring(command, args, output, error),
                "inspect" => Inspect(args, output, error),
                "roundtrip" => RoundTrip(args, output, error),
                "compare" => Compare(args, output, error),
                "validate-roundtrip" => ValidateRoundTrip(args, output, error),
                "inventory-unknowns" => InventoryUnknowns(args, output, error),
                "canonicalize-corpus" => CanonicalizeCorpus(args, output, error),
                "structured-rebuild-corpus" => StructuredRebuildCorpus(args, output, error),
                "clone-clip" => CloneClip(args, output, error),
                "redirect-clone-element" => RedirectCloneElement(args, output, error),
                "clone-redirect-element" => CloneAndRedirectElement(args, output, error),
                "patch-field" => PatchField(args, output, error),
                "import" => ImportProject(args, output, error),
                "plan-edit" => PlanProjectEdit(args, output, error),
                "build-existing" => BuildExistingBile(args, output, error),
                "build" => BuildProject(args, output, error),
                "validate-project" => ValidateProject(args, output, error),
                "help" or "--help" or "-h" => ShowHelp(output),
                _ => UnknownCommand(command, error),
            };
        }
        catch (AnimationStudioCapabilityException exception)
        {
            error.WriteLine($"{exception.Capability}: {exception.Message}");
            return 4;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or System.Xml.XmlException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private static int SpriteApi(TextWriter output)
    {
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = "WC4AnimationStudioCli/v1",
            projectSchema = "WC4SpriteTimelineAuthoring/v1",
            commands = new[] { "sprite-verify-bundle", "sprite-preflight", "sprite-validate", "sprite-plan", "sprite-bin", "sprite-zip", "sprite-edit", "sprite-new", "sprite-sample", "sprite-save", "sprite-import", "sprite-profile", "sprite-pack-project", "sprite-unpack-project", "sprite-atlas" },
            editCapabilities = new[] { "translate-world", "shift-keys", "transform-world", "paste-keys", "delete-keys" },
            nativeCompatibility = "Unknown",
            donorSha256 = DonorBackedSpriteTimelineResearchCompiler.DonorSha256,
            donorProfileSha256 = SpriteDonorProfile.ProfileSha256
        }));
        return 0;
    }

    private static SpriteTimelineAuthoringProject CreateSpriteProject(string xmlPath, string pngPath)
    {
        var xml = Path.GetFullPath(xmlPath); var png = Path.GetFullPath(pngPath);
        return new SpriteTimelineAuthoringProject { AtlasXml = xml, AtlasPng = png,
            AtlasXmlSha256 = SpriteTimelineResearchInput.Hash(SpriteTimelineResearchInput.ReadBoundedFile(xml, SpriteTimelineResearchInput.AtlasXmlByteLimit)),
            AtlasPngSha256 = SpriteTimelineResearchInput.Hash(SpriteTimelineResearchInput.ReadBoundedFile(png, SpriteTimelineResearchInput.PngByteLimit)), Actions = [] };
    }

    private static int SpritePackProject(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) { error.WriteLine("Usage: sprite-pack-project <project> <new.wc4anim.zip>"); return 1; }
        output.WriteLine(SpritePortableProject.Export(SpriteAuthoringService.Open(args[1]), args[2]));
        return 0;
    }

    private static int SpriteUnpackProject(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) { error.WriteLine("Usage: sprite-unpack-project <archive> <new-directory>"); return 1; }
        output.WriteLine(SpritePortableProject.Extract(args[1], args[2]));
        return 0;
    }

    private static int SpriteProfile(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) { error.WriteLine("Usage: sprite-profile <exact-donor.bin> <new-profile.json>"); return 1; }
        string hash = SpriteAuthoringService.ExportDonorProfile(args[1], args[2]);
        output.WriteLine(hash);
        return 0;
    }

    private static int SpriteAtlas(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length is < 5 or > 260 || args[2] is not ("add" or "replace") || (args[1] == "--new" && args[2] != "add"))
        { error.WriteLine("Usage: sprite-atlas <project|--new> <add|replace> <new-directory> <png> [png...]"); return 1; }
        output.WriteLine(SpriteAtlasAuthoring.CreateOrRepack(args[1] == "--new" ? null : SpriteAuthoringService.Open(args[1]),
            args[4..], args[2] == "replace", args[3]));
        return 0;
    }

    private static int SpriteNew(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4) { error.WriteLine("Usage: sprite-new <atlas.xml> <atlas.png> <new.wc4anim.json>"); return 1; }
        var project = CreateSpriteProject(args[1], args[2]);
        var (atlas, _, _) = SpriteAuthoringService.ReadVerifiedAtlas(project);
        SpriteEditCommands.AddAction(project, atlas);
        output.WriteLine(SpriteAuthoringService.Save(project, args[3]));
        return 0;
    }

    private static int SpriteSave(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) { error.WriteLine("Usage: sprite-save <project> <new.wc4anim.json>"); return 1; }
        var project = SpriteAuthoringService.Open(args[1]);
        _ = SpriteAuthoringService.Plan(project);
        output.WriteLine(SpriteAuthoringService.Save(project, args[2]));
        return 0;
    }

    private static int SpriteImport(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length < 6 || args.Length > 261)
        { error.WriteLine("Usage: sprite-import <source.bin> <atlas.xml> <atlas.png> <new.wc4anim.json> <clip> [clip...]"); return 1; }
        var project = CreateSpriteProject(args[2], args[3]);
        var (atlas, width, height) = SpriteAuthoringService.ReadVerifiedAtlas(project);
        byte[] bytes = File.ReadAllBytes(args[1]);
        var document = new BileRawImageReader().Read(bytes, args[1]).SemanticDocument;
        var actions = SpriteAuthoringService.ReadBileActions(document, atlas, args.Skip(5));
        project.Actions = SpriteTimelineAuthoringProject.FromResearchPlan(new(atlas, width, height, actions));
        _ = SpriteAuthoringService.Plan(project);
        if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(args[1]))) throw new InvalidDataException("Source changed.");
        output.WriteLine(SpriteAuthoringService.Save(project, args[4]));
        return 0;
    }

    private static int SpriteSample(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4 || !int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out int frame))
        { error.WriteLine("Usage: sprite-sample <project> <action> <frame>"); return 1; }
        output.WriteLine(System.Text.Encoding.UTF8.GetString(SpriteAuthoringService.SampleJson(
            SpriteAuthoringService.Open(args[1]), args[2], frame)));
        return 0;
    }

    private static int SpriteEdit(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4) { error.WriteLine("Usage: sprite-edit <project> <batch.json> <new.wc4anim.json>"); return 1; }
        var project = SpriteAuthoringBatch.Apply(SpriteAuthoringService.Open(args[1]), File.ReadAllText(args[2]));
        output.WriteLine(SpriteAuthoringService.Save(project, args[3]));
        return 0;
    }

    private static int SpriteVerifyBundle(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2) { error.WriteLine("Usage: sprite-verify-bundle <research.zip>"); return 1; }
        output.WriteLine(SpriteAuthoringService.VerifyBundle(args[1]));
        return 0;
    }

    private static int SpriteAuthoring(string command, string[] args, TextWriter output, TextWriter error)
    {
        int count = command is "sprite-validate" or "sprite-preflight" ? 2 : command == "sprite-plan" ? 3 : 4;
        if (args.Length != count)
        {
            error.WriteLine("Usage: sprite-validate <project> | sprite-plan <project> <new.json> | sprite-bin/sprite-zip <project> <exact-donor.bin> <new-output>");
            return 1;
        }
        var project = SpriteAuthoringService.Open(args[1]);
        if (command == "sprite-preflight") { output.WriteLine(SpriteAuthoringService.PreflightJson(project)); return 0; }
        if (command == "sprite-validate")
        {
            var p = SpriteAuthoringService.Plan(project);
            output.WriteLine($"Valid: {p.Actions.Count} actions, {p.Actions.Sum(a => a.Frames.Count)} frames; native compatibility Unknown.");
            return 0;
        }
        string hash = command switch
        {
            "sprite-plan" => SpriteAuthoringService.ExportPlan(project, args[2]),
            "sprite-bin" => SpriteAuthoringService.ExportBile(project, args[2], args[3]),
            _ => SpriteAuthoringService.ExportBundle(project, args[2], args[3])
        };
        output.WriteLine($"SHA-256: {hash}; experimental only, native compatibility Unknown.");
        return 0;
    }

    private static int ShowStatus(TextWriter output)
    {
        AnimationStudioFoundationInfo foundation = AnimationStudioFoundationInfo.Current;
        AnimationStudioCapabilities capabilities = foundation.Capabilities;
        output.WriteLine(foundation.ProductName);
        output.WriteLine($"Stage: {(int)foundation.Stage} ({foundation.Stage})");
        output.WriteLine($"Status: {foundation.Status}");
        output.WriteLine($"Inspect BILE: {capabilities.CanInspectBile}");
        output.WriteLine($"Exact no-op round-trip: {capabilities.CanRoundTripBileExact}");
        output.WriteLine($"Binary compare: {capabilities.CanCompareBile}");
        output.WriteLine($"Controlled single-field mutation: {capabilities.CanPatchSingleField}");
        output.WriteLine($"Known-field edit contract validation: {capabilities.CanValidateKnownFieldEdit}");
        output.WriteLine($"Project import/edit-set/overlay/build evaluation: {capabilities.CanImportProject}/{capabilities.CanManageProjectEditSet}/{capabilities.CanCompileExistingBileOverlay}/{capabilities.CanEvaluateProjectBuild}");
        output.WriteLine($"BILE corpus canonical validation: {capabilities.CanValidateBileCorpusCanonical}");
        output.WriteLine($"Project manifest read/write: {capabilities.CanLoadProjectManifest}/{capabilities.CanWriteProjectManifest}");
        output.WriteLine($"Existing-BILE prototype clone: {capabilities.CanCloneExistingBilePrototype}");
        output.WriteLine($"Semantic BILE build/edit: {capabilities.CanWriteBile}/{capabilities.CanEditAnimation}");
        output.WriteLine($"Visual editor: {capabilities.CanLaunchVisualEditor}");
        return 0;
    }

    private static int Inspect(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2)
        {
            error.WriteLine("Usage: wc4anim inspect <bile-path>");
            return 1;
        }

        BileInspectionSummary summary = new BileInspectionService().Inspect(args[1]);
        output.WriteLine($"Source: {summary.SourcePath}");
        output.WriteLine($"SHA-256: {summary.Sha256}");
        output.WriteLine($"Size: {summary.Size}");
        output.WriteLine($"Version/FPS: {summary.Version}/{summary.FramesPerSecond:R}");
        output.WriteLine($"Sections: {summary.SectionCount}");
        output.WriteLine($"Clips/Layers/Segments: {summary.ClipCount}/{summary.LayerCount}/{summary.KeySegmentCount}");
        output.WriteLine($"Children/Elements/Cycles: {summary.ChildReferenceCount}/{summary.ElementCount}/{summary.GraphCycleCount}");
        return 0;
    }

    private static int RoundTrip(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim roundtrip <input-bile> <output-bile>");
            return 1;
        }

        BileRoundTripResult result = new BileExactRoundTripService().RoundTrip(args[1], args[2]);
        WriteRoundTripResult(result, output);
        return result.ExactByteIdentity ? 0 : 3;
    }

    private static int Compare(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim compare <left-bile> <right-bile>");
            return 1;
        }

        BileBinaryComparison comparison = new BileExactRoundTripService().Compare(args[1], args[2]);
        output.WriteLine($"Left SHA-256: {comparison.LeftSha256}");
        output.WriteLine($"Right SHA-256: {comparison.RightSha256}");
        output.WriteLine($"Sizes: {comparison.LeftSize}/{comparison.RightSize}");
        output.WriteLine($"Exact byte identity: {comparison.ExactByteIdentity}");
        output.WriteLine($"Changed bytes: {comparison.ChangedByteCount}");
        output.WriteLine($"First changed offset: {comparison.FirstChangedOffset?.ToString() ?? "none"}");
        return comparison.ExactByteIdentity ? 0 : 3;
    }

    private static int ValidateRoundTrip(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2)
        {
            error.WriteLine("Usage: wc4anim validate-roundtrip <bile-path>");
            return 1;
        }

        BileRoundTripResult result = new BileExactRoundTripService().ValidateRoundTrip(args[1]);
        WriteRoundTripResult(result, output);
        output.WriteLine("Temporary output removed: True");
        return result.ExactByteIdentity ? 0 : 3;
    }

    private static void WriteRoundTripResult(BileRoundTripResult result, TextWriter output)
    {
        output.WriteLine($"Mode: {result.Mode}");
        output.WriteLine($"Input SHA-256: {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Size: {result.Size}");
        output.WriteLine($"Version/Sections/Records: {result.Version}/{result.SectionCount}/{result.RecordCount}");
        output.WriteLine($"Exact byte identity: {result.ExactByteIdentity}");
    }

    private static int InventoryUnknowns(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim inventory-unknowns <assets-root> <report-dir>");
            return 1;
        }

        BileUnknownFieldInventoryResult result = new BileUnknownFieldInventoryService().Generate(args[1], args[2]);
        output.WriteLine($"Source root: {result.SourceRootName}");
        output.WriteLine($"Binaries: {result.BinFileCount}");
        output.WriteLine($"Valid BILE/non-BILE: {result.ValidBileFileCount}/{result.NonBileFileCount}");
        output.WriteLine($"BELE/BMTI records: {result.ElementRecordCount}/{result.ClipRecordCount}");
        output.WriteLine($"Fixed section headers: {result.FixedSectionCount}");
        output.WriteLine($"Report directory: {result.ReportDirectory}");
        return 0;
    }

    private static int CanonicalizeCorpus(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim canonicalize-corpus <assets-root> <report-dir>");
            return 1;
        }

        BileCorpusCanonicalValidationResult result =
            new BileCorpusCanonicalValidationService().Generate(args[1], args[2]);
        output.WriteLine($"Source root: {result.SourceRootName}");
        output.WriteLine($"Binaries: {result.BinFileCount}");
        output.WriteLine($"Valid BILE/non-BILE: {result.ValidBileFileCount}/{result.NonBileFileCount}");
        output.WriteLine($"Canonical succeeded/failed: {result.CanonicalSucceeded}/{result.CanonicalFailed}");
        output.WriteLine($"Exact round-trip succeeded: {result.ExactRoundTripSucceeded}");
        output.WriteLine($"Recovered player succeeded: {result.RecoveredPlayerSucceeded}");
        output.WriteLine($"Corpus canonical SHA-256: {result.CorpusCanonicalSha256}");
        output.WriteLine($"Report directory: {result.ReportDirectory}");
        return result.CanonicalFailed == 0 ? 0 : 3;
    }

    private static int StructuredRebuildCorpus(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim structured-rebuild-corpus <assets-root> <report-dir>");
            return 1;
        }

        BileStructuredRebuildCorpusValidationResult result =
            new BileStructuredRebuildCorpusValidationService().Generate(args[1], args[2]);
        output.WriteLine($"Source root: {result.SourceRootName}");
        output.WriteLine($"Binaries: {result.BinFileCount}");
        output.WriteLine($"Valid BILE/non-BILE: {result.ValidBileFileCount}/{result.NonBileFileCount}");
        output.WriteLine($"Structured rebuild succeeded/failed: {result.RebuildSucceeded}/{result.RebuildFailed}");
        output.WriteLine($"Exact byte identity succeeded: {result.ExactByteIdentitySucceeded}");
        output.WriteLine($"Corpus canonical SHA-256: {result.CorpusCanonicalSha256}");
        output.WriteLine($"Report directory: {result.ReportDirectory}");
        return result.RebuildFailed == 0 ? 0 : 3;
    }

    private static int CloneClip(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 5)
        {
            error.WriteLine("Usage: wc4anim clone-clip <input-bile> <output-bile> <source-clip-index> <new-clip-name>");
            return 1;
        }

        BilePrototypeClipCloneResult result = new BilePrototypeClipCloneService().Clone(
            args[1],
            args[2],
            ParseInt32(args[3]),
            args[4]);
        output.WriteLine($"Source: [{result.SourceClipIndex}] {result.SourceClipName}");
        output.WriteLine($"Clone:  [{result.CloneClipIndex}] {result.CloneClipName}");
        output.WriteLine($"Input SHA-256:  {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Added layers/segments/children/elements: {result.AddedLayerCount}/{result.AddedKeySegmentCount}/{result.AddedChildReferenceCount}/{result.AddedElementCount}");
        output.WriteLine($"Original records preserved: {result.OriginalRecordsPreserved}");
        output.WriteLine($"Clone closure matches prototype: {result.CloneClosureMatchesPrototype}");
        output.WriteLine($"Recovered-player equivalent: {result.RecoveredPlayerEquivalent}");
        output.WriteLine($"Semantic fingerprint: {result.SourceFingerprint.Sha256}");
        output.WriteLine($"Appended string offset/bytes: {result.AppendedStringOffset}/{result.AppendedStringByteCount}");
        output.WriteLine($"Input/output size: {result.InputSize}/{result.OutputSize}");
        output.WriteLine($"Output state: {result.OutputValidationState}");
        output.WriteLine($"Original-game validation required: {result.RequiresOriginalGameValidation}");
        return 0;
    }

    private static int RedirectCloneElement(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 7)
        {
            error.WriteLine(
                "Usage: wc4anim redirect-clone-element <input-bile> <output-bile> <source-clip-index> <clone-clip-index> <target-clone-child-position> <replacement-source-child-position>");
            return 1;
        }

        BilePrototypeCloneElementRedirectResult result =
            new BilePrototypeCloneElementRedirectService().Redirect(
                args[1],
                args[2],
                ParseInt32(args[3]),
                ParseInt32(args[4]),
                ParseInt32(args[5]),
                ParseInt32(args[6]));
        output.WriteLine($"Source/clone clips: {result.SourceClipIndex}/{result.CloneClipIndex}");
        output.WriteLine($"Clone child/source replacement positions: {result.TargetCloneChildPosition}/{result.ReplacementSourceChildPosition}");
        output.WriteLine($"Target BXDI: {result.TargetChildReferenceIndex}");
        output.WriteLine($"Element redirect: {result.OriginalElementIndex} -> {result.ReplacementElementIndex}");
        output.WriteLine($"Input SHA-256:  {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Field file offset: 0x{result.FieldFileOffset:X}");
        output.WriteLine($"Actual changed offsets: {string.Join(',', result.ActualChangedOffsets.Select(value => $"0x{value:X}"))}");
        output.WriteLine($"Source closure preserved: {result.SourceClosurePreserved}");
        output.WriteLine($"Clone-only reference changed: {result.CloneOnlyReferenceChanged}");
        output.WriteLine($"Recovered-player effect: {result.RecoveredPlayerEffect}");
        output.WriteLine($"Output state: {result.OutputValidationState}");
        output.WriteLine($"Original-game validation required: {result.RequiresOriginalGameValidation}");
        return 0;
    }

    private static int CloneAndRedirectElement(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 7)
        {
            error.WriteLine(
                "Usage: wc4anim clone-redirect-element <input-bile> <output-bile> <source-clip-index> <clone-clip-index> <target-clone-child-position> <prototype-source-child-position>");
            return 1;
        }

        BilePrototypeElementCloneAndRedirectResult result =
            new BilePrototypeElementCloneAndRedirectService().CloneAndRedirect(
                args[1],
                args[2],
                ParseInt32(args[3]),
                ParseInt32(args[4]),
                ParseInt32(args[5]),
                ParseInt32(args[6]));
        output.WriteLine($"Source/clone clips: {result.SourceClipIndex}/{result.CloneClipIndex}");
        output.WriteLine($"Clone target/prototype source positions: {result.TargetCloneChildPosition}/{result.PrototypeSourceChildPosition}");
        output.WriteLine($"Target BXDI: {result.TargetChildReferenceIndex}");
        output.WriteLine($"Prototype/new BELE: {result.PrototypeElementIndex}/{result.NewElementIndex}");
        output.WriteLine($"Input SHA-256:  {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Input/output size: {result.InputSize}/{result.OutputSize}");
        output.WriteLine($"Added elements: {result.AddedElementCount}");
        output.WriteLine($"New element references: {result.NewElementReferenceCount}");
        output.WriteLine($"Original element prefix preserved: {result.OriginalElementPrefixPreserved}");
        output.WriteLine($"Source closure preserved: {result.SourceClosurePreserved}");
        output.WriteLine($"Clone-only reference changed: {result.CloneOnlyReferenceChanged}");
        output.WriteLine($"New element isolated: {result.NewElementIsolated}");
        output.WriteLine($"Prototype element exact clone: {result.PrototypeElementExactClone}");
        output.WriteLine($"Recovered player succeeded: {result.RecoveredPlayerSucceeded}");
        output.WriteLine($"Frame state preserved: {result.FrameStatePreserved}");
        output.WriteLine($"Sample cardinality preserved: {result.SampleCardinalityPreserved}");
        output.WriteLine($"Visual semantics preserved by exact clone: {result.VisualSemanticsPreservedByExactClone}");
        output.WriteLine($"Input clip graph hash: {result.InputPlayerFingerprints.ClipGraphHash}");
        output.WriteLine($"Output clip graph hash: {result.OutputPlayerFingerprints.ClipGraphHash}");
        output.WriteLine($"Input frame-state hash: {result.InputPlayerFingerprints.FrameStateHash}");
        output.WriteLine($"Output frame-state hash: {result.OutputPlayerFingerprints.FrameStateHash}");
        output.WriteLine($"Input part-state hash: {result.InputPlayerFingerprints.PartStateHash}");
        output.WriteLine($"Output part-state hash: {result.OutputPlayerFingerprints.PartStateHash}");
        output.WriteLine($"Input draw-command hash: {result.InputPlayerFingerprints.DrawCommandHash}");
        output.WriteLine($"Output draw-command hash: {result.OutputPlayerFingerprints.DrawCommandHash}");
        output.WriteLine($"Output state: {result.OutputValidationState}");
        output.WriteLine($"Original-game validation required: {result.RequiresOriginalGameValidation}");
        return 0;
    }

    private static int PatchField(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 9)
        {
            error.WriteLine(
                "Usage: wc4anim patch-field <input> <output> <section> <record-index> <field-offset> <width> <expected-old> <new>");
            return 1;
        }

        BileFieldMutationRequest request = new(
            args[3],
            ParseInt32(args[4]),
            ParseInt32(args[5]),
            ParseInt32(args[6]),
            ParseUInt32(args[7]),
            ParseUInt32(args[8]));
        BileFieldMutationResult result = new BileFieldMutationService().PatchField(args[1], args[2], request);
        output.WriteLine($"Input SHA-256: {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Field: {result.SectionName}[{result.RecordIndex}]+0x{result.FieldOffset:X} width={result.Width}");
        output.WriteLine($"Field file offset: 0x{result.FieldFileOffset:X}");
        output.WriteLine($"Old/New: 0x{result.OldValue:X8}/0x{result.NewValue:X8}");
        output.WriteLine($"Expected changed offsets: {string.Join(',', result.ExpectedChangedOffsets.Select(value => $"0x{value:X}"))}");
        output.WriteLine($"Actual changed offsets: {string.Join(',', result.ActualChangedOffsets.Select(value => $"0x{value:X}"))}");
        output.WriteLine($"Changed-byte set matches: {result.ChangedByteSetMatches}");
        output.WriteLine($"Structural validation: {result.StructuralValidationSucceeded}");
        output.WriteLine($"Recovered player effect: {result.RecoveredPlayerEffect}");
        WriteFingerprints("Original", result.OriginalPlayerFingerprints, output);
        WriteFingerprints("Mutated", result.MutatedPlayerFingerprints, output);
        return result.ChangedByteSetMatches && result.StructuralValidationSucceeded ? 0 : 3;
    }

    private static void WriteFingerprints(
        string prefix,
        BileRecoveredPlayerFingerprints fingerprints,
        TextWriter output)
    {
        output.WriteLine($"{prefix} player validation: {fingerprints.Succeeded}");
        output.WriteLine($"{prefix} clip graph hash: {fingerprints.ClipGraphHash}");
        output.WriteLine($"{prefix} frame-state hash: {fingerprints.FrameStateHash}");
        output.WriteLine($"{prefix} part-state hash: {fingerprints.PartStateHash}");
        output.WriteLine($"{prefix} draw-command hash: {fingerprints.DrawCommandHash}");
        output.WriteLine($"{prefix} diagnostic hash: {fingerprints.DiagnosticHash}");
        if (!string.IsNullOrWhiteSpace(fingerprints.FailureReason))
        {
            output.WriteLine($"{prefix} player failure: {fingerprints.FailureReason}");
        }
    }

    private static int ParseInt32(string value)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.Parse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static uint ParseUInt32(string value)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.Parse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return uint.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static int ImportProject(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim import <bile> <project-dir>");
            return 1;
        }

        BileProjectImportResult result = new BileProjectImportService().Import(args[1], args[2]);
        output.WriteLine($"Project directory: {result.ProjectDirectory}");
        output.WriteLine($"Source SHA-256: {result.SourceSha256}");
        output.WriteLine($"Origin: {result.Origin}");
        output.WriteLine($"Compile strategy: {result.CompileStrategy}");
        output.WriteLine($"Validation state: {result.ValidationState}");
        output.WriteLine($"Record identities: {result.RecordIdentityCount}");
        output.WriteLine($"Motion names: {result.MotionCount}");
        output.WriteLine($"Original payload copied: {result.OriginalPayloadCopied}");
        return 0;
    }

    private static int PlanProjectEdit(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length is not (6 or 7))
        {
            error.WriteLine(
                "Usage: wc4anim plan-edit <project-dir> <external-source> <kind> <record-index> <new> [affine-offset]");
            return 1;
        }

        if (!Enum.TryParse(args[3], ignoreCase: true, out ExistingBileEditKind kind))
        {
            error.WriteLine($"Unknown edit kind '{args[3]}'.");
            return 1;
        }

        int? affineOffset = args.Length == 7 ? ParseInt32(args[6]) : null;
        ProjectEditSetAppendResult result = new ProjectEditSetService().Append(
            args[1],
            args[2],
            kind,
            ParseInt32(args[4]),
            ParseUInt32(args[5]),
            affineOffset);
        output.WriteLine($"Operation ID: {result.Operation.OperationId}");
        output.WriteLine($"Kind: {result.Operation.Kind}");
        output.WriteLine($"Target: {result.Operation.SectionName}[{result.Operation.RecordIndex}]+0x{result.Operation.FieldOffset:X}");
        output.WriteLine($"Old/New: 0x{result.Operation.ExpectedOldValue:X8}/0x{result.Operation.NewValue:X8}");
        output.WriteLine($"Status: {result.Operation.Status}");
        output.WriteLine($"Edit operations: {result.EditOperationCount}");
        output.WriteLine($"Edit-set SHA-256: {result.EditSetSha256}");
        output.WriteLine($"Origin: {result.Origin}");
        output.WriteLine($"Compile strategy: {result.CompileStrategy}");
        output.WriteLine($"Validation state: {result.ValidationState}");
        return 0;
    }

    private static int BuildExistingBile(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4)
        {
            error.WriteLine("Usage: wc4anim build-existing <project-dir> <external-source> <output-bile>");
            return 1;
        }

        ExistingBileOverlayBuildResult result = new ExistingBileOverlayCompiler().Build(
            args[1],
            args[2],
            args[3]);
        output.WriteLine($"Input SHA-256: {result.InputSha256}");
        output.WriteLine($"Output SHA-256: {result.OutputSha256}");
        output.WriteLine($"Operations: {result.OperationCount}");
        output.WriteLine($"Expected changed offsets: {string.Join(',', result.ExpectedChangedOffsets.Select(value => $"0x{value:X}"))}");
        output.WriteLine($"Actual changed offsets: {string.Join(',', result.ActualChangedOffsets.Select(value => $"0x{value:X}"))}");
        output.WriteLine($"Changed-byte union matches: {result.ChangedByteUnionMatches}");
        output.WriteLine($"Structural validation: {result.StructuralValidationSucceeded}");
        output.WriteLine($"Recovered player effect: {result.RecoveredPlayerEffect}");
        output.WriteLine($"Output validation state: {result.OutputValidationState}");
        output.WriteLine($"Requires original-game validation: {result.RequiresOriginalGameValidation}");
        return result.ChangedByteUnionMatches && result.StructuralValidationSucceeded ? 0 : 3;
    }

    private static int BuildProject(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            error.WriteLine("Usage: wc4anim build <project-dir> <output-bile>");
            return 1;
        }

        string projectDirectory = Path.GetFullPath(args[1]);
        string manifestPath = Path.Combine(
            projectDirectory,
            AnimationStudioProjectLayout.ManifestFileName);
        AnimationStudioProjectManifest manifest = new AnimationStudioProjectManifestStore().Load(manifestPath);
        BileBuildRequest request = new(manifest, projectDirectory, args[2]);
        BileBuildEligibility eligibility = new BileCompilationGate().Evaluate(request);
        output.WriteLine($"Build status: {eligibility.Status}");
        output.WriteLine($"Origin: {eligibility.Origin}");
        output.WriteLine($"Compile strategy: {eligibility.CompileStrategy}");
        output.WriteLine($"Validation state: {eligibility.ValidationState}");
        output.WriteLine($"Record identity index validated: {eligibility.RecordIdentityIndexValidated}");
        output.WriteLine($"Project edit set validated: {eligibility.ProjectEditSetValidated}");
        output.WriteLine($"Original payload available in project: {eligibility.OriginalPayloadAvailableInProject}");
        error.WriteLine(eligibility.Reason);
        return eligibility.CanBuild ? 0 : 4;
    }

    private static int ValidateProject(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2)
        {
            error.WriteLine("Usage: wc4anim validate-project <project.json>");
            return 1;
        }

        AnimationStudioProjectManifest manifest = new AnimationStudioProjectManifestStore().Load(args[1]);
        output.WriteLine($"Valid project: {manifest.ProjectId}");
        output.WriteLine($"Display name: {manifest.DisplayName}");
        output.WriteLine($"Format version: {manifest.FormatVersion}");
        output.WriteLine($"Origin: {manifest.Origin}");
        output.WriteLine($"Compile strategy: {manifest.CompileStrategy}");
        output.WriteLine($"Validation state: {manifest.ValidationState}");
        output.WriteLine($"Record identities: {manifest.RecordIdentityCount}");
        output.WriteLine($"Motion entries: {manifest.Motions.Count}");
        return 0;
    }

    private static int ShowHelp(TextWriter output)
    {
        output.WriteLine("WC4 Animation Studio Stage 2 foundation");
        output.WriteLine("Commands:");
        output.WriteLine("  status");
        output.WriteLine("  sprite-api");
        output.WriteLine("  sprite-pack-project <project> <new.wc4anim.zip>");
        output.WriteLine("  sprite-unpack-project <archive> <new-directory>");
        output.WriteLine("  sprite-profile <exact-donor.bin> <new-profile.json>");
        output.WriteLine("  sprite-atlas <project|--new> <add|replace> <new-directory> <png> [png...]");
        output.WriteLine("  sprite-new <atlas.xml> <atlas.png> <new.wc4anim.json>");
        output.WriteLine("  sprite-edit <project> <batch.json> <new.wc4anim.json>");
        output.WriteLine("  sprite-sample <project> <action> <frame>");
        output.WriteLine("  sprite-save <project> <new.wc4anim.json>");
        output.WriteLine("  sprite-import <source.bin> <atlas.xml> <atlas.png> <new.wc4anim.json> <clip> [clip...]");
        output.WriteLine("  sprite-verify-bundle <research.zip>");
        output.WriteLine("  sprite-preflight <project>");
        output.WriteLine("  sprite-validate <project>");
        output.WriteLine("  sprite-plan <project> <new.json>");
        output.WriteLine("  sprite-bin <project> <exact-donor.bin> <new.bin>");
        output.WriteLine("  sprite-zip <project> <exact-donor.bin> <new.zip>");
        output.WriteLine("  inspect <bile-path>");
        output.WriteLine("  roundtrip <input-bile> <output-bile>");
        output.WriteLine("  compare <left-bile> <right-bile>");
        output.WriteLine("  validate-roundtrip <bile-path>");
        output.WriteLine("  inventory-unknowns <assets-root> <report-dir>");
        output.WriteLine("  canonicalize-corpus <assets-root> <report-dir>");
        output.WriteLine("  structured-rebuild-corpus <assets-root> <report-dir>");
        output.WriteLine("  clone-clip <input-bile> <output-bile> <source-clip-index> <new-clip-name>");
        output.WriteLine("  redirect-clone-element <input-bile> <output-bile> <source-clip-index> <clone-clip-index> <target-clone-child-position> <replacement-source-child-position>");
        output.WriteLine("  clone-redirect-element <input-bile> <output-bile> <source-clip-index> <clone-clip-index> <target-clone-child-position> <prototype-source-child-position>");
        output.WriteLine("  patch-field <input> <output> <section> <record-index> <field-offset> <width> <expected-old> <new>");
        output.WriteLine("  import <bile> <project-dir>");
        output.WriteLine("  plan-edit <project-dir> <external-source> <kind> <record-index> <new> [affine-offset]");
        output.WriteLine("  build-existing <project-dir> <external-source> <output-bile>");
        output.WriteLine("  build <project-dir> <output-bile>  (evaluation-only; fail-closed)");
        output.WriteLine("  validate-project <project.json>");
        return 0;
    }

    private static int UnknownCommand(string command, TextWriter error)
    {
        error.WriteLine($"Unknown command '{command}'. Use 'help'.");
        return 1;
    }
}
