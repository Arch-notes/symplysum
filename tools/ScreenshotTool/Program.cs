using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

// Store 提出用スクリーンショット撮影ツール（FlaUI / UI Automation）。
// 使い方: symplysum-screenshot-tool <SymplySum.exe のパス> <出力フォルダ> [サンプルフォルダ]
// 個人の PC 環境が映らないよう、CI ランナー上で中立なパスのダミーデータを生成し、
// 設定ファイル（%LOCALAPPDATA%\SymplySum\settings.json）を先に置いて
// 「起動時自動調査」で走査させる。結果一覧 / オプション / ファイル表示の3枚を撮る。
// 全て撮れれば exit 0、失敗で exit 1。

int failed = 0;
void Section(string name, Action body)
{
    try { body(); }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FAIL: section '{name}' threw: {ex.GetType().Name}: {ex.Message}");
    }
}

T? WaitFor<T>(Func<T?> probe, int seconds = 30) where T : class
{
    var deadline = DateTime.Now.AddSeconds(seconds);
    while (DateTime.Now < deadline)
    {
        var result = probe();
        if (result is not null) return result;
        Thread.Sleep(500);
    }
    return null;
}

AutomationElement? ById(AutomationElement root, string id) =>
    root.FindFirstDescendant(cf => cf.ByAutomationId(id));

AutomationElement? ButtonByName(AutomationElement root, string name) =>
    root.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
        .FirstOrDefault(b => b.Name == name);

if (args.Length < 2)
{
    Console.WriteLine("usage: symplysum-screenshot-tool <path to SymplySum.exe> <output dir> [samples dir]");
    return 2;
}
var exe = Path.GetFullPath(args[0]);
var outDir = Path.GetFullPath(args[1]);
var samplesDir = args.Length >= 3 ? args[2] : @"C:\SymplySumSamples";
Directory.CreateDirectory(outDir);

// ---------- サンプルデータ生成（中立なパスにダミー内容だけを置く） ----------
if (Directory.Exists(samplesDir)) Directory.Delete(samplesDir, recursive: true);
Directory.CreateDirectory(samplesDir);

