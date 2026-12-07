// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using WC4.AnimationStudio.Compiler;
using WC4.AnimationStudio.ProjectModel;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Editor;

public partial class MainWindow : Window
{
    private ExistingBileEditorSession? _session;
    private ExistingBileEditorClip? _selectedClip;
    private ExistingBileEditorEditableField? _selectedField;
    private IReadOnlyList<ClipRow> _allClipRows = [];
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        EditSectionCombo.ItemsSource = new[] { "BELE", "BMRF", "BXDI" };
        EditSectionCombo.SelectedIndex = 0;
    }

    private void OpenSpriteAuthoring_Click(object sender, RoutedEventArgs e)
    {
        new SpriteAuthoringWindow { Owner = this }.Show();
    }

    private void BrowseProject_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new()
        {
            Title = "Select an Animation Studio project directory",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
        {
            ProjectDirectoryBox.Text = dialog.FolderName;
        }
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "Select the external source BILE",
            Filter = "BILE binary (*.bin)|*.bin|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            SourcePathBox.Text = dialog.FileName;
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new()
        {
            Title = "Choose a new Existing-BILE output path",
            Filter = "BILE binary (*.bin)|*.bin|All files (*.*)|*.*",
            AddExtension = true,
            DefaultExt = ".bin",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputPathBox.Text = dialog.FileName;
        }
    }

    private async void ImportProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        try
        {
            string sourcePath = RequireText(SourcePathBox, "Select an external source BILE first.");
            OpenFolderDialog dialog = new()
            {
                Title = "Select the parent folder for the new Animation Studio project",
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            string projectName = Path.GetFileNameWithoutExtension(sourcePath) + ".wc4anim";
            string projectDirectory = Path.Combine(dialog.FolderName, projectName);
            SetBusy(true, "Importing reference-only project…");
            BileProjectImportResult result = await Task.Run(() =>
                new BileProjectImportService().Import(sourcePath, projectDirectory));
            ProjectDirectoryBox.Text = result.ProjectDirectory;
            await OpenCurrentProjectAsync();
            StatusText.Text = $"Imported {Path.GetFileName(result.SourcePath)} without copying original payload.";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Project import failed", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        try
        {
            SetBusy(true, "Opening project and validating all source identities…");
            await OpenCurrentProjectAsync();
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Project open failed", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task OpenCurrentProjectAsync(int? restoreClipIndex = null)
    {
        string projectDirectory = RequireText(ProjectDirectoryBox, "Select a project directory.");
        string sourcePath = RequireText(SourcePathBox, "Select the hash-matched external source BILE.");
        ExistingBileEditorSession session = await Task.Run(() =>
            new ExistingBileEditorSessionService().Open(projectDirectory, sourcePath));
        ApplySession(session, restoreClipIndex);
        StatusText.Text = "Project opened; source, identity index and edit set validated.";
    }

    private void ApplySession(ExistingBileEditorSession session, int? restoreClipIndex)
    {
        _session = session;
        ExistingBileEditorProjectSnapshot snapshot = session.Snapshot;
        ProjectSummaryText.Text =
            $"{snapshot.DisplayName}\n" +
            $"{snapshot.Origin} / {snapshot.CompileStrategy} / {snapshot.ValidationState}\n" +
            $"SHA-256 {snapshot.SourceSha256}";
        SectionsGrid.ItemsSource = snapshot.Sections.Select(section => new SectionRow(section)).ToArray();
        _allClipRows = snapshot.Clips.Select(clip => new ClipRow(clip)).ToArray();
        ApplyClipFilter();
        OperationsGrid.ItemsSource = snapshot.Operations.Select(operation => new OperationRow(operation)).ToArray();
        StatsText.Text =
            $"v{snapshot.Version} • {snapshot.FramesPerSecond:R} FPS • " +
            $"clips {snapshot.ClipCount:N0} • layers {snapshot.LayerCount:N0} • " +
            $"segments {snapshot.KeySegmentCount:N0} • elements {snapshot.ElementCount:N0}";
        BuildResultBox.Clear();
        EditableFieldsGrid.ItemsSource = null;
        _selectedField = null;
        FieldConstraintText.Text = string.Empty;
        NewRawValueBox.Clear();

        int targetClipIndex = restoreClipIndex ?? 0;
        ClipRow? row = _allClipRows.FirstOrDefault(item => item.Model.Index == targetClipIndex)
                       ?? _allClipRows.FirstOrDefault();
        if (row is not null)
        {
            ClipsList.SelectedItem = ClipsList.Items.Cast<ClipRow>()
                .FirstOrDefault(item => item.Model.Index == row.Model.Index);
        }
    }

    private void ClipSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyClipFilter();

    private void ApplyClipFilter()
    {
        string filter = ClipSearchBox.Text.Trim();
        IReadOnlyList<ClipRow> rows = string.IsNullOrEmpty(filter)
            ? _allClipRows
            : _allClipRows.Where(row =>
                row.Model.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Model.Index.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.Ordinal))
                .ToArray();
        ClipsList.ItemsSource = rows;
    }

    private void SectionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionsGrid.SelectedItem is not SectionRow row)
        {
            return;
        }

        ExistingBileEditorSection section = row.Model;
        SelectionDetailsText.Text =
            $"SECTION {section.Name}\n" +
            $"offset=0x{section.Offset:X} size={section.Size} header={section.HeaderSize}\n" +
            $"count={section.Count} recordSize={section.RecordSize?.ToString() ?? "string pool"}\n" +
            $"payload=0x{section.PayloadOffset:X}+{section.PayloadSize}\n" +
            $"rawHeader=0x{section.RawHeaderValue:X8}";
    }

    private void ClipsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is null || ClipsList.SelectedItem is not ClipRow row)
        {
            return;
        }

        _selectedClip = row.Model;
        ExistingBileEditorClip clip = row.Model;
        SelectionDetailsText.Text =
            $"CLIP [{clip.Index}] {clip.Name}\n" +
            $"kind={(clip.IsStaticImage ? "Static" : "Hierarchical")} frames={clip.FrameCount} layers={clip.LayerCount}\n" +
            $"segments={clip.TotalKeySegmentCount} children={clip.TotalChildReferenceCount} atlasIndex={clip.AtlasImageIndex}\n" +
            $"localOffset=({clip.LocalOffsetX:R}, {clip.LocalOffsetY:R}) fileOffset=0x{clip.FileOffset:X}\n" +
            $"raw10=0x{clip.Raw10:X8} raw14=0x{clip.Raw14:X8} raw30=0x{clip.Raw30:X8} raw34=0x{clip.Raw34:X8}";
        TimelineGrid.ItemsSource = _session.GetTimeline(clip.Index);
        FrameSlider.Maximum = Math.Max(0, clip.FrameCount - 1);
        FrameSlider.Value = 0;
        PreviewSelectedFrame();
    }

    private void TimelineGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TimelineGrid.SelectedItem is ExistingBileEditorTimelineFrame frame)
        {
            FrameSlider.Value = frame.Frame;
            PreviewSelectedFrame();
        }
    }

    private void FrameSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int frame = (int)Math.Round(FrameSlider.Value);
        FramePositionText.Text = _selectedClip is null
            ? "No clip"
            : $"Frame {frame} / {_selectedClip.FrameCount - 1}";
    }

    private void PreviewFrame_Click(object sender, RoutedEventArgs e) => PreviewSelectedFrame();

    private void PreviewSelectedFrame()
    {
        if (_session is null || _selectedClip is null)
        {
            return;
        }

        try
        {
            int frame = (int)Math.Round(FrameSlider.Value);
            AnimationSample sample = _session.PreviewFrame(_selectedClip.Index, frame);
            PartStatesGrid.ItemsSource = sample.Parts.Select(part => new PartRow(part)).ToArray();
            DrawCommandsGrid.ItemsSource = sample.DrawCommands.Select(command => new DrawRow(command)).ToArray();
            DiagnosticsGrid.ItemsSource = sample.Diagnostics;
            FrameSummaryBox.Text =
                $"clip={_selectedClip.Name}\r\n" +
                $"frame={sample.State.CurrentFrame}/{sample.State.FrameCount - 1}\r\n" +
                $"fps={sample.State.FramesPerSecond:R} active={sample.State.IsActive} mode={sample.State.Mode}\r\n" +
                $"parts={sample.Parts.Length} draws={sample.DrawCommands.Length} diagnostics={sample.Diagnostics.Length}\r\n" +
                "Preview uses the recovered player and a synthetic atlas; it is a state/canonical preview, not original texture rendering.";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Frame preview failed", exception);
        }
    }

    private void EditSectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        EditableFieldsGrid.ItemsSource = null;
        _selectedField = null;
        FieldConstraintText.Text = string.Empty;
        NewRawValueBox.Clear();
    }

    private void LoadFields_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            ShowMessage("Open a project before loading fields.");
            return;
        }

        try
        {
            string section = EditSectionCombo.SelectedItem?.ToString()
                             ?? throw new InvalidDataException("Select an editable section.");
            int recordIndex = ParseInt32(RecordIndexBox.Text, "record index");
            EditableFieldsGrid.ItemsSource = _session.GetEditableFields(section, recordIndex)
                .Select(field => new EditableFieldRow(field))
                .ToArray();
            StatusText.Text = $"Loaded Conditional fields for {section}[{recordIndex}].";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Field load failed", exception);
        }
    }

    private void EditableFieldsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditableFieldsGrid.SelectedItem is not EditableFieldRow row)
        {
            _selectedField = null;
            return;
        }

        _selectedField = row.Model;
        FieldConstraintText.Text = row.Model.InputConstraint;
        NewRawValueBox.Text = "0x" + row.Model.CurrentRawValue.ToString(
            $"X{row.Model.Width * 2}",
            CultureInfo.InvariantCulture);
    }

    private async void PlanEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (_session is null || _selectedField is null)
        {
            ShowMessage("Open a project and select an editable field first.");
            return;
        }

        try
        {
            ExistingBileEditorEditableField field = _selectedField;
            uint newValue = ParseRawValue(NewRawValueBox.Text, field.Width);
            int? restoreClipIndex = _selectedClip?.Index;
            SetBusy(true, $"Planning {field.Label} edit…");
            ProjectEditSetAppendResult result = await Task.Run(() =>
                _session.PlanEdit(
                    field.Kind,
                    field.RecordIndex,
                    newValue,
                    field.Kind == ExistingBileEditKind.BeleAffineComponent
                        ? field.FieldOffset
                        : null));
            await OpenCurrentProjectAsync(restoreClipIndex);
            StatusText.Text =
                $"Added {result.Operation.OperationId}; operation remains Conditional and requires original validation.";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Edit planning failed", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void BuildExisting_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        if (_session is null)
        {
            ShowMessage("Open a modified project before building.");
            return;
        }

        try
        {
            string outputPath = RequireText(OutputPathBox, "Choose a new output path.");
            SetBusy(true, "Building Existing-BILE overlay and running final gates…");
            ExistingBileOverlayBuildResult result = await Task.Run(() =>
                _session.BuildExisting(outputPath));
            BuildResultBox.Text =
                $"Input SHA-256:  {result.InputSha256}\r\n" +
                $"Output SHA-256: {result.OutputSha256}\r\n" +
                $"Operations: {result.OperationCount}\r\n" +
                $"Changed bytes: {result.ActualChangedOffsets.Length}\r\n" +
                $"Changed-byte union: {result.ChangedByteUnionMatches}\r\n" +
                $"Structural validation: {result.StructuralValidationSucceeded}\r\n" +
                $"Recovered player effect: {result.RecoveredPlayerEffect}\r\n" +
                $"Output state: {result.OutputValidationState}\r\n" +
                $"Original-game validation required: {result.RequiresOriginalGameValidation}";
            StatusText.Text = "RepositoryValidated Existing-BILE output published.";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("Existing-BILE build failed", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        Mouse.OverrideCursor = busy ? System.Windows.Input.Cursors.Wait : null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            StatusText.Text = status;
        }
    }

    private static string RequireText(TextBox box, string message)
    {
        string value = box.Text.Trim();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException(message)
            : value;
    }

    private static int ParseInt32(string text, string fieldName)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new InvalidDataException($"{fieldName} must be a signed decimal integer.");
        }

        return value;
    }

    private static uint ParseRawValue(string text, int width)
    {
        string value = text.Trim();
        uint parsed;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!uint.TryParse(value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed))
            {
                throw new InvalidDataException("Raw value is not valid hexadecimal.");
            }
        }
        else if (value.StartsWith("-", StringComparison.Ordinal))
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int signed))
            {
                throw new InvalidDataException("Raw value is not a valid signed integer.");
            }

            parsed = unchecked((uint)signed);
        }
        else if (!uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
        {
            throw new InvalidDataException("Raw value is not a valid unsigned integer.");
        }

        uint maximum = width switch
        {
            1 => byte.MaxValue,
            2 => ushort.MaxValue,
            4 => uint.MaxValue,
            _ => throw new InvalidDataException("Unsupported field width."),
        };
        if (parsed > maximum)
        {
            throw new InvalidDataException($"Raw value does not fit in {width} bytes.");
        }

        return parsed;
    }

    private static bool IsUserFacing(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException;

    private void ShowError(string title, Exception exception)
    {
        StatusText.Text = exception.Message;
        MessageBox.Show(this, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void ShowMessage(string message) =>
        MessageBox.Show(this, message, "BILE Studio", MessageBoxButton.OK, MessageBoxImage.Information);

    private sealed record SectionRow(ExistingBileEditorSection Model)
    {
        public string Name => Model.Name;
        public string OffsetHex => $"0x{Model.Offset:X}";
        public int Size => Model.Size;
        public uint Count => Model.Count;
        public string RecordSize => Model.RecordSize?.ToString(CultureInfo.InvariantCulture) ?? "pool";
    }

    private sealed record ClipRow(ExistingBileEditorClip Model)
    {
        public string DisplayName =>
            $"[{Model.Index}] {Model.Name}  ({(Model.IsStaticImage ? "static" : $"{Model.FrameCount}f/{Model.LayerCount}L")})";
    }

    private sealed record OperationRow(AnimationStudioProjectEditOperation Model)
    {
        public string OperationId => Model.OperationId;
        public AnimationStudioProjectEditKind Kind => Model.Kind;
        public string Target => $"{Model.SectionName}[{Model.RecordIndex}]+0x{Model.FieldOffset:X}";
        public string Status => Model.Status;
    }

    private sealed record EditableFieldRow(ExistingBileEditorEditableField Model)
    {
        public string Label => Model.Label;
        public string DisplayValue => Model.DisplayValue;
        public string OffsetHex => $"0x{Model.FieldOffset:X}";
        public string Status => Model.Status;
    }

    private sealed record PartRow(AnimationPartState Model)
    {
        public string PathText => string.Join('/', Model.Path);
        public string ParentClipName => Model.ParentClipName;
        public int LayerIndex => Model.LayerIndex;
        public int SegmentIndex => Model.SegmentIndex;
        public int ElementIndex => Model.ElementIndex;
        public string? ChildClipName => Model.ChildClipName;
        public int? ChildFrame => Model.ChildFrame;
    }

    private sealed record DrawRow(AnimationDrawCommand Model)
    {
        public int DrawIndex => Model.DrawIndex;
        public string ClipName => Model.ClipName;
        public string AtlasFrameName => Model.AtlasFrame.Name;
        public int ParentLayerIndex => Model.ParentLayerIndex;
        public int ParentSegmentIndex => Model.ParentSegmentIndex;
        public int ParentElementIndex => Model.ParentElementIndex;
    }
}
