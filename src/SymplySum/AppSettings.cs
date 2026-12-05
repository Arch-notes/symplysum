using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace SymplySum;

/// <summary>アプリ設定。%LOCALAPPDATA%\SymplySum\settings.json に保存する。</summary>
[DataContract]
public sealed class AppSettings
{
    /// <summary>占有率がこの % 以上なら「大」の色にする（原典の既定は 10%）。</summary>
    [DataMember] public double ThresholdPercent { get; set; } = 10.0;

    /// <summary>占有率大の棒の色（ARGB）。既定は赤。</summary>
    [DataMember] public int BigColorArgb { get; set; } = unchecked((int)0xFFFF0000);

    /// <summary>占有率小の棒の色（ARGB）。既定は緑。</summary>
    [DataMember] public int SmallColorArgb { get; set; } = unchecked((int)0xFF008000);

    /// <summary>表示単位: Bytes / KB / MB / GB / Auto。</summary>
    [DataMember] public string Unit { get; set; } = "Bytes";

    /// <summary>100% の基準をドライブの使用容量にする（原典の「100%の値」）。</summary>
    [DataMember] public bool PercentBasisDriveUsed { get; set; }

    /// <summary>NTFS 圧縮ファイルは圧縮後のサイズで数える。</summary>
    [DataMember] public bool ConsiderCompression { get; set; }

    /// <summary>ツリーにファイルも表示する。</summary>
    [DataMember] public bool ShowFiles { get; set; }

    /// <summary>子フォルダをサイズ順に並べる（false なら名前順）。</summary>
    [DataMember] public bool SortBySize { get; set; } = true;

    /// <summary>起動と同時に前回の対象を調査する。</summary>
    [DataMember] public bool AutoStart { get; set; }

    [DataMember] public string LastPath { get; set; } = "";

    [OnDeserializing]
    private void OnDeserializing(StreamingContext context)
    {
        ThresholdPercent = 10.0;
        BigColorArgb = unchecked((int)0xFFFF0000);
        SmallColorArgb = unchecked((int)0xFF008000);
        Unit = "Bytes";
        PercentBasisDriveUsed = false;
        ConsiderCompression = false;
        ShowFiles = false;
        SortBySize = true;
        AutoStart = false;
        LastPath = "";
    }

    private static string SettingsPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SymplySum");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            string path = SettingsPath;
            if (!File.Exists(path)) return new AppSettings();
            using var fs = File.OpenRead(path);
            var serializer = new DataContractJsonSerializer(typeof(AppSettings));
            return (AppSettings?)serializer.ReadObject(fs) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            using var fs = File.Create(SettingsPath);
            var serializer = new DataContractJsonSerializer(typeof(AppSettings));
            serializer.WriteObject(fs, this);
        }
        catch
        {
            // 設定が保存できなくても調査自体は止めない
        }
    }
}
