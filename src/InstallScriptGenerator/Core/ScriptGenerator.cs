using System.IO;
using System.Text;

namespace InstallScriptGenerator.Core;

/// <summary>Streams generated scripts with installer-specific switches and diagnostics.</summary>
public static class ScriptGenerator
{
    private const int MaxPreviewItems = 60;

    public static string Preview(IReadOnlyList<InstallerFile> files,
        ScriptOptions options, string outputPath)
    {
        var buffer = new StringBuilder();
        foreach (var line in GenerateLines(files, options, outputPath, MaxPreviewItems, true,
                     launcherRoot: options.Format is ExportFormat.LauncherExe or ExportFormat.BundleExe,
                     embeddedPayload: options.Format == ExportFormat.BundleExe))
            buffer.AppendLine(line);
        return buffer.ToString();
    }

    public static async Task WriteAsync(
        string outputPath, IReadOnlyList<InstallerFile> files, ScriptOptions options,
        CancellationToken cancellationToken = default,
        string? pathForRelatives = null, bool launcherRoot = false,
        bool embeddedPayload = false)
    {
        // Windows PowerShell 5.1 uses the BOM to identify UTF-8 encoded scripts.
        var encoding = new UTF8Encoding(options.Format is ExportFormat.PowerShell
            or ExportFormat.LauncherExe or ExportFormat.BundleExe);
        await using var stream = new FileStream(outputPath, FileMode.Create,
            FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using var writer = new StreamWriter(stream, encoding);
        foreach (var line in GenerateLines(files, options, pathForRelatives ?? outputPath,
                     int.MaxValue, false, launcherRoot, embeddedPayload))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }
        await writer.FlushAsync(cancellationToken);
    }

    public static string ArchiveEntryPath(int index, InstallerFile file) =>
        $"payload/{index:D6}/{Path.GetFileName(file.FullPath)}";