void BigFile(string rel, long bytes)
{
    var path = Path.Combine(samplesDir, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
    fs.SetLength(bytes);
}

void SmallTextFiles(string relDir, string prefix, int count, int approxBytes)
{
    var dir = Path.Combine(samplesDir, relDir);
    Directory.CreateDirectory(dir);
    var body = new string('あ', approxBytes / 2);
    for (int i = 1; i <= count; i++)
        File.WriteAllText(Path.Combine(dir, $"{prefix}_{i:D3}.txt"), body, Encoding.UTF8);
}

const long MB = 1024 * 1024;
BigFile(@"動画\rec_01.mp4", 150 * MB);
BigFile(@"動画\rec_02.mp4", 110 * MB);
BigFile(@"動画\rec_03.mp4", 70 * MB);
BigFile(@"動画\録画済み\show_01.mp4", 45 * MB);
BigFile(@"動画\録画済み\show_02.mp4", 30 * MB);
BigFile(@"バックアップ\backup_2026.zip", 180 * MB);
BigFile(@"バックアップ\backup_2025.zip", 120 * MB);
for (int i = 1; i <= 30; i++) BigFile($@"写真\IMG_{i:D4}.jpg", 3 * MB + i * 65536);
for (int i = 1; i <= 8; i++) BigFile($@"音楽\track{i:D2}.flac", 22 * MB);
BigFile(@"ダウンロード\installer.exe", 55 * MB);
BigFile(@"ダウンロード\archive.zip", 18 * MB);
// 小さいファイルの山 → クラスタギャップ（棒の白抜き）が見えるようにする
SmallTextFiles(@"文書", "report", 120, 1200);
SmallTextFiles(@"文書\仕事", "doc", 80, 900);
SmallTextFiles(@"文書\プライベート", "note", 40, 1500);
Console.WriteLine($"samples ready under {samplesDir}");

// ---------- 設定ファイル（起動時自動調査＋対象パス）を先に置く ----------
void WriteSettings(bool showFiles)
{
    var dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SymplySum");
    Directory.CreateDirectory(dir);
    // DataContractJsonSerializer はメンバーをアルファベット順で読み書きする。
    // 順序が違うと読み込みに失敗して既定値に戻るため、必ずこの順で書くこと
    var json = "{"
        + "\"AutoStart\":true,"
        + "\"BigColorArgb\":-65536,"
        + "\"ConsiderCompression\":false,"
        + "\"LastPath\":\"" + samplesDir.Replace("\\", "\\\\") + "\","
        + "\"PercentBasisDriveUsed\":false,"
        + $"\"ShowFiles\":{(showFiles ? "true" : "false")},"
        + "\"SmallColorArgb\":-16744448,"
        + "\"SortBySize\":true,"
        + "\"ThresholdPercent\":10.0,"
        + "\"Unit\":\"Bytes\""
        + "}";
    File.WriteAllText(Path.Combine(dir, "settings.json"), json, new UTF8Encoding(false));
}

// ---------- 画面解像度（ランナーが小さい場合は変更を試みる） ----------
{
    var (sw, sh) = DisplaySettings.Current();
    Console.WriteLine($"screen: {sw}x{sh}");
    if (sw > 0 && sw < 1600)
    {
        foreach (var (w, h) in new[] { (1920, 1080), (1600, 900), (1366, 768) })
        {
            if (w >= sw && DisplaySettings.TrySet(w, h))
            {
                Thread.Sleep(2000);
                var (nw, nh) = DisplaySettings.Current();
                Console.WriteLine($"screen changed: {nw}x{nh}");
                if (nw >= 1280) break;
            }
        }
    }
}

// ---------- 撮影 ----------
using var automation = new UIA3Automation();

void SizeMainWindow(Window window)
{
    var (sw, sh) = DisplaySettings.Current();
    int targetW = Math.Min(1500, sw > 0 ? sw : 1500);
    int targetH = Math.Min(950, sh > 0 ? sh : 950);
    try
    {
        var transform = window.Patterns.Transform.PatternOrDefault;
        if (transform is not null)
        {
            transform.Move(0, 0);
            transform.Resize(targetW, targetH);
        }
    }
    catch (Exception ex) { Console.WriteLine($"  diag: resize failed: {ex.Message}"); }
    Thread.Sleep(800);
    var rect = window.BoundingRectangle;
    Console.WriteLine($"  window size: {rect.Width}x{rect.Height}");
    if (rect.Width < 1280 || rect.Height < 720)
    {
        try { window.Patterns.Window.PatternOrDefault?.SetWindowVisualState(WindowVisualState.Maximized); } catch { /* ignore */ }
        Thread.Sleep(800);
        rect = window.BoundingRectangle;
        Console.WriteLine($"  window size (maximized): {rect.Width}x{rect.Height}");
    }
}

void Shot(AutomationElement target, string fileName)
{
    Thread.Sleep(700); // 描画の安定待ち
    var path = Path.Combine(outDir, fileName);
    Capture.Element(target).ToFile(path);
    Console.WriteLine($"  shot: {fileName} ({new FileInfo(path).Length:N0} bytes)");
}

// UI テストと同じく、ValuePattern.SetValue（原子的）を優先してテキストを設定する
bool SetText(AutomationElement root, string id, string text)
{
    var el = ById(root, id) ?? throw new InvalidOperationException($"element {id} not found");
    for (int i = 0; i < 3; i++)
    {
        try
        {
            var v = el.Patterns.Value.PatternOrDefault;
            if (v is not null) v.SetValue(text);
            else { el.Focus(); el.AsTextBox().Enter(text); }
        }
        catch { /* リトライへ */ }
        Thread.Sleep(300);
        try { if (el.AsTextBox().Text == text) return true; } catch { /* リトライへ */ }
    }
    Console.WriteLine($"  diag: SetText {id} did not stick");
    return false;
}

(Application app, Window window) LaunchAndScan()
{
    var app = Application.Launch(exe);
    var window = app.GetMainWindow(automation, TimeSpan.FromSeconds(30))
        ?? throw new InvalidOperationException("main window did not appear");
    SizeMainWindow(window);

    string? Label() => ById(window, "CurrentFolderLabel")?.Name;
    Console.WriteLine($"  label after launch: '{Label()}'");

    // 起動時自動調査が効いていない場合は、UI から直接開始する（保険）
    Thread.Sleep(3000);
    var label = Label();
    if (label is null || (!label.Contains("調査中") && label != "完了"))
    {
        Console.WriteLine("  diag: auto-start not in effect, driving the UI directly");
        SetText(window, "PathBox", samplesDir);
        ById(window, "StartButton")?.AsButton().Invoke();
    }

    var done = WaitFor(() =>
    {
        var el = ById(window, "CurrentFolderLabel");
        return el is not null && el.Name == "完了" ? el : null;
    }, 60);
    if (done is null)
    {
        DumpDiagnostics(app);
        throw new InvalidOperationException($"scan did not finish (label: '{Label()}')");
    }
    Console.WriteLine("  scan finished");
    return (app, window);
}

// 失敗時の切り分け用: 同一プロセスの全トップレベルウィンドウ（モーダルの
// メッセージボックス等）とそのテキストを出し、画面全体も撮って残す
void DumpDiagnostics(Application app)
{
    try
    {
        var desktop = automation.GetDesktop();
        foreach (var w in desktop.FindAllChildren(cf => cf.ByControlType(ControlType.Window)))
        {
            int pid = 0;
            try { pid = w.Properties.ProcessId.ValueOrDefault; } catch { /* ignore */ }
            if (pid != app.ProcessId) continue;
            Console.WriteLine($"  diag window: '{w.Name}' class={w.ClassName}");
            foreach (var t in w.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)))
                Console.WriteLine($"    text: '{t.Name}'");
        }
        var path = Path.Combine(outDir, "diag-screen.png");
        Capture.Screen(1).ToFile(path);
        Console.WriteLine($"  diag screen saved: {path}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  diag failed: {ex.GetType().Name}: {ex.Message}");
    }
}

