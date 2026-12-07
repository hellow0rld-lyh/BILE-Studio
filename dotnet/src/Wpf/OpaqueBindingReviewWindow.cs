// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WC4.AnimationStudio.Compiler;

namespace WC4.AnimationStudio.Editor;

// Separate review-only window; nothing here calls a BILE compiler or changes
// a project. The owner is modal so the reviewed snapshot cannot be edited
// behind this window.
internal sealed class OpaqueBindingReviewWindow : Window
{
    private readonly OpaqueBindingReview review;
    private readonly ListBox list = new() { DisplayMemberPath = "Summary" };
    private readonly TextBlock counts = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock oldWords = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock[] offsets = Enumerable.Range(0, 3).Select(_ => new TextBlock { Width = 140 }).ToArray();
    private readonly TextBox[] inputs = Enumerable.Range(0, 3).Select(_ => new TextBox { Width = 120, MaxLength = 64 }).ToArray();
    private readonly Button bind = new() { Content = "确认绑定所填原值" };
    private readonly Button remove = new() { Content = "明确移除旧绑定" };
    private readonly Button clear = new() { Content = "撤销当前绑定" };
    private bool dirty;

    internal OpaqueBindingReviewWindow(SpriteTimelineAuthoringProject project)
    {
        review = new(project);
        Title = "BILE 原值绑定审阅（仅研究）";
        Width = 1000; Height = 680; MinWidth = 760; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(10) };
        Content = root;
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = "仅审阅 BELE +0x24/+0x28、BMTI +0x10/+0x14/+0x34。未知字段没有默认值；即使全部匹配，无模板 BIN 导出仍然 NoGo。",
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8)
        });
        var toolbar = new WrapPanel();
        header.Children.Add(toolbar);
        void Add(string label, Action action)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 4, 8, 4) };
            b.Click += (_, _) => Run(action);
            toolbar.Children.Add(b);
        }
        Add("打开原值审阅文件…", ChooseLoad);
        Add("审阅另存为…", ChooseSave);
        Add("关闭", Close);
        header.Children.Add(counts);
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        bottom.Children.Add(new TextBlock
        {
            Text = "审阅文件独立于动画工程，请分别保存；同一动作内容变化或图集哈希变化会要求重新确认。旧原值只供查看，不会自动填入。",
            TextWrapping = TextWrapping.Wrap
        });
        bottom.Children.Add(status);

        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(5) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(grid);
        grid.Children.Add(list);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch };
        Grid.SetColumn(splitter, 1); grid.Children.Add(splitter);
        var right = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = right };
        Grid.SetColumn(scroll, 2); grid.Children.Add(scroll);
        right.Children.Add(detail);
        right.Children.Add(oldWords);
        right.Children.Add(new TextBlock { Text = "显式输入（8 位十六进制，空白不等于零）", Margin = new Thickness(0, 10, 0, 5) });
        for (int i = 0; i < 3; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(offsets[i]); row.Children.Add(inputs[i]); right.Children.Add(row);
        }
        foreach (var b in new[] { bind, clear, remove })
        {
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 5, 0, 0);
            b.Padding = new Thickness(8, 4, 8, 4);
            right.Children.Add(b);
        }
        bind.Click += (_, _) => Run(BindSelected);
        clear.Click += (_, _) => Run(ClearSelected);
        remove.Click += (_, _) => Run(RemoveSelected);
        list.SelectionChanged += (_, _) => DisplaySelection();
        Closing += OnClosing;
        Refresh();
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { status.Text = "已拒绝：" + e.Message; }
    }

    private OpaqueBindingReview.Row? Selected => list.SelectedItem as OpaqueBindingReview.Row;
    internal IReadOnlyList<OpaqueBindingReview.Row> Rows => review.Rows();
    internal bool Complete => review.Complete;

    private void Refresh(string? selected = null)
    {
        var rows = review.Rows();
        list.ItemsSource = rows.OrderBy(r => r.State == "匹配" ? 1 : 0).ToArray();
        counts.Text = $"匹配 {rows.Count(r => r.State == "匹配")}  |  缺失 {rows.Count(r => r.State == "缺失")}  |  " +
            $"内容变化 {rows.Count(r => r.State == "内容变化")}  |  已移除 {rows.Count(r => r.State == "已移除")}\n" +
            (Complete ? "审阅记录齐全（仅元数据）" : "原值映射未完成") + "；无模板 BIN 导出：NoGo";
        list.SelectedItem = rows.FirstOrDefault(r => r.Identity == selected);
        // ItemsSource contains the same Row instances, sorted by status.
        if (list.SelectedIndex < 0 && rows.Count > 0) list.SelectedIndex = 0;
        DisplaySelection();
    }

    private void DisplaySelection()
    {
        var row = Selected;
        detail.Text = row is null ? "选择一条记录。" :
            $"{row.State} / {row.Label}\n身份：{row.Identity}\n当前上下文：{row.Current?.Context ?? "不存在"}";
        oldWords.Text = row?.Previous is { } prev
            ? $"旧上下文：{prev.Context}\n旧原值：{string.Join(" / ", prev.Words)}"
            : "旧原值：无";
        int n = row?.Current?.WordCount ?? 0;
        string[] labels = n == 2 ? ["BELE +0x24", "BELE +0x28"] : ["BMTI +0x10", "BMTI +0x14", "BMTI +0x34"];
        for (int i = 0; i < inputs.Length; i++)
        {
            inputs[i].Text = "";
            inputs[i].IsEnabled = i < n;
            offsets[i].Text = i < n ? labels[i] : "";
        }
        bind.IsEnabled = n > 0;
        clear.IsEnabled = n > 0 && row?.Previous is not null;
        remove.IsEnabled = row?.Current is null && row?.Previous is not null;
    }

    private void BindSelected()
    {
        var t = Selected?.Current ?? throw new InvalidDataException("请选择存在的目标记录。");
        review.Bind(t.Identity, inputs.Take(t.WordCount).Select(t => t.Text).ToArray());
        dirty = true;
        Refresh(t.Identity);
        status.Text = "已显式记录原值（未获得原生资格）。";
    }

    private void ClearSelected()
    {
        string id = Selected?.Identity ?? throw new InvalidDataException("请选择记录。");
        review.ClearCurrent(id); dirty = true; Refresh(id);
        status.Text = "已撤销当前绑定。";
    }

    private void RemoveSelected()
    {
        string id = Selected?.Identity ?? throw new InvalidDataException("请选择记录。");
        review.RemoveStale(id); dirty = true; Refresh();
        status.Text = "已明确移除不存在的旧记录。";
    }

    internal void LoadFrom(string path)
    {
        review.Load(path);
        dirty = false; Refresh();
        status.Text = "已打开审阅文件；按当前工程重新计算差异。";
    }

    internal void SaveTo(string path)
    {
        review.SaveNew(path);
        dirty = false;
        status.Text = "已另存审阅文件；原工程、图集与旧审阅文件未修改。";
    }

    private void ChooseLoad()
    {
        if (!CanDiscard()) return;
        var d = new OpenFileDialog { Filter = "BILE 原值审阅 (*.wc4raw.json)|*.wc4raw.json" };
        if (d.ShowDialog(this) == true) LoadFrom(d.FileName);
    }

    private void ChooseSave()
    {
        var d = new SaveFileDialog { Filter = "BILE 原值审阅 (*.wc4raw.json)|*.wc4raw.json",
            DefaultExt = ".wc4raw.json", AddExtension = true, OverwritePrompt = true };
        if (d.ShowDialog(this) == true) SaveTo(d.FileName);
    }

    private bool CanDiscard() => !dirty || MessageBox.Show(this, "当前审阅尚未另存。确定放弃这些修改？",
        "原值审阅", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    private void OnClosing(object? sender, CancelEventArgs e) => e.Cancel = !CanDiscard();

    // The automated desktop smoke drives the same controls and click
    // handlers as an interactive user, without modal file pickers.
    internal void SelectForSmoke(string id)
    {
        list.SelectedItem = list.Items.Cast<OpaqueBindingReview.Row>().Single(r => r.Identity == id);
        list.ScrollIntoView(list.SelectedItem);
    }
    internal void BindForSmoke(params string[] words)
    {
        for (int i = 0; i < words.Length; i++) inputs[i].Text = words[i];
        bind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    internal bool InputsEmpty => inputs.All(t => t.Text.Length == 0);
    internal string StatusText => status.Text;
    internal string CountsText => counts.Text;
    internal void RemoveForSmoke() => remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal void ClearForSmoke() => clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal void CloseForSmoke() { dirty = false; Close(); }
}
