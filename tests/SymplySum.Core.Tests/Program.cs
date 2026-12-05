using SymplySum.Core;

// 依存なしの簡易検証ハーネス。全ケース通過で exit 0、失敗で exit 1。
int passed = 0, failed = 0;
void Check(bool cond, string name)
{
    if (cond) { passed++; Console.WriteLine($"  ok: {name}"); }
    else { failed++; Console.WriteLine($"  FAIL: {name}"); }
}
void Eq<T>(T expected, T actual, string name) =>
    Check(EqualityComparer<T>.Default.Equals(expected, actual),
          $"{name} (expected={expected}, actual={actual})");

// ---- Allocated: クラスタ換算 ----
Eq(0L, FolderScanner.Allocated(0, 4096), "0 bytes allocates nothing");
Eq(4096L, FolderScanner.Allocated(1, 4096), "1 byte takes a whole cluster");
Eq(4096L, FolderScanner.Allocated(4096, 4096), "exactly one cluster");
Eq(8192L, FolderScanner.Allocated(4097, 4096), "one byte over takes two clusters");
Eq(123L, FolderScanner.Allocated(123, 0), "no cluster consideration -> logical size");

// ---- Scan: 実ツリーの集計 ----
string tmp = Path.Combine(Path.GetTempPath(), "symplysum-tests-" + Guid.NewGuid().ToString("N"));
string root = Path.Combine(tmp, "root");
string sub = Path.Combine(root, "sub");
string deep = Path.Combine(sub, "deep");
Directory.CreateDirectory(deep);
try
{
    File.WriteAllBytes(Path.Combine(root, "a.txt"), new byte[1]);
    File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[5000]);
    File.WriteAllBytes(Path.Combine(sub, "c.txt"), Array.Empty<byte>());
    File.WriteAllBytes(Path.Combine(deep, "d.txt"), new byte[8192]);

    var result = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 4096 });
    var r = result.Root;
    Eq(13193L, r.TotalBytes, "root total bytes");
    Eq(20480L, r.TotalAllocated, "root total allocated (4096+8192+0+8192)");
    Eq(7287L, r.ClusterGap, "root cluster gap");
    Eq(4L, r.TotalFileCount, "root total files");
    Eq(2L, r.TotalFolderCount, "root total folders (sub + deep)");
    Eq(1, r.OwnFileCount, "root own files");
    Eq(4096L, result.ClusterSize, "cluster size honored");

    var subNode = r.Children.Single(c => c.Name == "sub");
    Eq(13192L, subNode.TotalBytes, "sub total bytes");
    Eq(16384L, subNode.TotalAllocated, "sub total allocated");
    Eq(3L, subNode.TotalFileCount, "sub total files");

    // クラスタを変えてシミュレート
    var big = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 65536 });
    Eq(65536L, big.Root.Children.Single(c => c.Name == "sub").Children
        .Single(c => c.Name == "deep").TotalAllocated, "64K cluster: 8192-byte file takes 64K");

    // クラスタを考慮しない
    var plain = FolderScanner.Scan(root, new ScanOptions { ConsiderClusters = false });
    Eq(plain.Root.TotalBytes, plain.Root.TotalAllocated, "no clusters: allocated == bytes");
    Eq(0L, plain.Root.ClusterGap, "no clusters: no gap");

    // 名前順ソート
    File.WriteAllBytes(Path.Combine(root, "z.bin"), new byte[10]);
    Directory.CreateDirectory(Path.Combine(root, "aaa"));
    var byName = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 4096, SortBySize = false });
    Eq("aaa", byName.Root.Children[0].Name, "name sort: aaa first");
    var bySize = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 4096, SortBySize = true });
    Eq("sub", bySize.Root.Children[0].Name, "size sort: biggest first");

    // 中止
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    bool threw = false;
    try { FolderScanner.Scan(root, new ScanOptions(), null, cts.Token); }
    catch (OperationCanceledException) { threw = true; }
    Check(threw, "pre-cancelled scan throws");

    // ファイル保持とクラスタ再計算（シミュレーション）
    var sim = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 4096 });
    Eq(2, sim.Root.OwnFiles.Count, "own files retained (a.txt + z.bin)");
    FolderScanner.Recalculate(sim.Root, 65536);
    var direct = FolderScanner.Scan(root, new ScanOptions { ClusterSize = 65536 });
    Eq(direct.Root.TotalAllocated, sim.Root.TotalAllocated, "recalculate matches a direct 64K scan");
    FolderScanner.Recalculate(sim.Root, 4096);
    // z.bin（10B→4096）追加後の 4K 合計: 元 20480 + 4096 = 24576（aaa は空で 0）
    Eq(24576L, sim.Root.TotalAllocated, "recalculate back to 4K exact");

    // 並べ替え
    FolderScanner.SortChildren(sim.Root, bySize: false, useAllocated: true);
    Eq("aaa", sim.Root.Children[0].Name, "sort children by name");
    FolderScanner.SortChildren(sim.Root, bySize: true, useAllocated: true);
    Eq("sub", sim.Root.Children[0].Name, "sort children by size");

    // エクスポート
    string csv = ResultExporter.ToCsv(sim.Root, useAllocated: true);
    Check(csv.StartsWith("Path,Bytes,Allocated,ClusterGap,Percent,Files,Folders"), "csv header");
    Eq(5, csv.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Length, "csv rows = header + root/sub/deep/aaa");
    string text = ResultExporter.ToText(sim.Root, useAllocated: true);
    Check(text.Contains("sub") && text.Contains("Files"), "text export has folders");
}
finally
{
    try { Directory.Delete(tmp, recursive: true); } catch { }
}

Console.WriteLine($"passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;