// ツリー行の自前の名前（ヘッダー先頭のテキスト）で探して展開する
void ExpandFolder(Window window, string name)
{
    var items = window.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem));
    foreach (var item in items)
    {
        var firstText = item.FindFirstDescendant(cf => cf.ByControlType(ControlType.Text));
        if (firstText is not null && firstText.Name == name)
        {
            item.Patterns.ExpandCollapse.PatternOrDefault?.Expand();
            Thread.Sleep(1200); // 子の分割読み込みの完了待ち
            Console.WriteLine($"  expanded: {name}");
            return;
        }
    }
    Console.WriteLine($"  diag: tree item not found: {name}");
}

// 起動1回目: 結果一覧 / オプション画面
WriteSettings(showFiles: false);
{
    var (app, window) = LaunchAndScan();
    try
    {
        Section("results", () =>
        {
            ExpandFolder(window, "動画");
            Shot(window, "01-results.png");
        });

        Section("options dialog", () =>
        {
            // サブメニューの項目はメニューを開くまで UIA ツリーに現れない
            var settingsMenu = window.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem))
                .FirstOrDefault(m => m.Name.Contains("設定"))
                ?? throw new InvalidOperationException("settings menu not found");
            var ec = settingsMenu.Patterns.ExpandCollapse.PatternOrDefault;
            if (ec is not null) ec.Expand(); else settingsMenu.Patterns.Invoke.PatternOrDefault?.Invoke();
            Thread.Sleep(700);
            var menu = WaitFor(() => window.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem))
                .FirstOrDefault(m => m.Name.Contains("オプション")), 10)
                ?? throw new InvalidOperationException("options menu item not found");
            menu.Patterns.Invoke.PatternOrDefault?.Invoke();
            // モーダルダイアログはトップレベル一覧に出ないことがあるので、
            // モーダル一覧とデスクトップ（同一プロセス）も含めて探す
            var dlg = WaitFor(() =>
            {
                try
                {
                    var candidates = new List<Window>();
                    try { candidates.AddRange(window.ModalWindows); } catch { /* ignore */ }
                    try { candidates.AddRange(app.GetAllTopLevelWindows(automation)); } catch { /* ignore */ }
                    try
                    {
                        foreach (var w in automation.GetDesktop()
                            .FindAllChildren(cf => cf.ByControlType(ControlType.Window)))
                        {
                            int pid = 0;
                            try { pid = w.Properties.ProcessId.ValueOrDefault; } catch { /* ignore */ }
                            if (pid == app.ProcessId) candidates.Add(w.AsWindow());
                        }
                    }
                    catch { /* ignore */ }
                    return candidates.FirstOrDefault(w => (w.Title ?? "").Contains("オプション"));
                }
                catch { return null; }
            }, 15) ?? throw new InvalidOperationException("options dialog did not open");
            Shot(window, "02-options.png");
            var close = ButtonByName(dlg, "キャンセル") ?? ButtonByName(dlg, "OK");
            if (close is not null) close.AsButton().Invoke();
            else dlg.Patterns.Window.PatternOrDefault?.Close();
            Thread.Sleep(500);
        });
    }
    finally
    {
        try { app.Close(); } catch { /* ignore */ }
    }
}

