# SymplySum

A folder size viewer for Windows: pick a drive, press START, and see which
folders hold the bytes — as bar charts, not just numbers.

Each folder shows its total size, its share of the whole, and its file count.
The bar has two layers: the solid part is the logical size, and the pale part
behind it is the **cluster gap** — space lost because every file occupies
whole clusters. Many small files quietly waste more disk than you think.

SymplySum is a clean-room revival of the FileSum concept:

- Async scanning that stays responsive on trees with tens of thousands of folders
- Cluster-aware sizes and cluster-gap display
- Optional NTFS compression awareness
- No ads, no upsells

Part of the **Symply** series by Arch-notes:

- **SymplyDiff** — text diff tool (DF.exe revival)
- **SymplyCopy** — file copy tool (Fire File Copy revival)
- **SymplySum** — folder size viewer (this repository)

## Status

Phase 1: scanning engine and basic UI. See `docs/DESIGN.md` and `docs/PLAN.md`.

## Tech

- C# / .NET Framework 4.8 + WPF (runs on Windows 11 with no extra runtime)
- No NuGet dependencies in shipped code

## License

MIT. See `LICENSE`.