    private static IEnumerable<string> GenerateLines(
        IReadOnlyList<InstallerFile> files, ScriptOptions options, string outputPath,
        int limit, bool preview, bool launcherRoot = false, bool embeddedPayload = false)
    {
        bool ps = options.Format is ExportFormat.PowerShell
            or ExportFormat.LauncherExe or ExportFormat.BundleExe;

        if (ps)
        {
            yield return "$ErrorActionPreference = 'Stop'";
            yield return "$Host.UI.RawUI.WindowTitle = " + PsQuote(options.Title);
            if (options.EnableDiagnostics)
            {
                yield return "$isgLog = Join-Path -Path " +
                    (launcherRoot ? "$env:ISG_LAUNCH_DIR" : "$PSScriptRoot") +
                    " -ChildPath 'isg-install.log'";
                yield return "function Write-IsgLog([string]$line) { " +
                    "try { Add-Content -LiteralPath $isgLog -Encoding UTF8 " +
                    "-Value ('[' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '] ' + $line) " +
                    "} catch { Write-Warning ('Unable to write diagnostic log: ' + $_.Exception.Message) } }";
                yield return "Write-IsgLog " + PsQuote("Starting " + options.Title);
            }
        }
        else
        {
            yield return "@echo off";
            yield return "setlocal DisableDelayedExpansion";
            yield return "chcp 65001 >nul";
            yield return "title " + CmdEcho(options.Title);
            if (options.EnableDiagnostics)
            {
                yield return "set \"ISG_LOG=%~dp0isg-install.log\"";
                yield return "echo [%date% %time%] " +
                    CmdEcho("Starting " + options.Title) + " >> \"%ISG_LOG%\"";
            }
        }

        yield return "";
        for (int i = 0; i < Math.Min(files.Count, limit); i++)
        {
            var file = files[i];
            string suffix = file.Extension.ToLowerInvariant();
            bool supported = IsExecutable(suffix);
            string target = embeddedPayload
                ? ArchiveEntryPath(i, file)
                : options.UseAbsolutePaths
                    ? Path.GetFullPath(file.FullPath)
                    : Path.GetFileName(file.FullPath);
            string args = (file.Arguments ?? "").Replace("\r", " ").Replace("\n", " ");

            if (options.ShowProgressLines)
            {
                string label = $"[{i + 1}/{files.Count}] {file.Name}";
                yield return ps ? "Write-Host " + PsQuote(label) : "echo " + CmdEcho(label);
            }

            if (options.EnableDiagnostics)
                yield return ps
                    ? "Write-IsgLog " + PsQuote("Starting " + file.Name)
                    : "echo [%date% %time%] " + CmdEcho("Starting " + file.Name) +
                      " >> \"%ISG_LOG%\"";

            if (options.IncludeSerials &&
                options.Serials?.TryGetValue(file.FullPath, out var serial) == true &&
                !string.IsNullOrWhiteSpace(serial))
            {
                if (preview)
                    yield return ps ? "# Serial configured (hidden in preview)"
                                    : "rem Serial configured (hidden in preview)";
                else if (ps)
                {
                    yield return "Write-Host " + PsQuote("Copying serial for " + file.Name);
                    yield return "Set-Clipboard -Value " + PsQuote(serial);
                }
                else
                {
                    // Base64 is a reversible transport encoding, not confidentiality.
                    string command = "Set-Clipboard -Value " + PsQuote(serial);
                    string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
                    yield return "echo " + CmdEcho("Copying serial for " + file.Name);
                    yield return "powershell.exe -NoProfile -NonInteractive -EncodedCommand " + encoded;
                    yield return "if errorlevel 1 echo [WARNING] Failed to copy serial.";
                }
            }

            if (!supported)
            {
                yield return ps
                    ? "Write-Warning " + PsQuote("Skipped unsupported file type: " + file.Name)
                    : "rem SKIPPED unsupported file type: " + CmdEcho(file.Name);
                yield return "";
                continue;
            }

            if (ps)
            {
                yield return embeddedPayload
                    ? "$target = Join-Path -Path $env:ISG_PAYLOAD_DIR -ChildPath " + PsQuote(target)
                    : options.UseAbsolutePaths
                        ? "$target = " + PsQuote(target)
                        : "$target = Join-Path -Path " +
                            (launcherRoot ? "$env:ISG_LAUNCH_DIR" : "$PSScriptRoot") +
                            " -ChildPath " + PsQuote(target);

                if (args.Length != 0)
                    yield return "$installerArgs = " + PsQuote(args);
                else
                    yield return "$installerArgs = ''";

                yield return "$isgExitCode = 0";
                yield return "if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {";
                yield return "  Write-Warning ('Installer not found: ' + $target)";
                yield return "  $isgExitCode = 2";
                yield return "} else {";
                yield return "  try {";
                foreach (var cmd in PowerShellCommands(suffix))
                    yield return "    " + cmd;
                yield return "    $isgExitCode = [int]$isgProcess.ExitCode";
                yield return "  } catch {";
                yield return "    Write-Warning ('Failed to start installer: ' + $_.Exception.Message)";
                yield return "    $isgExitCode = 9009";
                yield return "  }";
                yield return "}";
                if (options.EnableDiagnostics)
                    yield return "Write-IsgLog ('Finished " +
                        file.Name.Replace("'", "''") + ": code ' + $isgExitCode)";
                yield return "if ($isgExitCode -ne 0 -and $isgExitCode -ne 3010) {";
                yield return "  Write-Warning ('Installer returned exit code ' + $isgExitCode)";
                if (options.StopOnError)
                    yield return "  exit 1";
                yield return "}";
            }
            else
            {
                var escaped = target.Replace("%", "%%", StringComparison.Ordinal);
                string quoted = options.UseAbsolutePaths
                    ? "\"" + escaped + "\""
                    : "\"%~dp0" + escaped + "\"";
                // These are intentionally raw switches, supplied by the script author.
                yield return BatchCommand(suffix, quoted, args);
                yield return "set \"ISG_RC=%errorlevel%\"";
                if (options.EnableDiagnostics)
                    yield return "echo [%date% %time%] " +
                        CmdEcho("Finished " + file.Name + ": ") +
                        "%ISG_RC% >> \"%ISG_LOG%\"";
                yield return "if not \"%ISG_RC%\"==\"0\" if not \"%ISG_RC%\"==\"3010\" echo [WARNING] Installer returned exit code %ISG_RC%.";
                if (options.StopOnError)
                    yield return "if not \"%ISG_RC%\"==\"0\" if not \"%ISG_RC%\"==\"3010\" exit /b %ISG_RC%";
            }

            yield return "";
        }

        if (files.Count > limit)
        {
            yield return ps
                ? $"# Preview truncated. {files.Count - limit} additional entries will be exported."
                : $"rem Preview truncated. {files.Count - limit} additional entries will be exported.";
        }
        else
        {
            if (options.EnableDiagnostics)
                yield return ps
                    ? "Write-IsgLog 'All installers processed'"
                    : "echo [%date% %time%] All installers processed >> \"%ISG_LOG%\"";
            if (options.ShowCompletionDialog)
            {
                if (ps)
                {
                    yield return "Add-Type -AssemblyName System.Windows.Forms";
                    yield return "[System.Windows.Forms.MessageBox]::Show(" +
                        PsQuote(options.CompletionMessage) + ", " + PsQuote(options.Title) +
                        ", 'OK', 'Information') | Out-Null";
                }
                else
                {
                    string command = "Add-Type -AssemblyName System.Windows.Forms; " +
                        "[System.Windows.Forms.MessageBox]::Show(" +
                        PsQuote(options.CompletionMessage) + ", " +
                        PsQuote(options.Title) + ") | Out-Null";
                    yield return "powershell.exe -NoProfile -EncodedCommand " +
                        Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
                }
            }
        }

        if (ps) yield return "# End of generated script";
        else yield return "endlocal";
    }

