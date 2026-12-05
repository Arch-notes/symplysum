using System.Runtime.InteropServices;

namespace SymplySum.Core;

/// <summary>フォルダ直下のファイル1つ分。クラスタ再計算（シミュレーション）のために保持する。</summary>
public sealed class FileEntry
{
    public required string Name { get; init; }
    public long Size { get; init; }
}

/// <summary>フォルダ1つ分の集計。Total* は子孫すべてを含む。</summary>
public sealed class FolderNode
{
    public string Name { get; internal set; } = "";
    public string FullPath { get; internal set; } = "";
    public long OwnBytes { get; internal set; }
    public long OwnAllocated { get; internal set; }
    public int OwnFileCount { get; internal set; }
    public long TotalBytes { get; internal set; }
    public long TotalAllocated { get; internal set; }
    public long TotalFileCount { get; internal set; }
    public long TotalFolderCount { get; internal set; }
    public List<FolderNode> Children { get; } = new();
    public List<FileEntry> OwnFiles { get; } = new();

    /// <summary>クラスタギャップ: 実際に占有している量と論理サイズの差（ムダ領域）。</summary>
    public long ClusterGap => TotalAllocated - TotalBytes;
}

public sealed class ScanOptions
{
    /// <summary>クラスタサイズ（バイト）。0 なら対象ドライブから自動検出。</summary>
    public long ClusterSize { get; set; }

    /// <summary>クラスタを考慮しない場合は false（実占有＝論理サイズになる）。</summary>
    public bool ConsiderClusters { get; set; } = true;

    /// <summary>NTFS 圧縮ファイルは圧縮後のサイズで数える。</summary>
    public bool ConsiderCompression { get; set; }

    /// <summary>子フォルダをサイズ順（降順）に並べる。false なら名前順。</summary>
    public bool SortBySize { get; set; } = true;

    /// <summary>
    /// ファイル名を保持するか。ファイル表示がオフなら名前はどこからも使われないので、
    /// 保持しないことで大量ファイル時の文字列確保を省く（サイズは再計算用に保持する）。
    /// </summary>
    public bool KeepFileNames { get; set; } = true;
}

public sealed class ScanResult
{
    public required FolderNode Root { get; init; }
    public long ClusterSize { get; init; }
    public int SkippedFolders { get; init; }
}

