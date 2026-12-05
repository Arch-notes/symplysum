using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SymplySum;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);
    }

    /// <summary>
    /// 未処理例外を %LOCALAPPDATA%\SymplySum\crash.log に残す（切り分け用）。
    /// 握り潰しはせず、記録したうえで従来どおり終了させる。
    /// </summary>
    private static void OnDispatcherUnhandledException(
        object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SymplySum");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch
        {
            // 記録に失敗しても元の例外の扱いは変えない
        }
    }
}
