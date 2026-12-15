# Data Processor architecture

Data Processor is a Windows desktop utility by Ahmed Solah. Its processing pipeline runs offline. A separate update client connects to the project's public GitHub Releases feed and has no access to the workbook or the local audit store.

## Technical audit

| Area | Decision |
| --- | --- |
| Desktop | Use C# on .NET 10 LTS and the Windows App SDK 2.7.2 stable line. Start with unpackaged, self-contained Windows 11 x64 delivery. Preserve the Windows caption buttons, system menu, snap layouts and DPI behavior through the native WinUI title bar. [Support policy](https://dotnet.microsoft.com/en-us/platform/support/policy) · [WinUI package](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.2) · [Title bar](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/title-bar) |
| MVVM and dependency injection | Use CommunityToolkit.Mvvm and Microsoft.Extensions.DependencyInjection. Keep WinUI dispatch, focus, pickers and drag-and-drop in the desktop project. Use plain .NET projects for processing and persistence so their tests can run independently of WinUI. [MVVM Toolkit](https://github.com/CommunityToolkit/dotnet) · [Dependency injection](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection) |
| Excel | ClosedXML is actively maintained and MIT-licensed. Its whole-workbook object model is useful for creating reports, but import and export need stronger preservation guarantees, especially for XLSM. Use the MIT-licensed Open XML SDK for typed workbook reads and validation and a targeted ZIP/XML edit for worksheet writes. Copy all other ZIP entries without changing their uncompressed bytes. Run compatibility fixtures before advertising preservation. [ClosedXML](https://github.com/ClosedXML/ClosedXML) · [XLSM drawing round-trip issue](https://github.com/ClosedXML/ClosedXML/issues/1625) · [Open XML SDK](https://github.com/dotnet/Open-XML-SDK) |
| CSV | Use CsvHelper for quoted fields, embedded line breaks and bounded record parsing. The package offers MS-PL or Apache-2.0 licensing. [CsvHelper package and license](https://www.nuget.org/packages/CsvHelper/34.1.0) |
| Offline spelling | Bundle US and UK (-ise) plain word lists from the English Speller Database's `rel-2026.02.25` generated data release. Keep the upstream notice in the repository and include it in the app output. Plain word lists cover known words and letter-level typos. Spelling suggestions require review. [Generated word lists](https://github.com/en-wl/wordlist-diff/tree/rel-2026.02.25) · [Redistribution notice](../src/DataProcessor.Cleaning/Lexicons/Copyright) |
| Fuzzy matching | Use Unicode normalization, exact replacement pairs, bounded edit distance with transposition, Jaro–Winkler and token similarity. Keep scoring rules auditable in the app. Fastenshtein is MIT-licensed but covers only ordinary Levenshtein distance, so it would still leave the transposition and ambiguity rules to implement. [Fastenshtein](https://www.nuget.org/packages/Fastenshtein/) |
| Persistence | Store settings, job summaries, dictionary entries and correction decisions with Microsoft.Data.Sqlite, using versioned migrations and transactional writes. Validate backups before restore. Use SQLite's online backup API. [Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.16) · [Backup](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup) · [SQLite public domain](https://sqlite.org/copyright.html) |
| Visuals | Animate UI uses React/Vue and Motion. Implement equivalent hover and press motion on native icons and respect the Windows animation preference. Use original generated raster illustrations across the app, README and installer. [Animate UI](https://animate-ui.com/docs/installation) · [Windows animation preference](https://learn.microsoft.com/en-us/uwp/api/windows.ui.viewmanagement.uisettings.animationsenabled) |
| Installer | Use Inno Setup 6.7+ for its built-in dark mode, custom artwork, HiDPI layout and upgrade/uninstall handling. The vendor requests commercial licenses for commercial users. NSIS is a permissive alternative that would require more custom UI work to match the design. [Inno dark mode](https://jrsoftware.org/files/is6-whatsnew.htm) · [Inno commercial terms](https://jrsoftware.org/inno-setup/purchase) · [NSIS license](https://nsis.sourceforge.io/License) |
| Reports | Open XML writes XLSX reports, a quoted UTF-8 writer produces CSV, and the MIT-licensed PDFsharp/MigraDoc 6.2.4 renders paginated PDFs using Windows fonts. The integration tests open the report files and verify CSV formula neutralization. [PDFsharp 6.2.4 license](https://github.com/empira/PDFsharp/blob/v6.2.4/LICENSE) |
| Updates | An explicit check in About queries the HTTPS release feed. The updater accepts only stable versions newer than the installed version, the exact Windows x64 asset path, and a published SHA-256 digest. The app verifies the installer during download and before handing it to Windows at the user's request. Authenticode signing requires the publisher's signing credentials. [Releases API](https://docs.github.com/en/rest/releases/releases#get-the-latest-release) · [Assets API](https://docs.github.com/en/rest/releases/assets#get-a-release-asset) |

## Workbook boundaries

Read the source without modifying it and record a content hash at analysis. Verify that hash when resuming or exporting. Inspect only the union of selected targets. Skip formula and structured values during text cleaning. Use a sparse preview and a cancellable background pipeline. Keep accepted changes and original values in the audit database without copying the whole workbook.

Exports stage beside the requested output path. The exporter validates existing cell values, copies the other ZIP parts unchanged, reopens and verifies the staged file, and publishes it through a same-directory rename that fails if the destination already exists. Encrypted or protected workbooks and package-level digital signatures block editing. Macro-enabled output keeps its extension and unchanged VBA parts. Macros are never invoked. A rollback exports the verified source byte-for-byte. XLSX/XLSM integration fixtures verify the package and cell contents with Open XML. CSV checks compare the complete logical record sequence.

## Milestones and verification

1. Research the toolchain and write down the integrity and release constraints.
2. Build a WinUI desktop shell, MVVM, dependency injection, SQLite migrations, local settings and diagnostic logging. Verify the Release build and launch.
3. Implement import, worksheet previews, selection and safe export. Test range overlap, hidden rows, formulas, XLSM and untouched package entries.
4. Add normalization, dictionaries, spelling, scoring and replacement rules. Calibrate using the example corrections and ambiguous cases.
5. Add the wizard, preview, review decisions, resumable history and report exports. Test cancel, interrupted runs and source changes before export.
6. Add batch jobs, profiles, duplicates, keyboard navigation, filtering, retention and backup/restore.
7. Integrate generated illustrations, interaction motion and accessibility. Audit resizing, scaling, snapping and keyboard navigation.
8. Build the branded installer and GitHub update flow. Verify a clean installation, upgrade, uninstall and release asset verification before publishing.

## Release status

`1.0.0` is the first release. The Windows 11 x64 setup is self-contained and installs per user with Inno Setup. To rebuild it, run the tests and use `installer/build-setup.ps1`. After the release commit and its `v1.0.0` tag are pushed, `installer/publish-release.ps1` uploads setup and its checksum to a draft, verifies the asset digests returned by GitHub, and publishes the verified release. The first setup is unsigned.

The publish target explicitly includes the application's resource index and compiled XAML in the self-contained payload. [Windows App SDK publish issue](https://github.com/microsoft/WindowsAppSDK/issues/6720)

## Job recovery

The SQLite database stores the original SHA-256, exact target configuration, changed-cell values and decisions. It contains no complete workbook copy. Review and batch approval actions run in a transaction and produce an audit trail. Workbook export records track a destination and a revision. Recovery can rebuild an interrupted staging file from the same revision or verify and publish a completed staging file. When a crash occurs after the rename, the journal can be reconciled against the published file's checksum.

## Workbook Explorer

Workbook Explorer uses its own dark WinUI window with a themed native caption and system caption controls. A shared request defines allowed extensions, single or multiple selection, and file or folder mode. Import, dictionary transfer and export-folder settings use the same service. The system picker remains available for brokered or unavailable locations.

The explorer enumerates one folder on a background thread and keeps directory navigation history in memory. It stores only favourite and recent folder paths and the layout preference in SQLite. Native ListView and GridView virtualize the displayed items. Search and filters operate within the current folder. Folder access uses the caller's regular Windows permissions. [WinUI title bar](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/title-bar) · [List and grid virtualization](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/listview-and-gridview)

## Phase 4 matching behavior

The engine guards structured inputs, applies explicit whole-cell rules first and recognizes exact canonical dictionary text before considering approximate candidates. Case, whitespace and Unicode normalization account for visually equivalent inputs. The candidate score uses Levenshtein distance, adjacent transposition distance, Jaro–Winkler similarity, repeated letters and token ordering. Ambiguity, substitutions and token reordering can require review even when the best score exceeds the automatic threshold. Offline spelling suggestions always require review. Dates, numbers and formula or identifier-like text are excluded from automatic text cleaning. The preview skips rich-text Excel cells to protect their formatting.