// 起動2回目: ファイル表示オン（文書フォルダを展開してファイル行を見せる）
WriteSettings(showFiles: true);
{
    var (app, window) = LaunchAndScan();
    try
    {
        Section("files view", () =>
        {
            ExpandFolder(window, "文書");
            Shot(window, "03-files.png");
        });
    }
    finally
    {
        try { app.Close(); } catch { /* ignore */ }
    }
}

var expected = new[] { "01-results.png", "02-options.png", "03-files.png" };
foreach (var name in expected)
{
    var path = Path.Combine(outDir, name);
    if (!File.Exists(path) || new FileInfo(path).Length == 0)
    {
        failed++;
        Console.WriteLine($"  FAIL: missing output {name}");
    }
}
Console.WriteLine(failed == 0 ? "SCREENSHOTS DONE" : $"SCREENSHOTS INCOMPLETE ({failed})");
return failed == 0 ? 0 : 1;

// 画面解像度の取得・変更（GitHub ランナーの仮想ディスプレイ向け）。
// 変更できなければそのまま進み、ウィンドウ最大化で代替する。
internal static class DisplaySettings
{
    private const int EnumCurrentSettings = -1;
    private const int CdsUpdateRegistry = 0x00000001;
    private const int DispChangeSuccessful = 0;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DevMode lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DevMode lpDevMode, IntPtr hwnd, int dwflags, IntPtr lParam);

    private static DevMode NewDevMode() => new()
    {
        dmDeviceName = string.Empty,
        dmFormName = string.Empty,
        dmSize = (short)Marshal.SizeOf(typeof(DevMode)),
    };

    public static (int Width, int Height) Current()
    {
        var dm = NewDevMode();
        return EnumDisplaySettings(null, EnumCurrentSettings, ref dm)
            ? (dm.dmPelsWidth, dm.dmPelsHeight)
            : (0, 0);
    }

    public static bool TrySet(int width, int height)
    {
        var dm = NewDevMode();
        if (!EnumDisplaySettings(null, EnumCurrentSettings, ref dm)) return false;
        dm.dmPelsWidth = width;
        dm.dmPelsHeight = height;
        dm.dmFields = DmPelsWidth | DmPelsHeight;
        return ChangeDisplaySettingsEx(null, ref dm, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero)
            == DispChangeSuccessful;
    }
}