/// <summary>
/// フォルダツリーの容量走査。原典 FileSum の弱点（大量フォルダで固まる）を避けるため、
/// 走査は UI から切り離した同期コアとし、呼び出し側がスレッドへ逃がす。
/// リパースポイント（ジャンクション等）はループ防止のため辿らない。
/// </summary>
public static class FolderScanner
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpace(string rootPath, out uint sectorsPerCluster,
        out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string fileName, out uint fileSizeHigh);

    /// <summary>対象パスのドライブのクラスタサイズ。取れなければ 4096。</summary>
    public static long DetectClusterSize(string path)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
            if (GetDiskFreeSpace(root, out uint spc, out uint bps, out _, out _) && spc > 0 && bps > 0)
                return (long)spc * bps;
        }
        catch { /* 検出できない対象では既定値で続ける */ }
        return 4096;
    }

    public static ScanResult Scan(string rootPath, ScanOptions options,
        Action<string>? onFolder = null, CancellationToken cancellationToken = default)
    {
        long cluster = !options.ConsiderClusters ? 0
            : options.ClusterSize > 0 ? options.ClusterSize
            : DetectClusterSize(rootPath);

        int skipped = 0;
        var root = ScanFolder(new DirectoryInfo(rootPath), options, cluster, onFolder, cancellationToken, ref skipped);
        return new ScanResult { Root = root, ClusterSize = cluster, SkippedFolders = skipped };
    }

    private static FolderNode ScanFolder(DirectoryInfo dir, ScanOptions options, long cluster,
        Action<string>? onFolder, CancellationToken ct, ref int skipped)
    {
        ct.ThrowIfCancellationRequested();
        try { onFolder?.Invoke(dir.FullName); } catch { /* 通知先の都合で走査は止めない */ }

        var node = new FolderNode { Name = dir.Name, FullPath = dir.FullName };

        // フォルダは1周だけ読む。ファイル用とフォルダ用に分けて列挙すると、
        // ファイル数の多いフォルダでエントリ一覧を2周読むことになり、
        // ネイティブ実装（FindFirstFile の1周読み）に対して不利になる
        try
        {
            foreach (var info in dir.EnumerateFileSystemInfos())
            {
                if ((info.Attributes & FileAttributes.Directory) == 0)
                {
                    var file = (FileInfo)info;
                    long size = file.Length;
                    if (options.ConsiderCompression && (file.Attributes & FileAttributes.Compressed) != 0)
                        size = GetCompressedSize(file.FullName, size);
                    node.OwnBytes += size;
                    node.OwnAllocated += Allocated(size, cluster);
                    node.OwnFileCount++;
                    node.OwnFiles.Add(new FileEntry { Name = options.KeepFileNames ? file.Name : "", Size = size });
                }
                else
                {
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var child = ScanFolder((DirectoryInfo)info, options, cluster, onFolder, ct, ref skipped);
                    node.Children.Add(child);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            skipped++;
        }

        node.TotalBytes = node.OwnBytes + node.Children.Sum(c => c.TotalBytes);
        node.TotalAllocated = node.OwnAllocated + node.Children.Sum(c => c.TotalAllocated);
        node.TotalFileCount = node.OwnFileCount + node.Children.Sum(c => c.TotalFileCount);
        node.TotalFolderCount = node.Children.Count + node.Children.Sum(c => c.TotalFolderCount);

        if (options.SortBySize)
        {
            node.Children.Sort((a, b) =>
            {
                long ka = cluster > 0 ? a.TotalAllocated : a.TotalBytes;
                long kb = cluster > 0 ? b.TotalAllocated : b.TotalBytes;
                int bySize = kb.CompareTo(ka);
                return bySize != 0 ? bySize : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
        else
        {
            node.Children.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        return node;
    }

    /// <summary>論理サイズをクラスタ単位に切り上げた実占有。</summary>
    public static long Allocated(long size, long cluster)
    {
        if (size <= 0 || cluster <= 0) return size;
        return (size + cluster - 1) / cluster * cluster;
    }

    private static long GetCompressedSize(string path, long fallback)
    {
        uint low = GetCompressedFileSizeW(path, out uint high);
        if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return fallback;
        return ((long)high << 32) | low;
    }

    /// <summary>
    /// クラスタサイズを変えて実占有を再計算する（原典の「クラスタサイズを変えて
    /// シミュレート」）。保持しているファイルサイズから計算し直すので再走査は不要。
    /// </summary>
    public static void Recalculate(FolderNode node, long cluster)
    {
        node.OwnAllocated = node.OwnFiles.Sum(f => Allocated(f.Size, cluster));
        foreach (var child in node.Children) Recalculate(child, cluster);
        node.TotalAllocated = node.OwnAllocated + node.Children.Sum(c => c.TotalAllocated);
    }

    /// <summary>子フォルダの並びを再帰的に付け替える。</summary>
    public static void SortChildren(FolderNode node, bool bySize, bool useAllocated)
    {
        if (bySize)
        {
            node.Children.Sort((a, b) =>
            {
                long ka = useAllocated ? a.TotalAllocated : a.TotalBytes;
                long kb = useAllocated ? b.TotalAllocated : b.TotalBytes;
                int bySizeDesc = kb.CompareTo(ka);
                return bySizeDesc != 0 ? bySizeDesc : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
        else
        {
            node.Children.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var child in node.Children) SortChildren(child, bySize, useAllocated);
    }
}

/// <summary>調査結果の保存（原典の「名前を付けて保存」テキスト／CSV 形式）。</summary>
public static class ResultExporter
{
    public static string ToText(FolderNode root, bool useAllocated)
    {
        var sb = new System.Text.StringBuilder();
        long basis = useAllocated ? root.TotalAllocated : root.TotalBytes;
        AppendText(root, 0, basis, useAllocated, sb);
        return sb.ToString();
    }

    private static void AppendText(FolderNode node, int depth, long basis, bool useAllocated, System.Text.StringBuilder sb)
    {
        long size = useAllocated ? node.TotalAllocated : node.TotalBytes;
        double pct = basis > 0 ? size * 100.0 / basis : 0;
        sb.Append(new string(' ', depth * 2))
          .Append(node.Name)
          .Append('\t').Append(size.ToString("N0"))
          .Append('\t').Append(pct.ToString("F1")).Append('%')
          .Append('\t').Append(node.TotalFileCount.ToString("N0")).Append(" Files")
          .AppendLine();
        foreach (var child in node.Children) AppendText(child, depth + 1, basis, useAllocated, sb);
    }

    public static string ToCsv(FolderNode root, bool useAllocated)
    {
        var sb = new System.Text.StringBuilder();
        long basis = useAllocated ? root.TotalAllocated : root.TotalBytes;
        sb.AppendLine("Path,Bytes,Allocated,ClusterGap,Percent,Files,Folders");
        AppendCsv(root, basis, useAllocated, sb);
        return sb.ToString();
    }

    private static void AppendCsv(FolderNode node, long basis, bool useAllocated, System.Text.StringBuilder sb)
    {
        long size = useAllocated ? node.TotalAllocated : node.TotalBytes;
        double pct = basis > 0 ? size * 100.0 / basis : 0;
        sb.Append('"').Append(node.FullPath.Replace("\"", "\"\"")).Append('"')
          .Append(',').Append(node.TotalBytes)
          .Append(',').Append(node.TotalAllocated)
          .Append(',').Append(node.ClusterGap)
          .Append(',').Append(pct.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
          .Append(',').Append(node.TotalFileCount)
          .Append(',').Append(node.TotalFolderCount)
          .AppendLine();
        foreach (var child in node.Children) AppendCsv(child, basis, useAllocated, sb);
    }
}
