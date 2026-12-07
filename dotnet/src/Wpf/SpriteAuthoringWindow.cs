// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using WC4.AnimationStudio.Compiler;
using WC4.Runtime.AnimationData;
using WC4.Runtime.AnimationPresentation;

namespace WC4.AnimationStudio.Editor;

public sealed partial class SpriteAuthoringWindow : Window
{
    private SpriteTimelineAuthoringProject _project = new();
    private TextureAtlas? _atlas;
    private BitmapSource? _texture;
    private int _width, _height, _action, _frame;
    private Guid? _selected;
    private string? _projectPath, _savedHash, _savedJson;
    private readonly SpriteEditHistory _history = new();
    private readonly Dictionary<(string, uint), BitmapSource> _bitmaps = new();
    private long _bitmapCacheBytes;
    private const long BitmapCacheBudget = 64L * 1024 * 1024;
    private bool _closed;

    private void ClearBitmapCache()
    {
        _bitmaps.Clear();
        _bitmapCacheBytes = 0;
    }

    private void ReleasePreviewResources()
    {
        _closed = true;
        Stop();
        _preview.ReleaseMouseCapture();
        _timeline.ReleaseMouseCapture();
        _preview.Children.Clear();
        _timeline.Children.Clear();
        _sprites.ItemsSource = null;
        _sprite.ItemsSource = null;
        ClearBitmapCache();
        _atlasChoices = [];
        _texture = null;
        _atlas = null;
        _history.Clear();
        _keyClipboard = null;
    }
    private bool _refresh, _drag, _dragChanged;
    private Point _dragStart;
    private int _dragMode;
    private (float X, float Y) _dragVector;
    private Rectangle? _playhead;
    private readonly ScrollViewer _timelineScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly HashSet<(Guid Layer, int Frame)> _selectedKeys = new();
    private string? _selectionAction, _clipboardAction;
    private List<(Guid Layer, SpriteKey Key)>? _keyClipboard;
    private int? _dragKeyFrom;
    private Guid? _dragKeyLayer;
    private SpriteChoice[] _atlasChoices = [];
    private sealed record SpriteChoice(string Name, BitmapSource Preview);
    private readonly CheckBox _onion = new() { Content = "洋葱皮" };
    private readonly ComboBox _ghostDepth = new() { ItemsSource = new[] { 1, 2, 3 }, SelectedIndex = 0, Width = 45 };
    private readonly ComboBox _previewSpeed = new() { ItemsSource = new[] { 12, 24, 48 }, SelectedIndex = 1, Width = 55 };
    private readonly CheckBox _loop = new() { Content = "循环", IsChecked = true };
    private int _rangeIn, _rangeOut;
    private SpriteAction? _rangeAction;
    private readonly TextBlock _rangeLabel = new() { Text = "0–0" };
    private SpritePose? _dragPose;
    private Affine2D _dragParent;
    private string? _dragSnapshot;
    private double _zoom = 2;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1d / 24) };
    private readonly ListBox _actions = new(), _layers = new(), _sprites = new(), _keys = new();
    private readonly TextBox _name = new(), _frames = new(), _layerName = new(), _colour = new();
    private readonly TextBox[] _values = Enumerable.Range(0, 8).Select(_ => new TextBox()).ToArray();
    private readonly ComboBox _donor = new(), _parent = new(), _sprite = new();
    private readonly CheckBox _drawEnabled = new() { Content = "绘制精灵（关闭仅保留锚点）" };
    private readonly CheckBox _visible = new() { Content = "显示子树" }, _linear = new() { Content = "向下一关键帧插值" };
    private readonly Slider _scrub = new() { Minimum = 0, Maximum = 0, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly Slider _zoomSlider = new() { Minimum = .25, Maximum = 8, Value = 2, Width = 130 };
    private readonly Canvas _preview = new() { Background = new SolidColorBrush(Color.FromRgb(35, 40, 48)), ClipToBounds = true };
    private readonly Canvas _timeline = new() { Background = new SolidColorBrush(Color.FromRgb(239, 242, 246)) };
    private readonly TextBlock _status = new() { Text = "Load or create an atlas to start.", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _frameLabel = new(), _atlasLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _play = new() { Content = "播放" };
    private SpriteAction? Action => _project.Actions.ElementAtOrDefault(_action);
    private SpriteLayer? Layer => Action?.Layers.FirstOrDefault(l => l.Id == _selected);
    private sealed record ParentItem(Guid? Id, string Name) { public override string ToString() => Name; }
    private sealed record KeyItem(int Frame, bool Linear) { public override string ToString() => $"Frame {Frame}  {(Linear ? "linear" : "hold")}"; }

    public SpriteAuthoringWindow()
    {
        Title = "BILE Studio — 通用精灵动画制作（实验性导出）";
        Width = 1440; Height = 900; MinWidth = 1050; MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel();
        Content = root;
        var top = new WrapPanel { Background = new SolidColorBrush(Color.FromRgb(224, 230, 238)), Margin = new Thickness(0, 0, 0, 3) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        Add(top, "从图集新建", NewAtlas); Add(top, "打包PNG", PackAtlas); Add(top, "增补/替换精灵", ExtendAtlas); Add(top, "核心图集编辑", CoreAtlasEdit); Add(top, "打开工程", OpenProject);
        Add(top, "重新定位图集", RelinkAtlas); Add(top, "打包工程", PackProject); Add(top, "解包工程", UnpackProject);
        Add(top, "导入计划", ImportPlan); Add(top, "导入BILE（只读）", ImportBile);
        Add(top, "保存", () => SaveProject(false)); Add(top, "另存为", () => SaveProject(true));
        Add(top, "撤销", Undo); Add(top, "重做", Redo);
        Add(top, "验证", ValidatePlan); Add(top, "原值审阅", ReviewOpaqueBindings); Add(top, "导出JSON", ExportPlan);
        Add(top, "提取模板配置", ExportDonorProfile); Add(top, "导出实验BIN", ExportBile); Add(top, "导出资源ZIP", ExportBundle); Add(top, "检查资源ZIP", VerifyBundle);
        var banner = new TextBlock { Text = "动画制作：24 FPS · 实验性BILE导出使用已资格化模板 · 原版游戏兼容性尚未验收",
            Background = new SolidColorBrush(Color.FromRgb(255, 242, 210)), Padding = new Thickness(8, 4, 8, 4) };
        DockPanel.SetDock(banner, Dock.Top); root.Children.Add(banner);
        DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(5) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(5) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(300) });
        root.Children.Add(grid);
        var left = new DockPanel { Margin = new Thickness(5) };
        grid.Children.Add(left);
        var controls = new StackPanel();
        DockPanel.SetDock(controls, Dock.Top); left.Children.Add(controls);
        controls.Children.Add(_atlasLabel);
        controls.Children.Add(Label("动作"));
        _actions.Height = 125; controls.Children.Add(_actions);
        var ab = new WrapPanel(); controls.Children.Add(ab);
        Add(ab, "+", AddAction); Add(ab, "复制", DuplicateAction); Add(ab, "删除", DeleteAction);
        controls.Children.Add(Label("名称 / 帧数 / 模板"));
        controls.Children.Add(_name);
        var props = new WrapPanel(); controls.Children.Add(props);
        _frames.Width = 70; props.Children.Add(_frames);
        _donor.ItemsSource = new[] { 148, 149, 150, 151 }; _donor.Width = 78; props.Children.Add(_donor);
        Add(props, "应用", ApplyAction);
        controls.Children.Add(Label("图层（从后到前）"));
        _layers.Height = 155; controls.Children.Add(_layers);
        var lb = new WrapPanel(); controls.Children.Add(lb);
        Add(lb, "+", AddLayer); Add(lb, "复制", DuplicateLayer); Add(lb, "删除", DeleteLayer);
        Add(lb, "下移", () => MoveLayer(-1)); Add(lb, "上移", () => MoveLayer(1));
        controls.Children.Add(Label("精灵图集（双击添加）"));
        left.Children.Add(_sprites);
        _sprites.SelectedValuePath = "Name";
        var thumbPanel = new FrameworkElementFactory(typeof(StackPanel));
        thumbPanel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var thumbImage = new FrameworkElementFactory(typeof(Image));
        thumbImage.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Preview"));
        thumbImage.SetValue(FrameworkElement.WidthProperty, 42d);
        thumbImage.SetValue(FrameworkElement.HeightProperty, 30d);
        thumbImage.SetValue(Image.StretchProperty, Stretch.Uniform);
        thumbPanel.AppendChild(thumbImage);
        var thumbText = new FrameworkElementFactory(typeof(TextBlock));
        thumbText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        thumbText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        thumbPanel.AppendChild(thumbText);
        _sprites.ItemTemplate = new DataTemplate { VisualTree = thumbPanel };
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(splitter, 1); grid.Children.Add(splitter);
        var middle = new Grid { Margin = new Thickness(4) };
        middle.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        middle.RowDefinitions.Add(new() { Height = GridLength.Auto });
        middle.RowDefinitions.Add(new() { Height = new GridLength(5) });
        middle.RowDefinitions.Add(new() { Height = new GridLength(210) });
        Grid.SetColumn(middle, 2); grid.Children.Add(middle);
        middle.Children.Add(_preview);
        var playback = new DockPanel();
        Grid.SetRow(playback, 1); middle.Children.Add(playback);
        DockPanel.SetDock(_play, Dock.Left); playback.Children.Add(_play);
        var prev = new Button { Content = "◀" }; prev.Click += (_, _) => SetFrame(_frame - 1);
        var next = new Button { Content = "▶" }; next.Click += (_, _) => SetFrame(_frame + 1);
        DockPanel.SetDock(prev, Dock.Left); playback.Children.Add(prev);
        DockPanel.SetDock(next, Dock.Left); playback.Children.Add(next);
        DockPanel.SetDock(_zoomSlider, Dock.Right); playback.Children.Add(_zoomSlider);
        DockPanel.SetDock(_frameLabel, Dock.Right); playback.Children.Add(_frameLabel);
        DockPanel.SetDock(_onion, Dock.Right); playback.Children.Add(_onion);
        _onion.Checked += (_, _) => Render(); _onion.Unchecked += (_, _) => Render();
        playback.Children.Add(_scrub);
        _ghostDepth.SelectionChanged += (_, _) => Render();
        _previewSpeed.SelectionChanged += (_, _) => _timer.Interval = TimeSpan.FromSeconds(1d / (_previewSpeed.SelectedItem is int fps ? fps : 24));
        _loop.ToolTip = "Loop preview only; export remains 24 FPS";
        _previewSpeed.ToolTip = "Preview FPS";
        _ghostDepth.ToolTip = "Adjacent ghost frames on each side";
        foreach (var control in new UIElement[] { _loop, _previewSpeed, _ghostDepth })
        { DockPanel.SetDock(control, Dock.Right); playback.Children.Insert(playback.Children.Count - 1, control); }
        var hsplit = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        Grid.SetRow(hsplit, 2); middle.Children.Add(hsplit);
        var timebox = new DockPanel();
        Grid.SetRow(timebox, 3); middle.Children.Add(timebox);
        var tb = new WrapPanel(); DockPanel.SetDock(tb, Dock.Top); timebox.Children.Add(tb);
        Add(tb, "设入点", () => SetPreviewRange(_frame, Math.Max(_frame, _rangeOut)));
        Add(tb, "设出点", () => SetPreviewRange(Math.Min(_rangeIn, _frame), _frame));
        Add(tb, "全范围", () => SetPreviewRange(0, (Action?.FrameCount ?? 1) - 1));
        tb.Children.Add(_rangeLabel);
        Add(tb, "插入帧", () => ChangeFrameCount(true)); Add(tb, "删除帧", () => ChangeFrameCount(false));
        Add(tb, "复制关键帧", CopySelectedKeys); Add(tb, "粘贴关键帧", PasteSelectedKeys);
        Add(tb, "删除所选关键帧", DeleteSelectedKeys);
        Add(tb, "清除多选", () => { _selectedKeys.Clear(); RenderTimeline(); });
        Add(tb, "复制姿势", CopyPose); Add(tb, "粘贴姿势", PastePose); Add(tb, "删除关键帧", DeleteKey);
        Add(tb, "关键帧左移", () => MoveKey(-1)); Add(tb, "关键帧右移", () => MoveKey(1));
        _timelineScroll.Content = _timeline;
        timebox.Children.Add(_timelineScroll);
        _timelineScroll.ScrollChanged += (_, e) => { if (e.HorizontalChange != 0 || e.VerticalChange != 0 || e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) RenderTimeline(); };
        var rsplit = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(rsplit, 3); grid.Children.Add(rsplit);
        var right = new StackPanel { Margin = new Thickness(5) };
        var rightScroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(rightScroll, 4); grid.Children.Add(rightScroll);
        right.Children.Add(Label("图层 / 父层"));
        right.Children.Add(_layerName); right.Children.Add(_parent);
        Add(right, "应用图层", ApplyLayer);
        right.Children.Add(Label("当前姿势 / 关键帧"));
        right.Children.Add(_sprite);
        var labels = new[] { "X", "Y", "Rotation °", "Scale X", "Scale Y", "Shear", "Pivot X", "Pivot Y" };
        for (int i = 0; i < labels.Length; i++) right.Children.Add(Field(labels[i], _values[i]));
        right.Children.Add(Field("RGBA hex", _colour));
        right.Children.Add(_visible); right.Children.Add(_drawEnabled); right.Children.Add(_linear);
        Add(right, "设置当前关键帧", SetKey);
        Add(right, "删除当前关键帧", DeleteKey);
        right.Children.Add(Label("图层关键帧")); _keys.Height = 160; right.Children.Add(_keys);
        right.Children.Add(new TextBlock { Text = "拖动精灵移动，Ctrl+拖动旋转，Shift+拖动缩放。黄色十字为锚点，圆形手柄旋转，方形手柄缩放。可在数值框精确修改，时间轴可拖动关键帧；插值对变换和颜色生效，精灵与可见性保持至下一关键帧。", TextWrapping = TextWrapping.Wrap });

        _actions.SelectionChanged += (_, _) => { if (!_refresh && _actions.SelectedIndex >= 0) { _action = _actions.SelectedIndex; _selected = null; _frame = 0; Refresh(); } };
        _layers.SelectionChanged += (_, _) => { if (!_refresh && _layers.SelectedIndex >= 0 && Action is { } a) { _selected = a.Layers[_layers.SelectedIndex].Id; RefreshPose(); Render(); } };
        _sprites.MouseDoubleClick += (_, _) => Run(AddLayer);
        _keys.SelectionChanged += (_, _) => { if (!_refresh && _keys.SelectedItem is KeyItem k) SetFrame(k.Frame); };
        _scrub.ValueChanged += (_, _) => { if (!_refresh) SetFrame((int)_scrub.Value); };
        _zoomSlider.ValueChanged += (_, _) => { _zoom = _zoomSlider.Value; Render(); };
        _preview.SizeChanged += (_, _) => Render();
        _preview.MouseLeftButtonDown += PreviewDown;
        _preview.MouseMove += PreviewMove;
        _preview.MouseLeftButtonUp += (_, _) => FinishDrag();
        _preview.LostMouseCapture += (_, _) => FinishDrag();
        _timeline.MouseLeftButtonDown += TimelineDown;
        _timeline.MouseLeftButtonUp += TimelineUp;
        _timeline.LostMouseCapture += (_, _) => { _dragKeyFrom = null; _dragKeyLayer = null; };
        _play.Click += (_, _) => { if (_timer.IsEnabled) Stop(); else if (Action is not null) StartPreview(); };
        _timer.Tick += (_, _) => AdvancePreview();
        Closing += (_, e) => { Stop(); if (!CanReplace()) e.Cancel = true; };
        Closed += (_, _) => ReleasePreviewResources();
        _preview.Focusable = true; _timeline.Focusable = true;
        PreviewKeyDown += (_, e) => {
            if ((_preview.IsKeyboardFocusWithin || _timeline.IsKeyboardFocusWithin) && Keyboard.Modifiers == ModifierKeys.None)
            {
                switch (e.Key)
                {
                    case Key.Space: if (_timer.IsEnabled) Stop(); else StartPreview(); e.Handled = true; return;
                    case Key.Left: Stop(); SetFrame(_frame - 1); e.Handled = true; return;
                    case Key.Right: Stop(); SetFrame(_frame + 1); e.Handled = true; return;
                    case Key.Home: Stop(); SetFrame(_rangeIn); e.Handled = true; return;
                    case Key.End: Stop(); SetFrame(_rangeOut); e.Handled = true; return;
                }
            }
            if (_timeline.IsKeyboardFocusWithin)
            {
                if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C) { Run(CopySelectedKeys); e.Handled = true; return; }
                if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V) { Run(PasteSelectedKeys); e.Handled = true; return; }
                if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Delete) { Run(DeleteSelectedKeys); e.Handled = true; return; }
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Run(Undo); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Run(Redo); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { Run(() => SaveProject(false)); e.Handled = true; } };
        Refresh();
    }

    private static TextBlock Label(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold };
    private static DockPanel Field(string text, TextBox box)
    {
        var panel = new DockPanel(); var label = new TextBlock { Text = text, Width = 91, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, Dock.Left); panel.Children.Add(label); panel.Children.Add(box); return panel;
    }
    private void Add(Panel p, string label, System.Action action)
    {
        var b = new Button { Content = label }; b.Click += (_, _) => Run(action); p.Children.Add(b);
    }
    private void Run(System.Action a)
    {
        try { Stop(); a(); }
        catch (Exception ex) { _status.Text = ex.Message; MessageBox.Show(this, ex.Message, "Animation Studio", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    private void SetPreviewRange(int start, int end)
    {
        if (Action is not { } a) return;
        _rangeIn = Math.Clamp(start, 0, a.FrameCount - 1);
        _rangeOut = Math.Clamp(end, _rangeIn, a.FrameCount - 1);
        _rangeLabel.Text = $"  {_rangeIn}–{_rangeOut}  ";
    }

    private void StartPreview()
    {
        if (Action is null) return;
        if (_frame < _rangeIn || _frame > _rangeOut) SetFrame(_rangeIn);
        _timer.Start(); _play.Content = "暂停";
    }

    private void AdvancePreview()
    {
        if (Action is null) { Stop(); return; }
        if (_frame >= _rangeOut && _loop.IsChecked != true) { Stop(); return; }
        SetFrame(_frame < _rangeIn || _frame >= _rangeOut ? _rangeIn : _frame + 1);
    }

    private void Stop() { _timer.Stop(); _play.Content = "播放"; }
    private bool CanReplace() => _atlas is null || _project.Serialize() == _savedJson ||
        MessageBox.Show(this, "Discard unsaved authoring changes?", "Unsaved project", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    private string? Choose(string filter, string title)
    {
        var d = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
        return d.ShowDialog(this) == true ? d.FileName : null;
    }
    private string? Target(string filter, string ext)
    {
        var d = new SaveFileDialog { Filter = filter, DefaultExt = ext, AddExtension = true, OverwritePrompt = false };
        return d.ShowDialog(this) == true ? d.FileName : null;
    }
    private void LoadAtlas(SpriteTimelineAuthoringProject p, bool verify)
    {
        byte[] xml = SpriteTimelineResearchInput.ReadBoundedFile(p.AtlasXml, SpriteTimelineResearchInput.AtlasXmlByteLimit),
            png = SpriteTimelineResearchInput.ReadBoundedFile(p.AtlasPng, SpriteTimelineResearchInput.PngByteLimit);
        var xh = SpriteTimelineResearchInput.Hash(xml); var ph = SpriteTimelineResearchInput.Hash(png);
        if (verify) Need(xh == p.AtlasXmlSha256 && ph == p.AtlasPngSha256, "Atlas source hashes do not match the project.");
        var (atlas, w, h) = SpriteTimelineResearchInput.ReadAtlas(xml, png, System.IO.Path.GetFileName(p.AtlasPng));
        // Use the same strict static RGBA8 decoder as shared core validation.
        // No second platform decoder receives unchecked source bytes.
        var pixels = SpriteTimelineResearchInput.DecodeSprite("atlas", png);
        Need(pixels.Width == w && pixels.Height == h, "Atlas dimensions changed.");
        var texture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels.Bgra32, checked(w * 4));
        texture.Freeze();
        if (!verify && p.Actions.Count == 1 && p.Actions[0].Layers.Count == 0)
        {
            string name = p.Actions[0].Name; int i = 2;
            while (atlas.FramesByName.ContainsKey(name + ".png")) name = "action_" + i++;
            p.Actions[0].Name = name;
        }
        p.Validate(atlas);
        p.AtlasXmlSha256 = xh; p.AtlasPngSha256 = ph;
        var choices = atlas.Frames.Select(f =>
        {
            var crop = new CroppedBitmap(texture, new Int32Rect(f.X, f.Y, f.Width, f.Height)); crop.Freeze();
            return new SpriteChoice(f.Name[..^4], crop);
        }).ToArray();
        Stop();
        _preview.Children.Clear();
        _atlas = atlas; _texture = texture; _width = w; _height = h;
        ClearBitmapCache(); _atlasChoices = choices;
    }
    private void Activate(SpriteTimelineAuthoringProject p, string? path = null, string? hash = null)
    {
        _selectedKeys.Clear(); _keyClipboard = null; _selectionAction = _clipboardAction = null;
        _project = p; _action = 0; _frame = 0; _selected = null; _history.Clear();
        _projectPath = path; _savedHash = hash; _savedJson = path is null ? null : p.Serialize();
        Refresh();
    }
    private void NewAtlas()
    {
        if (!CanReplace()) return;
        var xml = Choose("Atlas XML (*.xml)|*.xml", "Select atlas XML"); if (xml is null) return;
        var png = Choose("PNG (*.png)|*.png", "Select atlas texture"); if (png is null) return;
        var p = new SpriteTimelineAuthoringProject { AtlasXml = xml, AtlasPng = png, Actions = [new()] };
        LoadAtlas(p, false); Activate(p);
    }
    private void PackAtlas()
    {
        if (!CanReplace()) return;
        var d = new OpenFileDialog { Filter = "PNG (*.png)|*.png", Title = "Select independent sprite images", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        var path = Target("Atlas PNG (*.png)|*.png", ".png"); if (path is null) return;
        var xml = System.IO.Path.ChangeExtension(path, ".xml");
        SpriteAtlasPacker.Pack(d.FileNames, path, xml);
        var p = new SpriteTimelineAuthoringProject { AtlasXml = xml, AtlasPng = path, Actions = [new()] };
        LoadAtlas(p, false); Activate(p);
    }
    private void ExtendAtlas()
    {
        _ = Plan();
        var d = new OpenFileDialog { Filter = "PNG (*.png)|*.png", Title = "Select sprites to add or replace by name", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        bool replace = d.FileNames.Any(f => _atlas!.FramesByName.ContainsKey(System.IO.Path.GetFileNameWithoutExtension(f) + ".png"));
        if (replace && MessageBox.Show(this, "Replace existing sprite names in a new atlas? Original assets are preserved.", "Repack",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        string? png = Target("New atlas PNG (*.png)|*.png", ".png"); if (png is null) return;
        string xml = System.IO.Path.ChangeExtension(png, ".xml");
        var oldAtlas = _atlasChoices.ToDictionary(x => x.Name, x => x.Preview, StringComparer.Ordinal);
        SpriteAtlasPacker.Pack(d.FileNames, png, xml, oldAtlas, replace);
        _ = Plan();
        var p = SpriteTimelineAuthoringProject.Deserialize(_project.Serialize());
        p.AtlasXml = xml; p.AtlasPng = png;
        LoadAtlas(p, false);
        _project = p; _history.Clear(); Refresh();
        _status.Text = "New atlas saved; existing action/key identities preserved. Atlas changes start a new undo history.";
    }
    private void CoreAtlasEdit()
    {
        bool existing = _atlas is not null;
        if (existing) _ = Plan();
        var d = new OpenFileDialog { Filter = "RGBA8 PNG (*.png)|*.png", Title = "Select static RGBA8 sprites", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        bool replace = existing && d.FileNames.Any(f => _atlas!.FramesByName.ContainsKey(System.IO.Path.GetFileNameWithoutExtension(f) + ".png"));
        if (replace && MessageBox.Show(this, "Replace matching sprite names in a new independent atlas?", "Repack",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var parent = new OpenFolderDialog { Title = "Select parent for a new independent atlas project" };
        if (parent.ShowDialog(this) != true) return;
        string target = System.IO.Path.Combine(parent.FolderName, "atlas-project-" + Guid.NewGuid().ToString("N")[..12]);
        string path = SpriteAtlasAuthoring.CreateOrRepack(existing ? _project : null, d.FileNames, replace, target);
        var p = SpriteAuthoringService.Open(path);
        LoadAtlas(p, true); Activate(p, path, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(path)));
        _status.Text = "Shared core atlas project saved independently; original inputs preserved. New history.";
    }
    private void RelinkAtlas()
    {
        if (_atlas is null) throw new InvalidOperationException("Open a project first.");
        var p = SpriteTimelineAuthoringProject.Deserialize(_project.Serialize());
        if (!SelectAtlasFiles(p)) return;
        LoadAtlas(p, true); _project = p; _history.Clear(); Refresh();
        _status.Text = "Atlas relinked with matching hashes.";
    }
    private bool SelectAtlasFiles(SpriteTimelineAuthoringProject p)
    {
        string? xml = Choose("Atlas XML (*.xml)|*.xml", "Locate hash-matched atlas XML"); if (xml is null) return false;
        string? png = Choose("PNG (*.png)|*.png", "Locate hash-matched atlas PNG"); if (png is null) return false;
        p.AtlasXml = xml; p.AtlasPng = png; return true;
    }
    private void PackProject()
    {
        _ = Plan();
        var path = Target("Portable project (*.wc4anim.zip)|*.wc4anim.zip", ".wc4anim.zip");
        if (path is null) return;
        PackProjectTo(path);
    }
    private string PackProjectTo(string path)
    {
        var hash = SpritePortableProject.Export(_project, path);
        _status.Text = "Portable project SHA-256: " + hash;
        return hash;
    }
    private void UnpackProject()
    {
        if (!CanReplace()) return;
        var archive = Choose("Portable project (*.wc4anim.zip)|*.wc4anim.zip", "Open portable project");
        if (archive is null) return;
        Need(archive.EndsWith(".wc4anim.zip", StringComparison.OrdinalIgnoreCase), "Select a portable project archive.");
        var parent = new Microsoft.Win32.OpenFolderDialog { Title = "选择解包位置（将新建独立工程目录）" };
        if (parent.ShowDialog(this) != true) return;
        string stem = System.IO.Path.GetFileName(archive)[..^".wc4anim.zip".Length];
        string folder = System.IO.Path.Combine(parent.FolderName, stem + "-project");
        Need(!Directory.Exists(folder) && !File.Exists(folder), "Project folder already exists. Select another parent directory.");
        UnpackProjectFrom(archive, folder);
    }
    private void UnpackProjectFrom(string archive, string folder)
    {
        var path = SpritePortableProject.Extract(archive, folder);
        var p = SpriteAuthoringService.Open(path);
        LoadAtlas(p, true); Activate(p, path, SpriteTimelineResearchInput.Hash(File.ReadAllBytes(path)));
        _status.Text = "Extracted portable project: " + path;
    }
    private void OpenProject()
    {
        if (!CanReplace()) return;
        string? path = Choose("Authoring project (*.wc4anim.json)|*.wc4anim.json", "打开工程"); if (path is null) return;
        byte[] bytes = SpriteTimelineResearchInput.ReadBoundedFile(path, SpriteTimelineResearchInput.ProjectByteLimit);
        var p = SpriteTimelineAuthoringProject.Deserialize(new UTF8Encoding(false, true).GetString(bytes));
        bool relink = !File.Exists(p.AtlasXml) || !File.Exists(p.AtlasPng);
        if (relink && !SelectAtlasFiles(p)) return;
        LoadAtlas(p, true); Activate(p, path, SpriteTimelineResearchInput.Hash(bytes));
        if (relink) _savedJson = null;
    }
    private void ImportPlan()
    {
        if (_atlas is null) throw new InvalidOperationException("Load the matching atlas first.");
        if (!CanReplace()) return;
        string? path = Choose("Research plan (*.json)|*.json", "Import a research plan"); if (path is null) return;
        var plan = SpriteTimelineResearchInput.ReadPlan(
            SpriteTimelineResearchInput.ReadBoundedFile(path, SpriteTimelineResearchInput.ProjectByteLimit),
            SpriteTimelineResearchInput.ReadBoundedFile(_project.AtlasXml, SpriteTimelineResearchInput.AtlasXmlByteLimit),
            SpriteTimelineResearchInput.ReadBoundedFile(_project.AtlasPng, SpriteTimelineResearchInput.PngByteLimit),
            System.IO.Path.GetFileName(_project.AtlasPng));
        var p = SpriteTimelineAuthoringProject.Deserialize(_project.Serialize());
        p.Actions = SpriteTimelineAuthoringProject.FromResearchPlan(plan);
        p.Validate(_atlas); Activate(p);
        _status.Text = "Imported flat draw slots. Native structure is not preserved; original input is unchanged.";
    }
    private void ImportBile()
    {
        if (_atlas is null) throw new InvalidOperationException("Load matching atlas first.");
        if (!CanReplace()) return;
        var path = Choose("BILE (*.bin)|*.bin", "Read external BILE"); if (path is null) return;
        var doc = new BileRawImageReader().Read(File.ReadAllBytes(path), path).SemanticDocument;
        Need(doc.FramesPerSecond == 24, "Only 24 FPS BILE import is currently qualified.");
        var choices = doc.Clips.Where(c => !c.IsStaticImage).Select(c => c.Name).ToArray();
        var list = new ListBox { ItemsSource = choices, SelectionMode = SelectionMode.Extended };
        var dialog = new Window { Owner = this, Title = "Choose clips to flatten into editable sprite layers", Width = 520, Height = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel(); var ok = new Button { Content = "Import selected", IsDefault = true };
        ok.Click += (_, _) => { if (list.SelectedItems.Count > 0) dialog.DialogResult = true; };
        DockPanel.SetDock(ok, Dock.Bottom); panel.Children.Add(ok); panel.Children.Add(list); dialog.Content = panel;
        if (dialog.ShowDialog() != true) return;
        var actions = ReadBileActions(doc, _atlas, list.SelectedItems.Cast<string>());
        var p = SpriteTimelineAuthoringProject.Deserialize(_project.Serialize());
        p.Actions = SpriteTimelineAuthoringProject.FromResearchPlan(new(_atlas, _width, _height, actions));
        p.Validate(_atlas); Activate(p);
        _status.Text = "Imported recovered draw streams into flat editable slots; not a lossless structural edit.";
    }
    private static List<ResearchSpriteAction> ReadBileActions(BileDocument doc, TextureAtlas atlas, IEnumerable<string> names) =>
        SpriteAuthoringService.ReadBileActions(doc, atlas, names);
    private void SaveProject(bool asNew)
    {
        Need(_atlas is not null, "Load an atlas first."); _project.Validate(_atlas!);
        string? path = asNew || _projectPath is null ? Target("Authoring project (*.wc4anim.json)|*.wc4anim.json", ".wc4anim.json") : _projectPath;
        if (path is null) return;
        SaveProjectTo(path, asNew);
    }
    private void SaveProjectTo(string path, bool asNew)
    {
        string? expected = !asNew && _projectPath is not null &&
            System.IO.Path.GetFullPath(path) == System.IO.Path.GetFullPath(_projectPath) ? _savedHash : null;
        string hash = SpriteAuthoringService.Save(_project, path, expected);
        _projectPath = path; _savedHash = hash; _savedJson = _project.Serialize();
        _status.Text = "Saved authoring project " + path;
    }
    private static void WriteNew(string path, byte[] data)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(data); file.Flush(true);
    }
    private ResearchSpriteTimeline Plan() => SpriteAuthoringService.Plan(_project);
    private void ValidatePlan()
    {
        using var report = System.Text.Json.JsonDocument.Parse(SpriteAuthoringService.PreflightJson(_project));
        var root = report.RootElement;
        var lines = root.GetProperty("actions").EnumerateArray().Select(a =>
            $"{a.GetProperty("name").GetString()}: {a.GetProperty("frames").GetInt32()} frames, {a.GetProperty("draws").GetInt32()} draws, {a.GetProperty("emptyFrames").GetInt32()} empty frames");
        var text = "Authoring validation passed. Native compatibility Unknown.\n\n" + string.Join("\n", lines);
        _status.Text = $"Valid plan: {root.GetProperty("actions").GetArrayLength()} actions; native compatibility Unknown.";
        var dialog = new Window { Title = "Project preflight", Owner = this, Width = 650, Height = 420,
            Content = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        dialog.ShowDialog();
    }
    private OpaqueBindingReviewWindow CreateOpaqueBindingReview()
    {
        Stop();
        return new OpaqueBindingReviewWindow(_project) { Owner = this };
    }

    private void ReviewOpaqueBindings()
    {
        CreateOpaqueBindingReview().ShowDialog();
    }

    private void ExportPlan()
    {
        var p = Plan(); var path = Target("Research plan (*.json)|*.json", ".json"); if (path is null) return;
        Need(path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "Use .json.");
        ExportPlanTo(p, path);
        _status.Text = "Research plan exported. No native binary written.";
    }
    private void ExportPlanTo(ResearchSpriteTimeline p, string path) => SpriteAuthoringService.ExportPlan(_project, path);
    private void ExportDonorProfile()
    {
        var donor = Choose("Exact qualified donor (*.bin)|*.bin", "Select exact qualified donor"); if (donor is null) return;
        var path = Target("External donor profile (*.json)|*.json", ".json"); if (path is null) return;
        if (MessageBox.Show(this, "Extract an external original-derived qualified profile? Keep it private; it is not a generic format or native qualification.",
            "Research profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _status.Text = "External profile exported: " + SpriteAuthoringService.ExportDonorProfile(donor, path);
    }
    private void ExportBile()
    {
        var p = Plan(); var donor = Choose("Qualified donor BIN or profile JSON (*.bin;*.json)|*.bin;*.json", "Select exact qualified external 1.31 donor or extracted profile"); if (donor is null) return;
        var path = Target("New research BILE (*.bin)|*.bin", ".bin"); if (path is null) return;
        Need(path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && !File.Exists(path), "Choose a new .bin target.");
        if (MessageBox.Show(this, "Export experimental donor-backed BILE? This is not original-game validated.", "Research export",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var hash = ExportBileTo(p, donor, path);
        _status.Text = "Experimental BILE exported: " + hash;
    }
    private string ExportBileTo(ResearchSpriteTimeline p, string donor, string path) =>
        SpriteAuthoringService.ExportBile(_project, donor, path);
    private void VerifyBundle()
    {
        var path = Choose("Research bundle (*.zip)|*.zip", "Select existing research resource bundle");
        if (path is null) return;
        string report = SpriteAuthoringService.VerifyBundle(path);
        _status.Text = "Bundle integrity passed; native compatibility Unknown.";
        MessageBox.Show(this, report, "Bundle integrity", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private void ExportBundle()
    {
        var p = Plan(); string? donor = Choose("Qualified donor BIN or profile JSON (*.bin;*.json)|*.bin;*.json", "Select exact qualified external donor or extracted profile"); if (donor is null) return;
        string? path = Target("Research resource ZIP (*.zip)|*.zip", ".zip"); if (path is null) return;
        if (MessageBox.Show(this, "Export PNG, XML, BILE and plan as a research resource bundle? No game integration is performed.",
            "Research bundle", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        string hash = ExportBundleTo(p, donor, path);
        _ = SpriteAuthoringService.VerifyBundle(path);
        _status.Text = "Resource ZIP integrity passed (native Unknown): " + hash;
    }
    private string ExportBundleTo(ResearchSpriteTimeline p, string donor, string path) =>
        SpriteAuthoringService.ExportBundle(_project, donor, path);
    private void Change(System.Action edit)
    {
        Need(_atlas is not null, "Load an atlas first.");
        var old = _project.Serialize();
        try { edit(); _project.Validate(_atlas!); }
        catch { _project = SpriteTimelineAuthoringProject.Deserialize(old); Refresh(); throw; }
        _history.Record(old, _project);
        Refresh();
    }
    private void Undo()
    {
        _project = _history.Undo(_project); Refresh();
    }
    private void Redo()
    {
        _project = _history.Redo(_project); Refresh();
    }
    private void AddAction() => Change(() => { SpriteEditCommands.AddAction(_project, _atlas!); _action = _project.Actions.Count - 1; _frame = 0; _selected = null; });
    private void DuplicateAction()
    {
        if (Action is not { } a) return;
        Change(() => { SpriteEditCommands.DuplicateAction(_project, _atlas!, a); _action = _project.Actions.Count - 1; _selected = null; });
    }
    private void DeleteAction()
    {
        if (Action is not { } a) return;
        Change(() => { SpriteEditCommands.DeleteAction(_project, a); _action = Math.Max(0, _action - 1); _selected = null; });
    }
    private void ApplyAction()
    {
        if (Action is not { } a) return;
        Change(() => { a.Name = _name.Text.Trim(); a.FrameCount = int.Parse(_frames.Text, CultureInfo.InvariantCulture);
            a.RootDonorIndex = (int)(_donor.SelectedItem ?? 148); });
    }
    private void AddLayer()
    {
        if (Action is not { } a || _atlas is null) return;
        string sprite = (_sprites.SelectedValue as string ?? _atlas.Frames[0].Name[..^4]);
        Change(() => { _selected = SpriteEditCommands.AddLayer(a, sprite, _frame).Id; });
    }
    private void DuplicateLayer()
    {
        if (Action is not { } a || Layer is not { } l) return;
        Change(() => { _selected = SpriteEditCommands.DuplicateLayer(a, l).Id; });
    }
    private void DeleteLayer()
    {
        if (Action is not { } a || Layer is not { } l) return;
        Change(() => { SpriteEditCommands.DeleteLayer(a, l); _selected = null; });
    }
    private void MoveLayer(int delta)
    {
        if (Action is not { } a || Layer is not { } l) return;
        Change(() => SpriteEditCommands.MoveLayer(a, l, delta));
    }
    private void ApplyLayer()
    {
        if (Layer is not { } l) return;
        Change(() => { l.Name = _layerName.Text.Trim(); l.ParentId = (_parent.SelectedItem as ParentItem)?.Id; });
    }
    private SpritePose ReadPose()
    {
        float V(int i) => float.Parse(_values[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture);
        string hex = _colour.Text.Trim().TrimStart('#');
        Need(hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _), "Enter 8 hexadecimal RGBA digits.");
        uint rgba = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        uint packed = (rgba >> 24) | ((rgba >> 8) & 0xff00) | ((rgba << 8) & 0xff0000) | (rgba << 24);
        return new(_sprite.SelectedItem as string ?? throw new InvalidDataException("Choose a sprite."), V(0), V(1), V(2), V(3), V(4),
            packed, _visible.IsChecked == true, V(5),
            Layer is { } layer ? SpriteTimelineAuthoringProject.PoseAt(layer, _frame)?.ImportedBasis : null, V(6), V(7), _drawEnabled.IsChecked == true);
    }
    private void SetKey()
    {
        if (Layer is not { } l) return;
        var pose = ReadPose(); Change(() => SpriteTimelineAuthoringProject.SetKey(l, new(_frame, pose, _linear.IsChecked == true)));
    }
    private void DeleteKey()
    {
        if (Layer is not { } l) return;
        Change(() => { SpriteEditCommands.DeleteKey(l, _frame); });
    }
    private void MoveKey(int delta)
    {
        if (Action is not { } a || Layer is not { } l) return;
        var key = l.Keys.FirstOrDefault(k => k.Frame == _frame);
        if (key is null) return;
        MoveKeyTo(a, l, key, _frame + delta);
    }
    private void MoveKeyTo(SpriteAction a, SpriteLayer l, SpriteKey key, int target)
    {
        if (target == key.Frame) return;
        Change(() => { SpriteEditCommands.MoveKey(a, l, key, target); _frame = target; });
    }
    private void CopySelectedKeys()
    {
        if (Action is not { } a || _selectedKeys.Count == 0) return;
        Stop();
        int start = _selectedKeys.Min(k => k.Frame);
        _keyClipboard = _selectedKeys.Select(k => (k.Layer, a.Layers.Single(l => l.Id == k.Layer).Keys.Single(key => key.Frame == k.Frame) with { Frame = k.Frame - start })).ToList();
        _clipboardAction = a.Name;
        _status.Text = $"Copied {_keyClipboard.Count} keys; paste at playhead.";
    }
    private void PasteSelectedKeys()
    {
        if (Action is not { } a || _keyClipboard is null) return;
        Stop(); Need(_clipboardAction == a.Name, "Paste into the original action.");
        Change(() => SpriteEditCommands.PasteKeys(a, _keyClipboard, _frame));
        _selectedKeys.Clear(); RenderTimeline();
    }
    private void DeleteSelectedKeys()
    {
        if (Action is not { } a || _selectedKeys.Count == 0) return;
        Stop(); Change(() => SpriteEditCommands.DeleteKeys(a, _selectedKeys.ToArray()));
        _selectedKeys.Clear(); RenderTimeline();
    }
    private SpritePose? _clipboard;
    private void CopyPose() { if (Layer is { } l) _clipboard = SpriteTimelineAuthoringProject.PoseAt(l, _frame); }
    private void PastePose()
    {
        if (Layer is { } l && _clipboard is { } p) Change(() => SpriteTimelineAuthoringProject.SetKey(l, new(_frame, p)));
    }
    private void ChangeFrameCount(bool insert)
    {
        if (Action is not { } a) return;
        Change(() => SpriteEditCommands.ChangeFrameCount(a, _frame, insert));
    }
    private void SetFrame(int frame)
    {
        if (Action is not { } a) return;
        _frame = Math.Clamp(frame, 0, a.FrameCount - 1);
        _refresh = true; _scrub.Value = _frame; _refresh = false;
        _frameLabel.Text = $"{_frame + 1}/{a.FrameCount}"; RefreshPose(); Render();
        if (_playhead is not null) Canvas.SetLeft(_playhead, TimelineLabelWidth + _frame * Cell);
    }
    private void Refresh()
    {
        _refresh = true;
        _action = Math.Clamp(_action, 0, Math.Max(0, _project.Actions.Count - 1));
        _actions.ItemsSource = _project.Actions.Select(a => a.Name).ToArray();
        _actions.SelectedIndex = _project.Actions.Count == 0 ? -1 : _action;
        _atlasLabel.Text = _atlas is null ? "No atlas" : $"{_width}×{_height}, {_atlas.Frames.Length} sprites";
        var names = _atlas?.Frames.Select(f => f.Name[..^4]).ToArray() ?? [];
        string? selectedSprite = _sprites.SelectedValue as string;
        if (!ReferenceEquals(_sprites.ItemsSource, _atlasChoices))
        {
            _sprites.ItemsSource = _atlasChoices; _sprites.SelectedValue = selectedSprite;
            if (_sprites.SelectedIndex < 0 && names.Length > 0) _sprites.SelectedIndex = 0;
        }
        _sprite.ItemsSource = names;
        if (Action is { } a)
        {
            if (_selectionAction != a.Name) { _selectedKeys.Clear(); _selectionAction = a.Name; }
            _selectedKeys.RemoveWhere(k => !a.Layers.Any(l => l.Id == k.Layer && l.Keys.Any(key => key.Frame == k.Frame)));
            if (!ReferenceEquals(_rangeAction, a)) { _rangeAction = a; SetPreviewRange(0, a.FrameCount - 1); }
            else SetPreviewRange(_rangeIn, _rangeOut);
            _name.Text = a.Name; _frames.Text = a.FrameCount.ToString(CultureInfo.InvariantCulture); _donor.SelectedItem = a.RootDonorIndex;
            _frame = Math.Clamp(_frame, 0, a.FrameCount - 1); _scrub.Maximum = a.FrameCount - 1; _scrub.Value = _frame;
            _layers.ItemsSource = a.Layers.Select(l => l.Name).ToArray();
            if (Layer is null) _selected = a.Layers.FirstOrDefault()?.Id;
            _layers.SelectedIndex = a.Layers.FindIndex(l => l.Id == _selected);
            _frameLabel.Text = $"{_frame + 1}/{a.FrameCount}";
        }
        else { _layers.ItemsSource = null; _name.Clear(); _frames.Clear(); _scrub.Maximum = 0; }
        _refresh = false; RefreshPose(); Render(); RenderTimeline();
    }
    private void RefreshPose()
    {
        _refresh = true;
        if (Layer is { } l && Action is { } a)
        {
            _layerName.Text = l.Name;
            var parents = new[] { new ParentItem(null, "(none)") }.Concat(a.Layers.Where(x => x.Id != l.Id).Select(x => new ParentItem(x.Id, x.Name))).ToArray();
            _parent.ItemsSource = parents; _parent.SelectedItem = parents.FirstOrDefault(x => x.Id == l.ParentId);
            var p = SpriteTimelineAuthoringProject.PoseAt(l, _frame) ?? l.Keys[0].Pose with { Visible = false };
            _sprite.SelectedItem = p.Sprite;
            float[] v = [p.X, p.Y, p.Rotation, p.ScaleX, p.ScaleY, p.Shear, p.PivotX, p.PivotY];
            for (int i = 0; i < v.Length; i++) _values[i].Text = v[i].ToString("R", CultureInfo.InvariantCulture);
            var c = PackedColour.FromRaw(p.Colour); _colour.Text = $"{c.Red:X2}{c.Green:X2}{c.Blue:X2}{c.Alpha:X2}";
            _visible.IsChecked = p.Visible; _drawEnabled.IsChecked = p.DrawEnabled; _linear.IsChecked = l.Keys.FirstOrDefault(k => k.Frame == _frame)?.Interpolate == true;
            var keys = l.Keys.Select(k => new KeyItem(k.Frame, k.Interpolate)).ToArray();
            _keys.ItemsSource = keys; _keys.SelectedItem = keys.FirstOrDefault(k => k.Frame == _frame);
        }
        else { _layerName.Clear(); _parent.ItemsSource = null; _keys.ItemsSource = null; }
        _refresh = false;
    }
    private BitmapSource SpriteBitmap(string name, PackedColour colour)
    {
        var key = (name, colour.Raw | 0xff000000);
        if (_bitmaps.TryGetValue(key, out var image)) return image;
        var f = _atlas!.FramesByName[name + ".png"];
        var crop = new CroppedBitmap(_texture!, new Int32Rect(f.X, f.Y, f.Width, f.Height)); crop.Freeze();
        if (colour.Red == 255 && colour.Green == 255 && colour.Blue == 255) image = crop;
        else
        {
            int stride = checked(f.Width * 4); byte[] pixels = new byte[checked(stride * f.Height)]; crop.CopyPixels(pixels, stride, 0);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = (byte)((pixels[i] * colour.Blue + 127) / 255);
                pixels[i + 1] = (byte)((pixels[i + 1] * colour.Green + 127) / 255);
                pixels[i + 2] = (byte)((pixels[i + 2] * colour.Red + 127) / 255);
            }
            image = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride); image.Freeze();
        }
        long bytes = (long)f.Width * f.Height * 4;
        if (bytes > BitmapCacheBudget) return image;
        if (_bitmaps.Count >= 512 || _bitmapCacheBytes + bytes > BitmapCacheBudget) ClearBitmapCache();
        _bitmapCacheBytes += bytes;
        return _bitmaps[key] = image;
    }
    private void Render()
    {
        if (_closed) return;
        _preview.Children.Clear();
        double cx = _preview.ActualWidth / 2, cy = _preview.ActualHeight / 2;
        if (cx <= 0 || cy <= 0) return;
        _preview.Children.Add(new Line { X1 = 0, X2 = cx * 2, Y1 = cy, Y2 = cy, Stroke = Brushes.DimGray, IsHitTestVisible = false });
        _preview.Children.Add(new Line { X1 = cx, X2 = cx, Y1 = 0, Y2 = cy * 2, Stroke = Brushes.DimGray, IsHitTestVisible = false });
        if (_atlas is null || Action is not { } a) return;
        try
        {
            void DrawFrame(int frame, double alpha, bool ghost)
            {
            foreach (var (id, d) in SpriteTimelineAuthoringProject.Sample(a, frame))
            {
                var f = _atlas.FramesByName[d.Sprite + ".png"]; var m = d.Affine;
                var matrix = new Matrix(m.A * _zoom, m.B * _zoom, m.C * _zoom, m.D * _zoom,
                    cx + _zoom * (m.TranslateX - m.A * f.Width / 2 - m.C * f.Height / 2),
                    cy + _zoom * (m.TranslateY - m.B * f.Width / 2 - m.D * f.Height / 2));
                var sprite = new Image { Source = SpriteBitmap(d.Sprite, d.Colour), Width = f.Width, Height = f.Height,
                    Stretch = Stretch.Fill, Opacity = alpha * d.Colour.Alpha / 255d, Tag = id, IsHitTestVisible = !ghost, RenderTransform = new MatrixTransform(matrix) };
                RenderOptions.SetBitmapScalingMode(sprite, BitmapScalingMode.NearestNeighbor);
                _preview.Children.Add(sprite);
                if (!ghost && _selected == id)
                    _preview.Children.Add(new Rectangle { Width = f.Width, Height = f.Height, Stroke = Brushes.Cyan, StrokeThickness = 1 / _zoom,
                        RenderTransform = new MatrixTransform(matrix), IsHitTestVisible = false });
            }
            }
            if (_onion.IsChecked == true)
            {
                int depth = _ghostDepth.SelectedItem is int count ? count : 1;
                for (int delta = -depth; delta <= depth; delta++)
                    if (delta != 0 && _frame + delta >= 0 && _frame + delta < a.FrameCount)
                        DrawFrame(_frame + delta, (delta < 0 ? .22 : .12) / Math.Abs(delta), true);
            }
            DrawFrame(_frame, 1, false);
            if (Layer is { } selected && SpriteTimelineAuthoringProject.PoseAt(selected, _frame) is not null)
            {
                var anchor = SpriteTimelineAuthoringProject.WorldTransform(a, selected.Id, _frame);
                double x = cx + anchor.TranslateX * _zoom, y = cy + anchor.TranslateY * _zoom;
                var handle = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Yellow, Fill = Brushes.Transparent, Tag = selected.Id };
                Canvas.SetLeft(handle, x - 6); Canvas.SetTop(handle, y - 6); _preview.Children.Add(handle);
                _preview.Children.Add(new Line { X1 = x - 6, X2 = x + 6, Y1 = y, Y2 = y, Stroke = Brushes.Yellow, StrokeThickness = 2, IsHitTestVisible = false });
                _preview.Children.Add(new Line { X1 = x, X2 = x, Y1 = y - 6, Y2 = y + 6, Stroke = Brushes.Yellow, StrokeThickness = 2, IsHitTestVisible = false });
                double radius = 48;
                _preview.Children.Add(new Line { X1 = x, X2 = x + radius, Y1 = y, Y2 = y, Stroke = Brushes.Gold, IsHitTestVisible = false });
                _preview.Children.Add(new Line { X1 = x, X2 = x, Y1 = y, Y2 = y - radius, Stroke = Brushes.Gold, IsHitTestVisible = false });
                var scaleHandle = new Rectangle { Width = 12, Height = 12, Stroke = Brushes.Gold, Fill = Brushes.DarkOrange, Tag = (selected.Id, 2), ToolTip = "Scale around anchor" };
                var rotateHandle = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Gold, Fill = Brushes.DarkOrange, Tag = (selected.Id, 1), ToolTip = "Rotate around anchor" };
                Canvas.SetLeft(scaleHandle, x + radius - 6); Canvas.SetTop(scaleHandle, y - 6); _preview.Children.Add(scaleHandle);
                Canvas.SetLeft(rotateHandle, x - 6); Canvas.SetTop(rotateHandle, y - radius - 6); _preview.Children.Add(rotateHandle);
            }
        }
        catch (Exception ex) { _status.Text = "Preview: " + ex.Message; }
    }
    private const double TimelineLabelWidth = 125, Cell = 12, Row = 25;
    private void RenderTimeline()
    {
        _timeline.Children.Clear(); _playhead = null;
        if (Action is not { } a) return;
        _timeline.Width = TimelineLabelWidth + a.FrameCount * Cell;
        _timeline.Height = Math.Max(170, (a.Layers.Count + 1) * Row);
        void Put(UIElement element, double x, double y) { Canvas.SetLeft(element, x); Canvas.SetTop(element, y); _timeline.Children.Add(element); }
        int step = a.FrameCount > 1000 ? 100 : a.FrameCount > 200 ? 20 : 5;
        double left = _timelineScroll.HorizontalOffset, top = _timelineScroll.VerticalOffset;
        double viewWidth = Math.Max(1000, _timelineScroll.ViewportWidth), viewHeight = Math.Max(300, _timelineScroll.ViewportHeight);
        int firstFrame = Math.Max(0, (int)((left - TimelineLabelWidth) / Cell) - 2);
        int lastFrame = Math.Min(a.FrameCount - 1, (int)((left + viewWidth - TimelineLabelWidth) / Cell) + 2);
        int firstLayer = Math.Max(0, (int)(top / Row) - 2), lastLayer = Math.Min(a.Layers.Count - 1, (int)((top + viewHeight) / Row));
        for (int f = firstFrame / step * step; f <= lastFrame; f += step)
            Put(new TextBlock { Text = f.ToString(CultureInfo.InvariantCulture), FontSize = 10, IsHitTestVisible = false }, TimelineLabelWidth + f * Cell, 1);
        for (int i = firstLayer; i <= lastLayer; i++)
        {
            var l = a.Layers[i]; double y = (i + 1) * Row;
            Put(new Rectangle { Width = _timeline.Width, Height = Row - 1, Fill = l.Id == _selected ? Brushes.LightBlue : (i % 2 == 0 ? Brushes.White : Brushes.Gainsboro), IsHitTestVisible = false }, 0, y);
            Put(new TextBlock { Text = l.Name, Width = TimelineLabelWidth - 6, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false }, 2, y);
            foreach (var key in l.Keys.Where(k => k.Frame >= firstFrame && k.Frame <= lastFrame))
                Put(new Rectangle { Width = 9, Height = 12, Fill = _selectedKeys.Contains((l.Id, key.Frame)) ? Brushes.Goldenrod : key.Interpolate ? Brushes.DarkOrange : Brushes.SteelBlue,
                    Stroke = Brushes.DarkSlateGray, StrokeThickness = .5, IsHitTestVisible = false }, TimelineLabelWidth + key.Frame * Cell, y + 6);
        }
        _playhead = new Rectangle { Width = 2, Height = _timeline.Height, Fill = Brushes.IndianRed, IsHitTestVisible = false };
        Put(_playhead, TimelineLabelWidth + _frame * Cell, 0);
    }
    private void TimelineDown(object sender, MouseButtonEventArgs e)
    {
        if (Action is not { } a) return;
        _timeline.Focus(); Stop(); var p = e.GetPosition(_timeline); int i = (int)(p.Y / Row) - 1;
        if (i >= 0 && i < a.Layers.Count) { _selected = a.Layers[i].Id; Refresh(); }
        if (p.X >= TimelineLabelWidth)
        {
            SetFrame((int)((p.X - TimelineLabelWidth) / Cell));
            if (i >= 0 && i < a.Layers.Count && a.Layers[i].Keys.Any(k => k.Frame == _frame))
            {
                var selectedKey = (a.Layers[i].Id, _frame);
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                {
                    if (!_selectedKeys.Remove(selectedKey) && _selectedKeys.Count < 256) _selectedKeys.Add(selectedKey);
                    RenderTimeline(); e.Handled = true; return;
                }
                _dragKeyFrom = _frame; _dragKeyLayer = a.Layers[i].Id; _timeline.CaptureMouse();
            }
        }
    }
    private void TimelineUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragKeyFrom is not int from || _dragKeyLayer is not Guid id || Action is not { } a) return;
        _dragKeyFrom = null; _dragKeyLayer = null;
        if (_timeline.IsMouseCaptured) _timeline.ReleaseMouseCapture();
        var layer = a.Layers.FirstOrDefault(l => l.Id == id);
        var key = layer?.Keys.FirstOrDefault(k => k.Frame == from);
        if (layer is null || key is null) return;
        int target = (int)Math.Floor((e.GetPosition(_timeline).X - TimelineLabelWidth) / Cell);
        if (target != from) Run(() => {
            if (_selectedKeys.Contains((id, from)))
            {
                var selection = _selectedKeys.ToArray();
                Change(() => SpriteEditCommands.ShiftKeys(a, selection, target - from));
                _selectedKeys.Clear(); RenderTimeline();
                SetFrame(target);
            }
            else MoveKeyTo(a, layer, key, target);
        });
    }
    private void PreviewDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement element || Action is not { } a) return;
        Guid id; int? handleMode = null;
        if (element.Tag is ValueTuple<Guid, int> handle) { id = handle.Item1; handleMode = handle.Item2; }
        else if (element.Tag is Guid spriteId) id = spriteId;
        else return;
        _preview.Focus(); Stop(); _selected = id; Refresh(); if (Layer is not { } l) return;
        var pose = SpriteTimelineAuthoringProject.PoseAt(l, _frame); if (pose is null) return;
        _dragParent = Affine2D.Identity;
        if (l.ParentId is Guid parent)
        {
            _dragParent = SpriteTimelineAuthoringProject.WorldTransform(a, parent, _frame);
        }
        if (Math.Abs(_dragParent.Determinant) < 1e-8) { _status.Text = "Cannot drag through a singular parent transform."; return; }
        _drag = true; _dragChanged = false; _dragStart = e.GetPosition(_preview); _dragPose = pose;
        _dragMode = handleMode ?? (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 1 : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 2 : 0);
        var centre = _dragParent.Transform(pose.X, pose.Y);
        _dragVector = ((float)((_dragStart.X - _preview.ActualWidth / 2) / _zoom) - centre.X,
            (float)((_dragStart.Y - _preview.ActualHeight / 2) / _zoom) - centre.Y);
        _dragSnapshot = _project.Serialize(); _preview.CaptureMouse(); e.Handled = true;
    }
    private void PreviewMove(object sender, MouseEventArgs e)
    {
        if (!_drag || e.LeftButton != MouseButtonState.Pressed) return;
        var at = e.GetPosition(_preview); float dx = (float)((at.X - _dragStart.X) / _zoom), dy = (float)((at.Y - _dragStart.Y) / _zoom);
        ApplyDragDelta(dx, dy);
    }
    private void ApplyDragDelta(float dx, float dy)
    {
        if (!_drag || _dragPose is not { } p || Layer is not { } l) return;
        if (!_dragChanged && Math.Abs(dx) + Math.Abs(dy) < .01) return;
        var delta = InverseDelta(dx, dy);
        SpritePose updated = p with { X = p.X + delta.X, Y = p.Y + delta.Y };
        if (_dragMode != 0)
        {
            float sx = _dragVector.X, sy = _dragVector.Y;
            float tx = sx + dx, ty = sy + dy;
            float len = MathF.Sqrt(sx * sx + sy * sy);
            if (len < .01f) return;
            float degrees = _dragMode == 1 ? (MathF.Atan2(ty, tx) - MathF.Atan2(sy, sx)) * 180f / MathF.PI : 0;
            float factor = _dragMode == 2 ? Math.Clamp(MathF.Sqrt(tx * tx + ty * ty) / len, .001f, 1000f) : 1;
            try { updated = SpriteEditCommands.TransformWorldPose(p, _dragParent, degrees, factor); }
            catch (InvalidDataException ex) { _status.Text = ex.Message; return; }
        }
        if (!new[] { updated.X, updated.Y, updated.Rotation, updated.ScaleX, updated.ScaleY, updated.Shear }.All(
            v => float.IsFinite(v) && Math.Abs(v) <= 1_000_000)) return;
        var existing = l.Keys.FirstOrDefault(k => k.Frame == _frame);
        SpriteTimelineAuthoringProject.SetKey(l, new(_frame, updated, existing?.Interpolate ?? l.Keys.Last(k => k.Frame <= _frame).Interpolate));
        _dragChanged = true; Render();
    }
    private (float X, float Y) InverseDelta(float dx, float dy)
    {
        float det = _dragParent.Determinant;
        return ((_dragParent.D * dx - _dragParent.C * dy) / det, (-_dragParent.B * dx + _dragParent.A * dy) / det);
    }
    private void FinishDrag()
    {
        if (!_drag) return; _drag = false; if (_preview.IsMouseCaptured) _preview.ReleaseMouseCapture();
        if (_dragChanged && _dragSnapshot is not null) { _history.Record(_dragSnapshot, _project); }
        _dragSnapshot = null; Refresh();
    }
}
