# Changelog

## 1.0.0 · In development

- Documented the toolchain, workbook integrity boundaries, local storage and GitHub update design.
- Added a native dark WinUI shell with Dashboard, Settings and About views.
- Added SQLite-backed export-folder preferences and local diagnostics, with tests covering persistence and newer schema protection.
- Added read-only XLSX, XLSM and CSV import, worksheet selection, a sparse cell preview and target highlighting. Tests verify the source bytes after preview and cover formulas, hidden sheets, quoted CSV values and mixed target ranges.
