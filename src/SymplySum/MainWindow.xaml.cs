using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SymplySum.Core;
using Forms = System.Windows.Forms;

namespace SymplySum;

public partial class MainWindow : Window
{
    private const double DefaultNameWidth = 210;
    private const double DefaultBarWidth = 170;
    private double _nameWidth = DefaultNameWidth;
    private double _barWidth = DefaultBarWidth;

    private static readonly Brush GapBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));

    private readonly AppSettings _settings;
    private CancellationTokenSource? _cts;
    // 進捗表示の間引き時計。Environment.TickCount は起動から約24.9日で負数に回り、
    // 0 初期値との差分が常に負になって進捗が二度と更新されなくなるため、単調時計を使う
    private readonly Stopwatch _progressClock = Stopwatch.StartNew();
    private long _lastProgressUpdate = -1000;
    private ScanResult? _lastResult;
    private bool _useAllocated;
    private long _basisBytes;
    private long _detectedCluster;
    private bool _scanning;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady) continue;
            var button = new Button
            {
                Content = drive.Name.TrimEnd('\\'),
                Width = 62,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = drive.Name,
            };
            button.Click += (_, _) => PathBox.Text = (string)button.Tag;
            DrivePanel.Children.Add(button);
        }
        if (!string.IsNullOrEmpty(_settings.LastPath) && Directory.Exists(_settings.LastPath))
            PathBox.Text = _settings.LastPath;
        else if (DrivePanel.Children.Count > 0)
            PathBox.Text = (string)((Button)DrivePanel.Children[0]).Tag;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_settings.AutoStart && Directory.Exists(PathBox.Text))
            _ = StartScan();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "調査するフォルダの選択" };
        if (Directory.Exists(PathBox.Text)) dialog.SelectedPath = PathBox.Text;
        if (dialog.ShowDialog() == Forms.DialogResult.OK) PathBox.Text = dialog.SelectedPath;
    }

    // ---------- 調査 ----------

    private void Start_Click(object sender, RoutedEventArgs e) => _ = StartScan();

    private async Task StartScan()
    {
        if (_scanning) return;
        string root = PathBox.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(this, "調査するフォルダが見つかりません。");
            return;
        }

        _scanning = true;
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        ResultTree.Items.Clear();
        _lastResult = null;
        _settings.LastPath = root;
        _settings.Save();
        _cts = new CancellationTokenSource();

        long chosenCluster = SelectedClusterBytes();
        var options = new ScanOptions
        {
            ConsiderClusters = ClusterCheck.IsChecked == true,
            ClusterSize = chosenCluster,
            ConsiderCompression = _settings.ConsiderCompression,
            SortBySize = _settings.SortBySize,
            KeepFileNames = _settings.ShowFiles,
        };
        Title = "SymplySum - " + root;

        _progressActive = true;
        try
        {
            var result = await Task.Run(() =>
                FolderScanner.Scan(root, options, OnScanFolder, _cts.Token));
            _progressActive = false;
            _lastResult = result;
            _detectedCluster = result.ClusterSize;
            _useAllocated = options.ConsiderClusters;
            ComputeBasis();
            BuildTree();
            ShowStatus(result);
        }
        catch (OperationCanceledException)
        {
            _progressActive = false;
            CurrentFolderLabel.Text = "中止しました";
        }
        catch (Exception ex)
        {
            _progressActive = false;
            MessageBox.Show(this, "調査に失敗しました: " + ex.Message);
        }
        finally
        {
            _scanning = false;
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            _cts = null;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // 進捗表示の有効期間。走査スレッドから BeginInvoke した更新がキューに残っていると、
    // 完了処理（「完了」の表示）のあとに実行されて上書きしてしまうことがある。
    // 実行時点でもこのフラグを見て、期間外の更新は捨てる
    private volatile bool _progressActive;

    private void OnScanFolder(string path)
    {
        if (!_progressActive) return;
        long now = _progressClock.ElapsedMilliseconds;
        if (now - _lastProgressUpdate < 100) return;
        _lastProgressUpdate = now;
        Dispatcher.BeginInvoke(() =>
        {
            if (_progressActive) CurrentFolderLabel.Text = "調査中: " + path;
        });
    }

    private long SelectedClusterBytes()
    {
        string text = (ClusterCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "自動";
        return text switch
        {
            "4K" => 4096,
            "8K" => 8192,
            "16K" => 16384,
            "32K" => 32768,
            "64K" => 65536,
            _ => 0,
        };
    }

    /// <summary>
    /// クラスタのドロップダウン変更: 調査後なら再走査せず再計算（シミュレーション）。
    /// 「自動」に戻すと検出値で再計算する。
    /// </summary>
    private void ClusterCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_scanning || _lastResult == null || !_useAllocated) return;
        long chosen = SelectedClusterBytes();
        long cluster = chosen == 0 ? _detectedCluster : chosen;
        FolderScanner.Recalculate(_lastResult.Root, cluster);
        ComputeBasis();
        BuildTree();
        ShowStatus(_lastResult, simulated: chosen != 0 && chosen != _detectedCluster, cluster);
    }

    private void ComputeBasis()
    {
        if (_lastResult == null) { _basisBytes = 0; return; }
        var root = _lastResult.Root;
        if (_settings.PercentBasisDriveUsed)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root.FullPath)) ?? "C:\\");
                _basisBytes = drive.TotalSize - drive.TotalFreeSpace;
                return;
            }
            catch { /* 取れない場合はルート基準に倒す */ }
        }
        _basisBytes = _useAllocated ? root.TotalAllocated : root.TotalBytes;
    }

    private void ShowStatus(ScanResult result, bool simulated = false, long clusterOverride = 0)
    {
        CurrentFolderLabel.Text = "完了";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(result.Root.FullPath)) ?? "C:\\");
            StatusCapacity.Text = $"全容量 {drive.TotalSize / (1024 * 1024):N0}M";
            StatusFree.Text = $"未使用 {drive.TotalFreeSpace / (1024 * 1024):N0}M";
        }
        catch { StatusCapacity.Text = ""; StatusFree.Text = ""; }
        StatusFiles.Text = $"全ファイル数 {result.Root.TotalFileCount:N0}";
        StatusFolders.Text = $"全フォルダ数 {result.Root.TotalFolderCount:N0}";
        long cluster = clusterOverride > 0 ? clusterOverride : result.ClusterSize;
        StatusCluster.Text = cluster > 0
            ? $"{cluster:N0} バイト/クラスタ" + (simulated ? "（シミュレーション）" : "")
            : "クラスタ考慮なし";
        StatusSkipped.Text = result.SkippedFolders > 0 ? $"読めなかったフォルダ {result.SkippedFolders}" : "";
    }

    // ---------- ツリー構築（フォルダの子は展開時に遅延生成） ----------

    private void BuildTree()
    {
        ResultTree.Items.Clear();
        if (_lastResult == null) return;
        var rootItem = CreateItem(_lastResult.Root, 0);
        ResultTree.Items.Add(rootItem);
        rootItem.IsExpanded = true;
    }

    private TreeViewItem CreateItem(FolderNode node, int depth)
    {
        var item = new TreeViewItem { Header = BuildHeader(node, depth), Tag = node, DataContext = depth };
        if (node.Children.Count > 0 || (_settings.ShowFiles && node.OwnFiles.Count > 0))
        {
            item.Items.Add(new TreeViewItem { Header = "…" });
            item.Expanded += OnItemExpanded;
        }
        return item;
    }

    private async void OnItemExpanded(object sender, RoutedEventArgs e)
    {
        if (sender is not TreeViewItem item || item.Tag is not FolderNode node) return;
        if (item.Items.Count != 1 || item.Items[0] is not TreeViewItem dummy || dummy.Tag != null) return;
        e.Handled = true;
        int depth = item.DataContext is int d ? d : 0;
        item.Items.Clear();
        var state = new ChildLoadState(item, node, depth, _settings.ShowFiles);
        await AddChildChunk(state);
    }

    // 子が大量にあるフォルダ（1万件超）を一括で TreeViewItem 化すると UI スレッドが
    // 固まり、開いた後もスクロールが利かなくなる。1,000 件ずつに分け、200 件ごとに
    // UI スレッドを手放して割り込み可能にし、残りは「続きを表示」行から再開できるようにする
    private const int ChildChunkSize = 1000;
    private const int ChildBatchSize = 200;

    private sealed class ChildLoadState
    {
        public ChildLoadState(TreeViewItem parent, FolderNode node, int depth, bool includeFiles)
        {
            Parent = parent;
            Node = node;
            Depth = depth;
            IncludeFiles = includeFiles;
        }
        public TreeViewItem Parent { get; }
        public FolderNode Node { get; }
        public int Depth { get; }
        public bool IncludeFiles { get; }
        public int ChildIndex;
        public int FileIndex;
        public List<FileEntry>? Files;
    }

    private bool IsFullyLoaded(ChildLoadState s) =>
        s.ChildIndex >= s.Node.Children.Count &&
        (!s.IncludeFiles || s.FileIndex >= s.Node.OwnFiles.Count);

    private int Remaining(ChildLoadState s) =>
        (s.Node.Children.Count - s.ChildIndex) +
        (s.IncludeFiles ? s.Node.OwnFiles.Count - s.FileIndex : 0);

    private bool TryAddOne(ChildLoadState state)
    {
        if (state.ChildIndex < state.Node.Children.Count)
        {
            state.Parent.Items.Add(CreateItem(state.Node.Children[state.ChildIndex], state.Depth + 1));
            state.ChildIndex++;
            return true;
        }
        if (state.IncludeFiles)
        {
            state.Files ??= state.Node.OwnFiles.OrderByDescending(f => f.Size).ToList();
            if (state.FileIndex < state.Files.Count)
            {
                state.Parent.Items.Add(CreateFileItem(state.Node, state.Files[state.FileIndex], state.Depth + 1));
                state.FileIndex++;
                return true;
            }
        }
        return false;
    }

    private async Task AddChildChunk(ChildLoadState state)
    {
        int added = 0;
        while (added < ChildChunkSize)
        {
            int batchEnd = Math.Min(added + ChildBatchSize, ChildChunkSize);
            while (added < batchEnd && TryAddOne(state)) added++;
            if (IsFullyLoaded(state) || added >= ChildChunkSize) break;
            await Task.Delay(1);
            if (!state.Parent.IsExpanded) break; // 途中で閉じられたら中断する（続きは末尾の行から再開できる）
        }
        RemoveSentinel(state);
        if (!IsFullyLoaded(state))
            state.Parent.Items.Add(MakeSentinel(state));
    }

    private TreeViewItem MakeSentinel(ChildLoadState state)
    {
        var sentinel = new TreeViewItem
        {
            Header = $"（残り {Remaining(state):N0} 件 — 開くと続きを表示）",
            Tag = state,
        };
        sentinel.Items.Add(new TreeViewItem { Header = "…" });
        sentinel.Expanded += OnSentinelExpanded;
        return sentinel;
    }

    private void RemoveSentinel(ChildLoadState state)
    {
        for (int i = state.Parent.Items.Count - 1; i >= 0; i--)
            if (state.Parent.Items[i] is TreeViewItem t && t.Tag is ChildLoadState)
                state.Parent.Items.RemoveAt(i);
    }

    private async void OnSentinelExpanded(object sender, RoutedEventArgs e)
    {
        if (sender is not TreeViewItem sentinel || sentinel.Tag is not ChildLoadState state) return;
        e.Handled = true;
        sentinel.Expanded -= OnSentinelExpanded;
        state.Parent.Items.Remove(sentinel);
        await AddChildChunk(state);
    }

    /// <summary>数値表示用の TextBlock。等幅フォントで桁をそろえる。</summary>
    private static readonly FontFamily NumFont = new("Consolas");

    private static TextBlock NumText(string text, double width)
    {
        return new TextBlock
        {
            Text = text,
            Width = width,
            TextAlignment = TextAlignment.Right,
            FontFamily = NumFont,
        };
    }

    private TreeViewItem CreateFileItem(FolderNode parent, FileEntry file, int depth)
    {
        long rootBytes = _lastResult?.Root.TotalBytes ?? 0;
        double share = rootBytes > 0 ? (double)file.Size / rootBytes : 0;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = file.Name,
            Width = _nameWidth,
            Padding = new Thickness(depth * 14, 0, 0, 0),
            Foreground = Brushes.Gray,
        });
        var bar = new Grid { Width = _barWidth, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        bar.Tag = new[] { -1.0, share }; // 棒の割合（後ろ, 前）。リサイズ時の再計算用
        bar.Children.Add(new Border
        {
            Background = SmallBrush(),
            Width = share * _barWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        panel.Children.Add(bar);
        panel.Children.Add(NumText(FormatSize(file.Size), 150));
        panel.Children.Add(NumText($"{share * 100:F1}%", 60));
        panel.Children.Add(new TextBlock { Text = "", Width = 112 });
        return new TreeViewItem { Header = panel, Tag = Path.Combine(parent.FullPath, file.Name) };
    }

    private Brush BigBrush() => new SolidColorBrush(Color.FromArgb(
        (byte)(_settings.BigColorArgb >> 24), (byte)(_settings.BigColorArgb >> 16),
        (byte)(_settings.BigColorArgb >> 8), (byte)_settings.BigColorArgb));

    private Brush SmallBrush() => new SolidColorBrush(Color.FromArgb(
        (byte)(_settings.SmallColorArgb >> 24), (byte)(_settings.SmallColorArgb >> 16),
        (byte)(_settings.SmallColorArgb >> 8), (byte)_settings.SmallColorArgb));

    private object BuildHeader(FolderNode node, int depth)
    {
        long sizeShown = _useAllocated ? node.TotalAllocated : node.TotalBytes;
        double share = _basisBytes > 0 ? (double)sizeShown / _basisBytes : 0;
        double logicalShare = _basisBytes > 0 ? (double)node.TotalBytes / _basisBytes : 0;
        double percent = share * 100;

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        // 階層の段下げは名前欄のパディングで表す。列そのものは全行で同じ位置に固定する
        panel.Children.Add(new TextBlock
        {
            Text = node.Name,
            Width = _nameWidth,
            Padding = new Thickness(depth * 14, 0, 0, 0),
        });

        // 棒グラフ: 後ろ（薄）が実占有、前（色）が論理サイズ。差がクラスタギャップ
        var bar = new Grid { Width = _barWidth, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        bar.Tag = new[] { _useAllocated ? share : -1.0, _useAllocated ? logicalShare : share }; // 棒の割合（後ろ, 前）
        if (_useAllocated)
        {
            bar.Children.Add(new Border
            {
                Background = GapBrush,
                Width = share * _barWidth,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
        }
        bar.Children.Add(new Border
        {
            Background = percent >= _settings.ThresholdPercent ? BigBrush() : SmallBrush(),
            Width = (_useAllocated ? logicalShare : share) * _barWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        panel.Children.Add(bar);

        panel.Children.Add(NumText(FormatSize(node.TotalBytes), 150));
        panel.Children.Add(NumText($"{percent:F1}%", 60));
        panel.Children.Add(NumText($"{node.TotalFileCount:N0} Files", 112));
        return panel;
    }

    /// <summary>
    /// ウィンドウの幅に列を追随させる。数値3列は固定で、余りは名前欄と棒グラフへ配分する。
    /// 表示済みの行は作り直さず、その場で幅だけ更新する（展開状態を保つため）。
    /// </summary>
    private void ResultTree_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double available = e.NewSize.Width - 370; // 数値3列（150+60+112）と展開ボタン・スクロールバー等
        double extra = Math.Max(0, available - (DefaultNameWidth + DefaultBarWidth));
        double name = DefaultNameWidth + extra * 0.35;
        double bar = DefaultBarWidth + extra * 0.65;
        if (Math.Abs(name - _nameWidth) < 2 && Math.Abs(bar - _barWidth) < 2) return;
        _nameWidth = name;
        _barWidth = bar;
        ApplyColumnWidths(ResultTree.Items);
    }

    private void ApplyColumnWidths(ItemCollection items)
    {
        foreach (var obj in items)
        {
            if (obj is not TreeViewItem item) continue;
            if (item.Header is StackPanel panel && panel.Children.Count >= 2)
            {
                if (panel.Children[0] is TextBlock nameText) nameText.Width = _nameWidth;
                if (panel.Children[1] is Grid bar && bar.Tag is double[] shares)
                {
                    bar.Width = _barWidth;
                    int front = bar.Children.Count - 1;
                    if (front >= 0 && bar.Children[front] is Border frontBorder)
                        frontBorder.Width = shares[1] * _barWidth;
                    if (bar.Children.Count == 2 && shares[0] >= 0 && bar.Children[0] is Border backBorder)
                        backBorder.Width = shares[0] * _barWidth;
                }
            }
            ApplyColumnWidths(item.Items);
        }
    }

    private string FormatSize(long bytes)
    {
        return _settings.Unit switch
        {
            "KB" => $"{bytes / 1024.0:N1} KB",
            "MB" => $"{bytes / (1024.0 * 1024):N1} MB",
            "GB" => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
            "Auto" => bytes < 1024 ? $"{bytes:N0} Bytes"
                : bytes < 1024 * 1024 ? $"{bytes / 1024.0:N1} KB"
                : bytes < 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024):N1} MB"
                : $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
            _ => $"{bytes:N0} Bytes",
        };
    }

    // ---------- メニュー ----------

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        bool wasSortBySize = _settings.SortBySize;
        if (new SettingsWindow(_settings) { Owner = this }.ShowDialog() == true && _lastResult != null)
        {
            if (wasSortBySize != _settings.SortBySize)
                FolderScanner.SortChildren(_lastResult.Root, _settings.SortBySize, _useAllocated);
            ComputeBasis();
            BuildTree();
        }
    }

    private void SaveText_Click(object sender, RoutedEventArgs e) => SaveResult(csv: false);
    private void SaveCsv_Click(object sender, RoutedEventArgs e) => SaveResult(csv: true);

    private void SaveResult(bool csv)
    {
        if (_lastResult == null)
        {
            MessageBox.Show(this, "先に調査を実行してください。");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = csv ? "CSV ファイル (*.csv)|*.csv" : "テキストファイル (*.txt)|*.txt",
            FileName = csv ? "symplysum_result.csv" : "symplysum_result.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        string content = csv
            ? ResultExporter.ToCsv(_lastResult.Root, _useAllocated)
            : ResultExporter.ToText(_lastResult.Root, _useAllocated);
        File.WriteAllText(dialog.FileName, content, new UTF8Encoding(true));
    }

    private void CopyResult_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null)
        {
            MessageBox.Show(this, "先に調査を実行してください。");
            return;
        }
        Clipboard.SetText(ResultExporter.ToText(_lastResult.Root, _useAllocated));
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (ResultTree.SelectedItem is TreeViewItem item)
        {
            if (item.Tag is FolderNode node) Clipboard.SetText(node.FullPath);
            else if (item.Tag is string path) Clipboard.SetText(path);
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
}
