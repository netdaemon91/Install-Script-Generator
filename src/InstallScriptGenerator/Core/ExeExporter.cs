using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InstallScriptGenerator.Core;

/// <summary>Creates script-only launchers or all-in-one executables without a build toolchain.</summary>
public static class ExeExporter
{
    public const string Marker = "ISG2CFG!";
    public const string BundleMarker = "ISG2BND!";

    public sealed record BundleManifestEntry(string Entry, string Sha256, long Length);

    public static async Task WriteAsync(
        string launcherTemplate, string destination,
        IReadOnlyList<InstallerFile> files, ScriptOptions options,
        CancellationToken cancellationToken = default)
    {
        await WriteCoreAsync(launcherTemplate, destination, files, options,
            embedFiles: false, cancellationToken);
    }

    public static async Task WriteBundleAsync(
        string launcherTemplate, string destination,
        IReadOnlyList<InstallerFile> files, ScriptOptions options,
        CancellationToken cancellationToken = default)
    {
        await WriteCoreAsync(launcherTemplate, destination, files, options,
            embedFiles: true, cancellationToken);
    }

    private static async Task WriteCoreAsync(
        string launcherTemplate, string destination,
        IReadOnlyList<InstallerFile> files, ScriptOptions options, bool embedFiles,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(launcherTemplate))
            throw new FileNotFoundException(
                "Launcher template not found. Use the GitHub Windows artifact.",
                launcherTemplate);
        if (files.Count == 0)
            throw new InvalidOperationException("No installer files were selected.");

        string tempScript = Path.Combine(Path.GetTempPath(),
            "isg-script-" + Guid.NewGuid().ToString("N") + ".ps1");
        string tempOutput = destination + ".partial";
        // Build a standalone ZIP first so its central-directory offsets start at zero.
        string tempZip = Path.Combine(Path.GetTempPath(),
            "isg-payload-" + Guid.NewGuid().ToString("N") + ".zip");

        try
        {
            // For bundles, the script addresses uniquely indexed extracted ZIP entries.
            await ScriptGenerator.WriteAsync(tempScript, files,
                options with { Format = ExportFormat.PowerShell },
                cancellationToken, pathForRelatives: destination,
                launcherRoot: true, embeddedPayload: embedFiles);

            long scriptLength = new FileInfo(tempScript).Length;
            await using var output = new FileStream(tempOutput, FileMode.Create,
                FileAccess.Write, FileShare.None, 65536, useAsync: true);

            await using (var template = File.OpenRead(launcherTemplate))
                await template.CopyToAsync(output, cancellationToken);
            await using (var script = File.OpenRead(tempScript))
                await script.CopyToAsync(output, cancellationToken);

            long zipLength = 0;
            if (embedFiles)
            {
                var manifest = new List<BundleManifestEntry>(files.Count);
                await using var zipped = new FileStream(tempZip, FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 65536, useAsync: true);
                using (var archive = new ZipArchive(
                    zipped, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Encoding.UTF8))
                {
                    for (int i = 0; i < files.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var file = files[i];
                        string entryName = ScriptGenerator.ArchiveEntryPath(i, file);
                        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);

                        await using var input = new FileStream(file.FullPath, FileMode.Open,
                            FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                        await using var zipTarget = entry.Open();
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buffer = new byte[65536];
                        long size = 0;
                        int count;
                        while ((count = await input.ReadAsync(buffer, cancellationToken)) != 0)
                        {
                            hash.AppendData(buffer, 0, count);
                            await zipTarget.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                            size += count;
                        }

                        manifest.Add(new BundleManifestEntry(
                            entryName, Convert.ToHexString(hash.GetHashAndReset()), size));
                    }

                    var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
                    await using var manifestStream = manifestEntry.Open();
                    await JsonSerializer.SerializeAsync(manifestStream, manifest,
                        cancellationToken: cancellationToken);
                }
                await zipped.FlushAsync(cancellationToken);
                zipLength = zipped.Length;
                zipped.Seek(0, SeekOrigin.Begin);
                await zipped.CopyToAsync(output, cancellationToken);
            }

            if (embedFiles)
            {
                byte[] footer = new byte[24];
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(0, 8), scriptLength);
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(8, 8), zipLength);
                Encoding.ASCII.GetBytes(BundleMarker).CopyTo(footer, 16);
                await output.WriteAsync(footer, cancellationToken);
            }
            else
            {
                byte[] footer = new byte[16];
                BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(0, 8), scriptLength);
                Encoding.ASCII.GetBytes(Marker).CopyTo(footer, 8);
                await output.WriteAsync(footer, cancellationToken);
            }
            await output.FlushAsync(cancellationToken);
            await output.DisposeAsync();
            File.Move(tempOutput, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempOutput)) File.Delete(tempOutput);
            if (File.Exists(tempScript)) File.Delete(tempScript);
            if (File.Exists(tempZip)) File.Delete(tempZip);
        }
    }
}
