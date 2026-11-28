# Install Script Generator

[![Build Windows x64](https://github.com/netdaemon91/Install-Script-Generator/actions/workflows/build.yml/badge.svg)](https://github.com/netdaemon91/Install-Script-Generator/actions/workflows/build.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Windows](https://img.shields.io/badge/platform-Windows%20x64-0078D6)
![MIT](https://img.shields.io/badge/license-MIT-green)

A Windows utility that scans folders and generates installation scripts. Originally created with AutoPlay Media Studio, now rebuilt in **C# / .NET 10 / WPF**.

> **Status:** 2.0.0-alpha.7 — advanced installer workflow and all-in-one bundles are implemented; UI validation on real Windows desktops is still recommended.

## Features

- Discover EXE, MSI, BAT, CMD, PS1, REG, VBS and AU3 files, and optionally custom extensions.
- Recursive scanning, cancellation, inaccessible-folder handling, sorted results and virtualized file table.
- Memory-friendly preview limited to 60 entries; full script output is streamed to disk without re-reading it after each command.
- Live statistics for total files, distinct folders, cumulative file size and elapsed scan time; a richer 3-column dashboard with neon accents and a gradient header.
- Include/exclude individual scanned files or use Select all / Select none. Script previews and exports contain only included files; search filtering changes visibility, not export selection.
- Open the scanned folder or selected file's containing folder in Windows Explorer.
- Export BAT, CMD or PowerShell (.ps1), with path selection and optional progress output or completion popup.
- Provide installer-specific command-line switches for each file, manually move installers up/down, and save/load/delete named presets.
- Optional diagnostic log (`isg-install.log`) records execution order, timestamps and exit codes. An optional stop-on-error mode exits on failures; exit code 3010 (restart requested) is treated as non-fatal.
- Create standard launcher EXEs **or** single-file all-in-one EXEs embedding selected installers as a compressed ZIP payload with a SHA-256 integrity manifest.
- Dedicated handlers for MSI, REG, VBS and AU3 (AutoIt must be installed for AU3 files).
- German and English interface, redesigned three-panel dashboard, searchable results, high-contrast Dark/Light Combobox controls, About dialog, website and repository links.
- GitHub Actions Windows x64 build, including a self-contained distributable application.

## Get started

Open the [Actions page](https://github.com/netdaemon91/Install-Script-Generator/actions/workflows/build.yml), select a successful **Build Windows x64** run and download the Windows artifact, or build from source:

```powershell
dotnet build .\src\InstallScriptGenerator\InstallScriptGenerator.csproj -c Release
dotnet publish .\src\InstallScriptGenerator\InstallScriptGenerator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Requires **Windows 10/11** to run. Building locally requires the **.NET 10 SDK** and Windows desktop targeting support.

## Safety and limitations

- **Inspect all generated commands before running them.** This program does not install software automatically when scanning or exporting.
- EXE and MSI files may require application-specific switches. Arguments are passed exactly as entered, never guessed or automatically made silent. Avoid untrusted command-line arguments and review generated scripts.
- Unknown custom file types are included in search results but exported as skipped/warning entries.
- PS1 files are subject to the target machine's PowerShell execution policy.
- BAT/CMD/PS1 scripts and standard launcher EXEs do not embed software packages. Only the **All-in-one EXE bundle** option includes the selected source files.
- Some uncommon command-interpreter metacharacters in file paths may require manual verification. Test exported scripts on sample data before relying on them.
- **Path modes (alpha.4):** When "Use full original file paths" is unchecked, all installer filenames are resolved directly beside the generated BAT/CMD/PS1/EXE (portable folder mode, no preserved subdirectories). The app does **not** copy files in these modes. When checked, the original absolute installer paths are used. Export will warn if the external files are not next to the exported file and will block duplicate basenames in portable mode.

## Serial / product key management

Click a discovered file to edit its product key. Choose **Save**, **Remove**, or **Copy** to the Windows clipboard. Per-file serials are also saved automatically when changing the selected file or exporting. They are stored as unencrypted, locally readable JSON in `%LOCALAPPDATA%\\InstallScriptGenerator\\serials.json`, by the source file's absolute path.

To reproduce the original AMS v1.3 behavior, enable **Copy serials before launching installers**. The exported script copies the associated key to the clipboard immediately before invoking each installer. PowerShell scripts contain the key as readable text; BAT/CMD uses reversible Base64 encoding for proper command-line escaping. This is **not encryption**: anyone with the exported script can recover the serials. The preview hides key contents, and a warning appears before export. Do not publish generated scripts containing real product keys.

## EXE launcher export (alpha.3)

Select **EXE launcher (.exe)** under export format. The generator embeds the PowerShell installation instructions directly in a standalone Windows x64 executable. The EXE requires no additional .NET runtime or Visual Studio installation on the destination machine. Each installer referenced by the launcher must still be available in its original relative location, or must be reachable by absolute path when that option is selected. For a fully portable bundle with embedded installers, choose **All-in-one EXE bundle** instead.

The launcher executes the embedded installation script using Windows PowerShell. License keys are recoverable from the exported EXE, just as they are from exported scripts. Only run installers from sources you trust.

To build the launcher template locally before building the WPF application:

```powershell
dotnet publish tools/InstallerLauncher/InstallerLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o src/InstallScriptGenerator/Assets
dotnet publish src/InstallScriptGenerator/InstallScriptGenerator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The GitHub Actions workflow creates and packages the template automatically.

## UI contrast changes in alpha.5

The selected and dropdown texts in German/English and export-format ComboBoxes now use an explicit high-contrast theme brush. Selection uses a green-tinted background in both themes. Checkboxes use green check marks, and the primary buttons retain green hover styling instead of turning into dark secondary buttons. Theme switching also updates all of these brushes at runtime.

## Roadmap

- [x] Migrate original v1.3 scanner and BAT/CMD/PS1 generator to C#.
- [x] Responsive scanning, preview, bilingual UI, theme toggle and three-column dashboard.
- [x] Dashboard statistics, per-file size column, optional export selection and bulk selection actions.
- [x] Per-installer arguments, manual ordering, presets and stronger diagnostics.
- [x] Portable launcher EXE export (embeds the generated script; installer files remain external).
- [x] Optional all-in-one EXE bundle with embedded installers.

## Credits

**Original Idea & Code by:** NetDaemon   
**License:** MIT (see [LICENSE](LICENSE)).

The original Install Script Generator v1.3 was written in AutoPlay Media Studio as a learning project. This rewrite requires no AMS runtime.

## Advanced installation workflow (alpha.7)

1. Scan a folder and choose which files to include. The middle table is the **installation order**; use **Up** and **Down** to rearrange the selected entry. Sorting by column is disabled so the visible order matches the export.
2. Select an installer and enter its arguments (examples: `/S`, `/quiet /norestart`, `/qn`). Arguments are specific to the installer's vendor; quoting must match that installer. Changing arguments immediately updates the script preview.
3. Under **Saved presets**, enter a name and save the current project. A preset stores the source directory, selected file extensions, selected export format, script settings, the file order, include/exclude states, and the exact per-file arguments. **Serial keys are not copied into preset JSON.**
4. Select a saved preset and choose **Load**. Run the scan to apply the saved file order and selected arguments to the current folder contents. Profiles are held locally in `%LOCALAPPDATA%\InstallScriptGenerator\presets.json`.
5. Enable **Write diagnostic log** to create `isg-install.log` beside the generated script or EXE when it runs. Enable **Stop on installer failure** to abort when a process returns a code other than 0 or 3010. Disabled by default to preserve the previous continue-on-error behavior. Logs contain file names and exit codes but deliberately not product keys.

## All-in-one EXE bundle (alpha.7)

Choose **All-in-one EXE bundle (.exe)** as the export format. The generator builds a self-contained Windows executable containing the installation script plus a ZIP-compressed copy of **each selected file**, including files with duplicate basenames from different source subfolders.

At runtime, the launcher extracts files into a unique folder under the user's temporary directory, verifies each payload against the SHA-256 manifest, and executes each supported installer in the chosen sequence. It then attempts to delete the temporary folder. ZIP corruption causes the launcher to abort before installers run. The SHA-256 manifest checks for accidental corruption; it is **not a digital signature or authenticity guarantee**.

**Important limits:** All-in-one bundles may be very large. Building them temporarily needs space for a complete compressed archive as well as the final EXE; execution needs enough temporary space to extract all installers. Windows PowerShell is still used to run the embedded commands. Unsigned EXEs may trigger Windows SmartScreen; the app does not bypass system policy or automatically elevate to administrator. Protect embedded product keys: they are recoverable from the bundle, just as with ordinary scripts.

No source installer files need to accompany the exported bundle. Only the bundle mode ignores the full/portable-path setting, because its paths point to the extracted payload.
