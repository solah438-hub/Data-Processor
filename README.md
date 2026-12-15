<h1 align="center">Data Processor</h1>
<p align="center"><strong>A local Excel data-cleaning studio for Windows</strong></p>
<p align="center"><img src="assets/readme-hero.png" alt="Dark spreadsheet sheets with a lime-highlighted row and a checkmark" width="960"></p>

Data Processor is being built for teams that need to clean spreadsheet text, verify uncertain corrections and export an auditable copy of a workbook. Document processing runs on the user's machine.

### Download for Windows

Install Data Processor on Windows 11 x64. The per-user setup includes the .NET and Windows App runtimes. In the app, use **About → Check for updates** to find newer GitHub releases. [Download Windows setup](https://github.com/solah438-hub/Data-Processor/releases/latest/download/Data-Processor-Setup-x64.exe) · [Release notes and checksum](https://github.com/solah438-hub/Data-Processor/releases/latest)

The 1.0.0 installer is unsigned. GitHub publishes a SHA-256 checksum for the setup download.

### Clean and review a workbook

1. Open **New Processing Job** and choose a file in **Workbook Explorer**. You can select several files and switch between them in the import view. Explorer supports current-folder search, sorting, file filters, list and grid layouts, favourites and recent folders.
2. Select a worksheet and enter rows, columns, ranges or cell addresses. Click cells in the workbook preview to add individual targets.
3. Optionally create a collection under **Correction Dictionary**. Enter canonical words or phrases and whole-cell replacement rules. Import words from a TXT file, the first column of a CSV, or the first visible worksheet in Excel. Export a collection and its rules as CSV for later reimport.
4. Select cleaning options, a collection and confidence thresholds. Run **Analyze selected cells** to preview decisions, then **Create review job** to save them. The bundled US and UK English word lists work offline.
5. In **Review Centre**, compare original and proposed values, edit or approve suggestions, reject or ignore them, and undo a decision if needed.
6. In **Job history**, export a verified workbook copy or recover an interrupted export. A rolled-back job can export a byte-for-byte copy of the original it was analyzed against. Open **Reports** for Excel, CSV, or PDF job reports.

Save a processing profile to reuse selections and cleaning options, or process a queue of files with the same profile. Duplicate scanning highlights candidates for inspection. SQLite stores job decisions, dictionaries and settings locally, with backup and restore in **Settings**.

The workbook exporter preserves source files and verifies a staged copy before publishing it. For XLSX and XLSM, it changes only the selected worksheet XML. Protected worksheets, digitally signed packages and unsupported text-cell encodings are blocked from editing. CSV export preserves logical records and may normalize quoting and row delimiters. Excel can recalculate formulas when the output is opened according to the workbook’s existing calculation settings.

### Screenshots

Workbook Explorer with two sample CSV files selected.

![Dark Workbook Explorer window with two CSV files selected and controls for navigation, search, and file filters](assets/screenshots/workbook-explorer.png)

Cleaning preview showing original and proposed text from a sample inventory.

![Data Processor cleaning preview with original inventory text and proposed capitalization and whitespace corrections](assets/screenshots/cleaning-preview.png)

Review Centre showing the original cell, proposed spelling and the confidence behind the suggestion.

![Review Centre with a pending correction and a side-by-side comparison](assets/screenshots/review-centre.png)

Job history after publishing a verified workbook copy.

![Job history with the exported workbook, recovery controls and correction audit](assets/screenshots/job-history.png)

### Build from source

On Windows 11 x64 with the .NET 10 SDK installed, run the following from the repository root in PowerShell.

```powershell
dotnet build DataProcessor.slnx -c Release
dotnet test DataProcessor.slnx -c Release
dotnet run --project src/DataProcessor.Desktop -c Release
```

Build the per-user setup with Inno Setup 6.7.4 and PowerShell 7 by running `./installer/build-setup.ps1 -Compiler 'C:\path\to\ISCC.exe'`. Setup output and its SHA-256 file are written to `artifacts/setup`.

Settings and diagnostic logs live under `%LOCALAPPDATA%\Data Processor`. Diagnostic entries record operation names and exception types. Development smoke tests can set `DATA_PROCESSOR_APP_DATA` to use a separate local database.

Offline spelling includes data from Kevin Atkinson's English Speller Database. [Source word lists](https://github.com/en-wl/wordlist-diff/tree/rel-2026.02.25) · [Copyright and permissions](src/DataProcessor.Cleaning/Lexicons/Copyright)

[Architecture and milestones](docs/architecture.md) · [Changelog](CHANGELOG.md) · [GitHub Releases](https://github.com/solah438-hub/Data-Processor/releases)

Created by Ahmed Solah.

<details>
<summary>Artwork credit</summary>

The cover and [app and setup illustrations](assets/illustrations/) were generated with ImageGen. The prompts use matte charcoal spreadsheet sheets and lime highlights for an import tray, side-by-side review, a verification tile and a portrait for the installer.

</details>
