// SPDX-License-Identifier: GPL-3.0-only

namespace WC4.AnimationStudio.Core;

public enum AnimationStudioStage
{
    Foundation = 0,
    RawPreservingRoundTrip = 1,
    ControlledEditing = 2,
    VisualEditor = 3,
}

public sealed record AnimationStudioCapabilities(
    bool CanInspectBile,
    bool CanRoundTripBileExact,
    bool CanCompareBile,
    bool CanPatchSingleField,
    bool CanValidateKnownFieldEdit,
    bool CanImportProject,
    bool CanManageProjectEditSet,
    bool CanCompileExistingBileOverlay,
    bool CanValidateBileCorpusCanonical,
    bool CanEvaluateProjectBuild,
    bool CanLoadProjectManifest,
    bool CanWriteProjectManifest,
    bool CanCloneExistingBilePrototype,
    bool CanWriteBile,
    bool CanEditAnimation,
    bool CanLaunchVisualEditor);

public sealed record AnimationStudioFoundationInfo(
    string ProductName,
    AnimationStudioStage Stage,
    string Status,
    AnimationStudioCapabilities Capabilities)
{
    public static AnimationStudioFoundationInfo Current { get; } = new(
        "WC4 Animation Studio",
        AnimationStudioStage.ControlledEditing,
        "ExistingBilePrototypeClone / OriginalGameValidationPending / NewBileBuildDisabled",
        new AnimationStudioCapabilities(
            CanInspectBile: true,
            CanRoundTripBileExact: true,
            CanCompareBile: true,
            CanPatchSingleField: true,
            CanValidateKnownFieldEdit: true,
            CanImportProject: true,
            CanManageProjectEditSet: true,
            CanCompileExistingBileOverlay: true,
            CanValidateBileCorpusCanonical: true,
            CanEvaluateProjectBuild: true,
            CanLoadProjectManifest: true,
            CanWriteProjectManifest: true,
            CanCloneExistingBilePrototype: true,
            CanWriteBile: false,
            CanEditAnimation: false,
            CanLaunchVisualEditor: true));
}

public sealed class AnimationStudioCapabilityException : InvalidOperationException
{
    public AnimationStudioCapabilityException(string capability, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        Capability = capability;
    }

    public string Capability { get; }
}
