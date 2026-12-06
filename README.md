# SymplySum

フォルダ容量表示ツール（Windows 向け）。ドライブを選んで START を押すと、
どのフォルダが容量を使っているかが、数字だけでなく棒グラフで見えます。

フォルダごとに合計サイズ、全体に占める割合、ファイル数を表示します。棒は
2層構造で、濃い部分が論理サイズ、その背後の淡い部分が**クラスタギャップ**
——ファイルがクラスタ単位でディスクを占有するために生じるムダな領域です。
小さなファイルが多いフォルダでは、思った以上にディスクを浪費しています。

SymplySum は、FileSum の考え方をクリーンルームで復活させたものです。

- 数万フォルダのツリーでも固まらない非同期走査
- クラスタを考慮したサイズ表示とクラスタギャップの可視化
- NTFS 圧縮を考慮した表示（オプション）
- 広告なし、押し売りなし

Arch-notes の **Symply** シリーズのひとつです。

- **SymplyDiff** — テキスト差分ツール（DF.exe 復活）
- **SymplyCopy** — ファイルコピーツール（Fire File Copy 復活）
- **SymplySum** — フォルダ容量表示（このリポジトリ）
- **SymplyStamp** — タイムスタンプ移植ツール

## 状態

2026-12-06 に Microsoft Store で公開済み（無料）：
[SymplySum フォルダ容量表示](https://apps.microsoft.com/detail/9pj940jtvtjv)

ZIP 版は [Releases](https://github.com/Arch-notes/symplysum/releases) から入手できます
（インストール不要。スマート アプリ コントロールがオンの環境では ZIP 版が
ブロックされる場合があるため、Store 版を推奨します）。

設計メモは `docs/DESIGN.md`、計画は `docs/PLAN.md` を参照してください。

## 技術

- C# / .NET Framework 4.8 + WPF（Windows 10 / 11 で追加ランタイムなしで動作）
- 出荷コードに NuGet 依存なし

## ライセンス

MIT。`LICENSE` を参照してください。
