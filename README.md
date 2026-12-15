<h1 align="center">Data Processor</h1>
<p align="center"><strong>A local Excel data-cleaning studio for Windows</strong></p>
<p align="center"><img src="assets/readme-hero.png" alt="Dark spreadsheet sheets with a lime-highlighted row and a checkmark" width="960"></p>

Data Processor is being built for teams that need to clean spreadsheet text, verify uncertain corrections and export an auditable copy of a workbook. Document processing runs on the user's machine.

### Development status

The development build has a native dark Windows shell, SQLite-backed correction dictionaries and read-only analysis for XLSX, XLSM and comma-delimited CSV.

1. Open **New Processing Job** and choose a file in **Workbook Explorer**. You can select several files and switch between them in the import view. Explorer supports current-folder search, sorting, file filters, list and grid layouts, favourites and recent folders.
2. Select a worksheet and enter rows, columns, ranges or cell addresses. Click cells in the workbook preview to add individual targets.
3. Optionally create a collection under **Correction Dictionary**. Enter canonical words or phrases and whole-cell replacement rules. Import words from a TXT file, the first column of a CSV, or the first visible worksheet in Excel. Export a collection and its rules as CSV for later reimport.
4. Select cleaning options, a collection and confidence thresholds. Run **Analyze selected cells** to see automatic and review suggestions. The bundled English (US) and English (UK) word lists work offline.

Workbook changes, a persistent review workflow, reports, automatic batch processing, setup and in-app updates are in development. The first planned release is `1.0.0`.

### Screenshots

Workbook Explorer with two sample CSV files selected.

![Dark Workbook Explorer window with two CSV files selected and controls for navigation, search, and file filters](assets/screenshots/workbook-explorer.png)

Cleaning preview showing original and proposed text from a sample inventory.

![Data Processor cleaning preview with original inventory text and proposed capitalization and whitespace corrections](assets/screenshots/cleaning-preview.png)

### Build the development version

On Windows 11 x64 with the .NET 10 SDK installed, run the following from the repository root in PowerShell.

```powershell
dotnet build DataProcessor.slnx -c Release
dotnet test DataProcessor.slnx -c Release
dotnet run --project src/DataProcessor.Desktop -c Release
```

Settings and diagnostic logs live under `%LOCALAPPDATA%\Data Processor`. Diagnostic entries record operation names and exception types.

Offline spelling includes data from Kevin Atkinson's English Speller Database. [Source word lists](https://github.com/en-wl/wordlist-diff/tree/rel-2026.02.25) · [Copyright and permissions](src/DataProcessor.Cleaning/Lexicons/Copyright)

[Architecture and milestones](docs/architecture.md) · [Changelog](CHANGELOG.md) · [GitHub Releases](https://github.com/solah438-hub/Data-Processor/releases)

Created by Ahmed Solah.

<details>
<summary>Artwork credit</summary>

The cover was generated with the built-in ImageGen tool using a prompt for a panoramic charcoal-and-lime editorial illustration of two matte spreadsheet sheets, a highlighted row and a check tile.

</details>