    private static bool IsExecutable(string ext) =>
        ext is ".exe" or ".msi" or ".bat" or ".cmd" or ".ps1" or ".vbs" or ".reg" or ".au3";

    private static string BatchCommand(string ext, string quotedPath, string args)
    {
        string switches = args.Length == 0 ? "" : " " + args;
        return ext switch
        {
            ".exe" => "start \"\" /wait " + quotedPath + switches,
            ".msi" => "start \"\" /wait msiexec.exe /i " + quotedPath +
                      " /norestart" + switches,
            ".bat" or ".cmd" => "call " + quotedPath + switches,
            ".ps1" => "powershell.exe -NoProfile -File " + quotedPath + switches,
            ".reg" => "reg.exe import " + quotedPath + switches,
            ".vbs" => "cscript.exe //nologo " + quotedPath + switches,
            ".au3" => "AutoIt3.exe " + quotedPath + switches,
            _ => "rem SKIPPED unsupported file type"
        };
    }

    private static IEnumerable<string> PowerShellCommands(string ext)
    {
        // Start-Process gives consistent waiting and exit codes. The argument string is
        // user-provided: quote switches exactly as the target installer expects them.
        if (ext == ".exe")
        {
            yield return "if ($installerArgs) { $isgProcess = Start-Process -FilePath $target -ArgumentList $installerArgs -Wait -PassThru }";
            yield return "else { $isgProcess = Start-Process -FilePath $target -Wait -PassThru }";
        }
        else
        {
            string interpreter = ext switch
            {
                ".msi" => "msiexec.exe",
                ".ps1" => "powershell.exe",
                ".bat" or ".cmd" => "cmd.exe",
                ".reg" => "reg.exe",
                ".vbs" => "cscript.exe",
                ".au3" => "AutoIt3.exe",
                _ => throw new ArgumentOutOfRangeException(nameof(ext))
            };
            string cmd = ext switch
            {
                ".msi" => "'/i \"' + $target + '\" /norestart ' + $installerArgs",
                ".ps1" => "'-NoProfile -File \"' + $target + '\" ' + $installerArgs",
                ".bat" or ".cmd" => "'/d /s /c \"\"' + $target + '\" ' + $installerArgs + '\"'",
                ".reg" => "'import \"' + $target + '\" ' + $installerArgs",
                ".vbs" => "'//nologo \"' + $target + '\" ' + $installerArgs",
                _ => "'\"' + $target + '\" ' + $installerArgs"
            };
            yield return "$isgProcess = Start-Process -FilePath " + PsQuote(interpreter) +
                " -ArgumentList (" + cmd + ") -Wait -PassThru";
        }
    }

    private static string PsQuote(string value) =>
        "'" + value.Replace("'", "''") + "'";

    private static string CmdEcho(string value)
    {
        string safe = value.Replace("\r", " ").Replace("\n", " ");
        foreach (char ch in new[] { '^', '&', '|', '<', '>', '(', ')' })
            safe = safe.Replace(ch.ToString(), "^" + ch);
        return safe.Replace("%", "%%", StringComparison.Ordinal);
    }
}
