# Changelog

## 1.0.0 · 2026-12-15

- Documented the toolchain, workbook integrity boundaries, local storage and GitHub update design.
- Added a native dark WinUI shell with Dashboard, Settings and About views.
- Added SQLite-backed export-folder preferences and local diagnostics, with tests covering persistence and newer schema protection.
- Added read-only XLSX, XLSM and CSV import, worksheet selection, a sparse cell preview and target highlighting. Tests verify the source bytes after preview and cover formulas, hidden sheets, quoted CSV values and mixed target ranges.
- Added cancellable offline analysis of selected text cells, configurable whitespace and capitalization, explicit replacement rules, named correction collections, fuzzy match scoring and English spelling suggestions.
- Added Workbook Explorer as the default file and folder picker, with local navigation history, favourites, recent folders, filters, sorting, list and grid views, multi-selection and a Windows picker fallback.
- Added persisted review jobs, approval and undo, correction audit history, rollback, verified workbook output, interrupted-export recovery and job reports in PDF, Excel and CSV.
- Added reusable processing profiles, batch jobs and consolidated CSV reports, duplicate detection, filtering, SQLite backup and restore, and workspace preferences.
- Added native navigation motion, original workspace and installer illustrations, a self-contained Windows setup and SHA-256 verification for GitHub updates.
