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
            Title = "选择 BILE Studio 工程目录",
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
            Title = "选择外部源 BILE",
            Filter = "BILE 文件 (*.bin)|*.bin|所有文件 (*.*)|*.*",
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
            Title = "为现有 BILE 候选选择新的输出路径",
            Filter = "BILE 文件 (*.bin)|*.bin|所有文件 (*.*)|*.*",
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
            string sourcePath = RequireText(SourcePathBox, "请先选择外部源 BILE。");
            OpenFolderDialog dialog = new()
            {
                Title = "选择新工程的上级目录",
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            string projectName = Path.GetFileNameWithoutExtension(sourcePath) + ".wc4anim";
            string projectDirectory = Path.Combine(dialog.FolderName, projectName);
            SetBusy(true, "正在导入工程（仅建立引用）…");
            BileProjectImportResult result = await Task.Run(() =>
                new BileProjectImportService().Import(sourcePath, projectDirectory));
            ProjectDirectoryBox.Text = result.ProjectDirectory;
            await OpenCurrentProjectAsync();
            StatusText.Text = $"已导入 {Path.GetFileName(result.SourcePath)}，未复制原始资源。";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("工程导入失败", exception);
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
            SetBusy(true, "正在打开工程并验证源文件身份…");
            await OpenCurrentProjectAsync();
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("打开工程失败", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task OpenCurrentProjectAsync(int? restoreClipIndex = null)
    {
        string projectDirectory = RequireText(ProjectDirectoryBox, "请选择工程目录。");
        string sourcePath = RequireText(SourcePathBox, "请选择哈希匹配的外部源 BILE。");
        ExistingBileEditorSession session = await Task.Run(() =>
            new ExistingBileEditorSessionService().Open(projectDirectory, sourcePath));
        ApplySession(session, restoreClipIndex);
        StatusText.Text = "已打开工程；已验证源文件、身份索引和编辑记录。";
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
            $"动作 {snapshot.ClipCount:N0} · 图层 {snapshot.LayerCount:N0} • " +
            $"关键片段 {snapshot.KeySegmentCount:N0} · 元素 {snapshot.ElementCount:N0}";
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
            $"区段 {section.Name}\n" +
            $"偏移=0x{section.Offset:X} 大小={section.Size} 头部={section.HeaderSize}\n" +
            $"数量={section.Count} 记录大小={section.RecordSize?.ToString() ?? "字符串池"}\n" +
            $"数据区=0x{section.PayloadOffset:X}+{section.PayloadSize}\n" +
            $"头部原值=0x{section.RawHeaderValue:X8}";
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
            $"动作片段 [{clip.Index}] {clip.Name}\n" +
            $"类型={(clip.IsStaticImage ? "静态" : "分层")} 帧数={clip.FrameCount} 图层={clip.LayerCount}\n" +
            $"片段={clip.TotalKeySegmentCount} 子引用={clip.TotalChildReferenceCount} 图集索引={clip.AtlasImageIndex}\n" +
            $"局部偏移=({clip.LocalOffsetX:R}, {clip.LocalOffsetY:R}) 文件偏移=0x{clip.FileOffset:X}\n" +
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
            ? "未选择动作片段"
            : $"第 {frame} / {_selectedClip.FrameCount - 1} 帧";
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
                $"动作={_selectedClip.Name}\r\n" +
                $"帧={sample.State.CurrentFrame}/{sample.State.FrameCount - 1}\r\n" +
                $"fps={sample.State.FramesPerSecond:R} 生效={sample.State.IsActive} 模式={sample.State.Mode}\r\n" +
                $"部件={sample.Parts.Length} 绘制命令={sample.DrawCommands.Length} 诊断={sample.Diagnostics.Length}\r\n" +
                "预览使用重建播放器和合成图集，仅用于查看帧状态，不代表原版纹理渲染。";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("帧预览失败", exception);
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
            ShowMessage("请先打开工程，再加载字段。");
            return;
        }

        try
        {
            string section = EditSectionCombo.SelectedItem?.ToString()
                             ?? throw new InvalidDataException("请选择可编辑的区段。");
            int recordIndex = ParseInt32(RecordIndexBox.Text, "记录索引");
            EditableFieldsGrid.ItemsSource = _session.GetEditableFields(section, recordIndex)
                .Select(field => new EditableFieldRow(field))
                .ToArray();
            StatusText.Text = $"已加载 {section}[{recordIndex}] 的受限字段。";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("字段加载失败", exception);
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
            ShowMessage("请先打开工程并选择一个可编辑字段。");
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
                $"已添加 {result.Operation.OperationId}；它仍是受限操作，需要原版游戏验证。";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("添加编辑操作失败", exception);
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
            ShowMessage("请先打开含修改记录的工程。");
            return;
        }

        try
        {
            string outputPath = RequireText(OutputPathBox, "请选择新的输出路径。");
            SetBusy(true, "正在应用编辑记录并执行最终校验…");
            ExistingBileOverlayBuildResult result = await Task.Run(() =>
                _session.BuildExisting(outputPath));
            BuildResultBox.Text =
                $"输入 SHA-256：{result.InputSha256}\r\n" +
                $"输出 SHA-256：{result.OutputSha256}\r\n" +
                $"操作数：{result.OperationCount}\r\n" +
                $"修改字节数：{result.ActualChangedOffsets.Length}\r\n" +
                $"实际改动位置与预期一致：{result.ChangedByteUnionMatches}\r\n" +
                $"结构校验：{result.StructuralValidationSucceeded}\r\n" +
                $"重建播放器效果：{result.RecoveredPlayerEffect}\r\n" +
                $"输出状态：{result.OutputValidationState}\r\n" +
                $"仍需原版游戏验证：{result.RequiresOriginalGameValidation}";
            StatusText.Text = "已生成候选 BILE（RepositoryValidated，仓库校验通过）。";
        }
        catch (Exception exception) when (IsUserFacing(exception))
        {
            ShowError("生成候选 BILE 失败", exception);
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
            throw new InvalidDataException($"{fieldName}须为带符号的十进制整数。");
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
                throw new InvalidDataException("原值不是有效的十六进制数。");
            }
        }
        else if (value.StartsWith("-", StringComparison.Ordinal))
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int signed))
            {
                throw new InvalidDataException("原值不是有效的有符号整数。");
            }

            parsed = unchecked((uint)signed);
        }
        else if (!uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
        {
            throw new InvalidDataException("原值不是有效的无符号整数。");
        }

        uint maximum = width switch
        {
            1 => byte.MaxValue,
            2 => ushort.MaxValue,
            4 => uint.MaxValue,
            _ => throw new InvalidDataException("不支持此字段宽度。"),
        };
        if (parsed > maximum)
        {
            throw new InvalidDataException($"原值超出 {width} 字节的可表示范围。");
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
        public string RecordSize => Model.RecordSize?.ToString(CultureInfo.InvariantCulture) ?? "字符串池";
    }

    private sealed record ClipRow(ExistingBileEditorClip Model)
    {
        public string DisplayName =>
            $"[{Model.Index}] {Model.Name}  ({(Model.IsStaticImage ? "静态" : $"{Model.FrameCount} 帧/{Model.LayerCount} 层")})";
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
