// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using WC4.AnimationStudio.Compiler;
using Xunit;

namespace WC4.AnimationStudio.Tests;

public sealed class ExistingBileSafeEditContractTests
{
    [Fact]
    public void CatalogKeepsOnlyKnownInPlaceFieldsConditional()
    {
        var contracts = ExistingBileSafeEditContractCatalog.Contracts;

        Assert.Equal(11, contracts.Count);
        Assert.Equal(7, contracts.Values.Count(contract =>
            contract.Availability == ExistingBileEditAvailability.Conditional));
        Assert.Equal(4, contracts.Values.Count(contract =>
            contract.Availability == ExistingBileEditAvailability.NoGo));
        Assert.All(
            contracts.Values.Where(contract => contract.Availability == ExistingBileEditAvailability.Conditional),
            contract =>
            {
                Assert.Contains("Preserve every non-target byte", contract.UnknownFieldStrategy, StringComparison.Ordinal);
                Assert.Contains("Original game validation", contract.OriginalValidationRequirement, StringComparison.Ordinal);
                Assert.Contains("never overwrite", contract.FailureRollback, StringComparison.OrdinalIgnoreCase);
            });
        Assert.Equal(
            ExistingBileEditAvailability.NoGo,
            contracts[ExistingBileEditKind.StructuralCountAdjustment].Availability);
        Assert.Equal(
            ExistingBileEditAvailability.NoGo,
            contracts[ExistingBileEditKind.RecordInsertionOrDeletion].Availability);
        Assert.Equal(
            ExistingBileEditAvailability.NoGo,
            contracts[ExistingBileEditKind.StringPoolRewrite].Availability);
        Assert.Equal(
            ExistingBileEditAvailability.NoGo,
            contracts[ExistingBileEditKind.SectionReorder].Availability);
    }

    [Fact]
    public void AffinePlanRequiresFiniteFloatAndCanDriveTheSingleFieldHarness()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        string outputPath = Path.Combine(directory, "output.bin");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            BileRawImage image = new BileRawImageReader().Read(fixture, "fixture.bin");
            int bmtiOffset = image.SemanticDocument.Clips[0].FileOffset;
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.AsSpan(bmtiOffset + 0x18, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.AsSpan(bmtiOffset + 0x0C, 4), 0);
            File.WriteAllBytes(inputPath, fixture);

            ExistingBileEditPlan plan = new ExistingBileSafeEditPlanner().ValidateAndPlan(
                inputPath,
                ExistingBileEditKind.BeleAffineComponent,
                recordIndex: 0,
                newRawValue: 0x3F800000u,
                affineComponentOffset: 0x00);

            Assert.Equal("Conditional", plan.Status);
            Assert.True(plan.RepositoryValidationPassed);
            Assert.True(plan.RequiresOriginalGameValidation);
            Assert.NotNull(plan.MutationRequest);
            Assert.Equal("BELE", plan.MutationRequest.SectionName);
            Assert.Equal(0x00, plan.MutationRequest.FieldOffset);
            Assert.Equal(0x80000000u, plan.MutationRequest.ExpectedOldValue);
            Assert.Contains(plan.ValidationNotes, note => note.Contains("finite", StringComparison.OrdinalIgnoreCase));

            BileFieldMutationResult mutation = new BileFieldMutationService().PatchField(
                inputPath,
                outputPath,
                plan.MutationRequest);
            Assert.True(mutation.StructuralValidationSucceeded);
            Assert.True(mutation.ChangedByteSetMatches);
            Assert.Equal("ObservedEffectInRecoveredPlayer", mutation.RecoveredPlayerEffect);

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new ExistingBileSafeEditPlanner().ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BeleAffineComponent,
                    0,
                    0x7FC00000u,
                    affineComponentOffset: 0x04));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PlaybackModeAcceptsOnlyConfirmedModes()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());
            ExistingBileSafeEditPlanner planner = new();

            ExistingBileEditPlan plan = planner.ValidateAndPlan(
                inputPath,
                ExistingBileEditKind.BelePlaybackMode,
                0,
                newRawValue: 1);

            Assert.Equal(0x20, plan.MutationRequest!.FieldOffset);
            Assert.Equal(4, plan.MutationRequest.Width);
            Assert.Equal(0u, plan.MutationRequest.ExpectedOldValue);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                planner.ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BelePlaybackMode,
                    0,
                    newRawValue: 3));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InitialPhaseRequiresValidContextForEveryElementUse()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());

            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                new ExistingBileSafeEditPlanner().ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BeleInitialPhase,
                    0,
                    newRawValue: 1));

            Assert.Contains("null/static", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void FrameMarkerMustStayOrderedAndInsideTheOwningClip()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            byte[] fixture = RawBileRoundTripTests.CreateFixture();
            BileRawImage image = new BileRawImageReader().Read(fixture, "fixture.bin");
            int bmtiOffset = image.SemanticDocument.Clips[0].FileOffset;
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.AsSpan(bmtiOffset + 0x1C, 4), 3);
            File.WriteAllBytes(inputPath, fixture);
            ExistingBileSafeEditPlanner planner = new();

            ExistingBileEditPlan plan = planner.ValidateAndPlan(
                inputPath,
                ExistingBileEditKind.BmrfFrameMarker,
                0,
                newRawValue: 1);

            Assert.Equal("BMRF", plan.MutationRequest!.SectionName);
            Assert.Equal(0x00, plan.MutationRequest.FieldOffset);
            Assert.Equal(2, plan.MutationRequest.Width);
            Assert.Contains(plan.ValidationNotes, note => note.Contains("frame range", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() =>
                planner.ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BmrfFrameMarker,
                    0,
                    newRawValue: 3));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ChildClipEditRejectsCyclesAndElementEditRequiresExistingRecord()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());
            ExistingBileSafeEditPlanner planner = new();

            InvalidDataException cycle = Assert.Throws<InvalidDataException>(() =>
                planner.ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BxdiChildClipReference,
                    0,
                    newRawValue: 0));
            Assert.Contains("cycle", cycle.Message, StringComparison.OrdinalIgnoreCase);

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                planner.ValidateAndPlan(
                    inputPath,
                    ExistingBileEditKind.BxdiElementReference,
                    0,
                    newRawValue: 1));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StructuralOperationsReturnNoGoWithoutAMutationRequest()
    {
        string directory = CreateTemporaryDirectory();
        string inputPath = Path.Combine(directory, "input.bin");
        try
        {
            File.WriteAllBytes(inputPath, RawBileRoundTripTests.CreateFixture());

            foreach (ExistingBileEditKind kind in new[]
                     {
                         ExistingBileEditKind.StructuralCountAdjustment,
                         ExistingBileEditKind.RecordInsertionOrDeletion,
                         ExistingBileEditKind.StringPoolRewrite,
                         ExistingBileEditKind.SectionReorder,
                     })
            {
                ExistingBileEditPlan plan = new ExistingBileSafeEditPlanner().ValidateAndPlan(
                    inputPath,
                    kind,
                    recordIndex: 0,
                    newRawValue: 0);
                Assert.Equal("NoGo", plan.Status);
                Assert.False(plan.RepositoryValidationPassed);
                Assert.Null(plan.MutationRequest);
            }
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
            "wc4-animation-studio-safe-edit-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
