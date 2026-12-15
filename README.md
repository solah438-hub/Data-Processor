<h1 align="center">Data Processor</h1>
<p align="center"><strong>A local Excel data-cleaning studio for Windows</strong></p>
<p align="center"><img src="assets/readme-hero.png" alt="Dark spreadsheet sheets with a lime-highlighted row and a checkmark" width="960"></p>

Data Processor is being built for teams that need to clean spreadsheet text, verify uncertain corrections and export an auditable copy of a workbook. Document processing runs on the user's machine.

### Development status

The development build has a native dark Windows shell, SQLite-backed settings, and read-only import and preview for XLSX, XLSM and comma-delimited CSV. Select a worksheet, then highlight targets by entering rows, columns, ranges or cell addresses. You can also pick individual cells in the preview.

Cleaning, corrected exports, review, reports, setup and in-app updates are in development. The first planned release is `1.0.0`.

| Planned workflow | What it will cover |
| --- | --- |
| Import and select | Open an Excel workbook or CSV, preview its contents and choose exact cells, ranges, rows or columns. |
| Clean and match | Normalize inconsistent text, apply explicit rules and find likely variants of terms in a local dictionary. |
| Review and export | Approve or edit uncertain matches, export a separate workbook and generate an audit report. |

### Build the development version

On Windows 11 x64 with the .NET 10 SDK installed, run the following from the repository root in PowerShell.

```powershell
dotnet build DataProcessor.slnx -c Release
dotnet test DataProcessor.slnx -c Release
dotnet run --project src/DataProcessor.Desktop -c Release
```

Settings and diagnostic logs live under `%LOCALAPPDATA%\Data Processor`. Diagnostic entries record operation names and exception types.

[Architecture and milestones](docs/architecture.md) · [Changelog](CHANGELOG.md) · [GitHub Releases](https://github.com/solah438-hub/Data-Processor/releases)

Created by Ahmed Solah.

<details>
<summary>Artwork credit</summary>

The cover was generated with the built-in ImageGen tool using a prompt for a panoramic charcoal-and-lime editorial illustration of two matte spreadsheet sheets, a highlighted row and a check tile.

</details>
