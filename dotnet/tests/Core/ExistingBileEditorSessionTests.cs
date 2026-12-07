// SPDX-License-Identifier: GPL-3.0-only

using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.ProjectModel;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class ExistingBileEditorSessionTests
{
    [Fact]
    public void OpenExposesSectionsClipsTimelinePreviewAndConditionalFields()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);

            ExistingBileEditorSession session =
                new ExistingBileEditorSessionService().Open(projectPath, sourcePath);

            Assert.Equal(AnimationStudioProjectOrigin.ImportedOriginal, session.Snapshot.Origin);
            Assert.Equal(AnimationStudioCompileStrategy.PreserveExact, session.Snapshot.CompileStrategy);
            Assert.Equal(6, session.Snapshot.SectionCount);
            Assert.Equal(6, session.Snapshot.Sections.Length);
            Assert.Single(session.Snapshot.Clips);
            Assert.Equal("root", session.Snapshot.Clips[0].Name);
            Assert.Empty(session.Snapshot.Operations);

            var timeline = session.GetTimeline(0);
            Assert.Single(timeline);
            Assert.Equal(0, timeline[0].Frame);
            Assert.Single(timeline[0].Layers);
            Assert.Contains("children=1", timeline[0].Summary, StringComparison.Ordinal);

            var preview = session.PreviewFrame(0, 0);
            Assert.Equal(0, preview.State.CurrentFrame);
            Assert.Single(preview.Parts);
            Assert.Empty(preview.DrawCommands);
            Assert.Single(preview.Diagnostics);
            Assert.Equal("NULL_CHILD_CLIP", preview.Diagnostics[0].Code);

            var elementFields = session.GetEditableFields("BELE", 0);
            Assert.Equal(9, elementFields.Length);
            Assert.Contains(elementFields, field =>
                field.Kind == ExistingBileEditKind.BeleColour &&
                field.CurrentRawValue == 0xFFFFFFFFu);
            Assert.Contains(elementFields, field =>
                field.Kind == ExistingBileEditKind.BelePlaybackMode &&
                field.CurrentRawValue == 0u);

            var segmentFields = session.GetEditableFields("BMRF", 0);
            Assert.Single(segmentFields);
            Assert.Equal(ExistingBileEditKind.BmrfFrameMarker, segmentFields[0].Kind);

            var childFields = session.GetEditableFields("BXDI", 0);
            Assert.Equal(2, childFields.Length);
            Assert.Equal(0xFFFFFFFFu, childFields[1].CurrentRawValue);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PlanEditReloadAndBuildExistingCompleteTheEditorWorkflow()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            File.WriteAllBytes(sourcePath, RawBileRoundTripTests.CreateFixture());
            new BileProjectImportService().Import(sourcePath, projectPath);
            ExistingBileEditorSession session =
                new ExistingBileEditorSessionService().Open(projectPath, sourcePath);

            ProjectEditSetAppendResult planned = session.PlanEdit(
                ExistingBileEditKind.BeleColour,
                recordIndex: 0,
                newRawValue: 0x11223344u);

            Assert.Equal("edit-0001", planned.Operation.OperationId);
            ExistingBileEditorSession reloaded =
                new ExistingBileEditorSessionService().Open(projectPath, sourcePath);
            Assert.Equal(AnimationStudioProjectOrigin.ImportedModified, reloaded.Snapshot.Origin);
            Assert.Single(reloaded.Snapshot.Operations);

            ExistingBileOverlayBuildResult build = reloaded.BuildExisting(outputPath);
            Assert.True(build.ChangedByteUnionMatches);
            Assert.True(build.StructuralValidationSucceeded);
            Assert.Equal(1, build.OperationCount);
            Assert.True(build.RequiresOriginalGameValidation);
            Assert.True(File.Exists(outputPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void OpenRejectsWrongExternalSourceWithoutChangingProject()
    {
        string directory = CreateTemporaryDirectory();
        string sourcePath = Path.Combine(directory, "sample.bin");
        string wrongSourcePath = Path.Combine(directory, "wrong.bin");
        string projectPath = Path.Combine(directory, "sample-project");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            File.WriteAllBytes(sourcePath, fixture);
            BileProjectImportResult import = new BileProjectImportService().Import(sourcePath, projectPath);
            byte[] manifest = File.ReadAllBytes(import.ManifestPath);
            fixture = fixture.ToArray();
            fixture[36] ^= 1;
            File.WriteAllBytes(wrongSourcePath, fixture);

            Assert.Throws<InvalidDataException>(() =>
                new ExistingBileEditorSessionService().Open(projectPath, wrongSourcePath));

            Assert.Equal(manifest, File.ReadAllBytes(import.ManifestPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "wc4-animation-studio-editor-session-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
