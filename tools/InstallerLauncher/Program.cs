using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InstallerLauncher;

internal static class Program
{
    private static readonly byte[] ScriptMarker = Encoding.ASCII.GetBytes("ISG2CFG!");
    private static readonly byte[] BundleMarker = Encoding.ASCII.GetBytes("ISG2BND!");

    private sealed record ManifestItem(string Entry, string Sha256, long Length);

    public static async Task<int> Main()
    {
        string exePath = Environment.ProcessPath ??
            throw new InvalidOperationException("Unable to locate the launcher EXE.");

        string tempRoot = Path.Combine(Path.GetTempPath(),
            "isg-" + Guid.NewGuid().ToString("N"));
        string scriptPath = Path.Combine(tempRoot, "install.ps1");
        string zipPath = Path.Combine(tempRoot, "bundle.zip");
        string payloadDir = Path.Combine(tempRoot, "extracted");

        try
        {
            Directory.CreateDirectory(tempRoot);
            await using (var exe = new FileStream(exePath, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true))
            {
                if (exe.Length < 16)
                    throw new InvalidDataException("Missing installer script.");

                exe.Seek(-8, SeekOrigin.End);
                byte[] marker = new byte[8];
                await exe.ReadExactlyAsync(marker);

                bool bundle = marker.AsSpan().SequenceEqual(BundleMarker);
                if (!bundle && !marker.AsSpan().SequenceEqual(ScriptMarker))
                    throw new InvalidDataException("Invalid installer configuration.");

                int footerLength = bundle ? 24 : 16;
                if (exe.Length < footerLength)
                    throw new InvalidDataException("Incomplete installer footer.");

                exe.Seek(-footerLength, SeekOrigin.End);
                byte[] footer = new byte[footerLength];
                await exe.ReadExactlyAsync(footer);

                long scriptLength = BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(0, 8));
                long zipLength = bundle
                    ? BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(8, 8)) : 0;
                long dataLength = exe.Length - footerLength;

                if (scriptLength < 1 || zipLength < 0 ||
                    scriptLength > dataLength || zipLength > dataLength - scriptLength ||
                    (bundle && zipLength == 0))
                    throw new InvalidDataException("Invalid package lengths.");

                long scriptStart = dataLength - zipLength - scriptLength;
                await CopyRangeAsync(exe, scriptStart, scriptLength, scriptPath);

                if (bundle)
                {
                    await CopyRangeAsync(exe, dataLength - zipLength, zipLength, zipPath);
                    Directory.CreateDirectory(payloadDir);

                    // ZipFile rejects entries escaping the destination directory.
                    ZipFile.ExtractToDirectory(zipPath, payloadDir, overwriteFiles: false);
                    string manifestPath = Path.Combine(payloadDir, "manifest.json");
                    if (!File.Exists(manifestPath))
                        throw new InvalidDataException("The package manifest is missing.");

                    var entries = JsonSerializer.Deserialize<List<ManifestItem>>(
                        await File.ReadAllTextAsync(manifestPath))
                        ?? throw new InvalidDataException("Empty bundle manifest.");

                    var expectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in entries)
                    {
                        if (!entry.Entry.StartsWith("payload/", StringComparison.Ordinal) ||
                            entry.Length < 0 ||
                            !expectedPaths.Add(entry.Entry))
                            throw new InvalidDataException("Invalid package entry.");

                        string file = Path.GetFullPath(Path.Combine(payloadDir,
                            entry.Entry.Replace('/', Path.DirectorySeparatorChar)));
                        string root = Path.GetFullPath(payloadDir) + Path.DirectorySeparatorChar;
                        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                            !File.Exists(file))
                            throw new InvalidDataException("Missing or unsafe packaged file.");

                        var info = new FileInfo(file);
                        if (info.Length != entry.Length)
                            throw new InvalidDataException("Bundle file size mismatch: " + entry.Entry);

                        await using var stream = File.OpenRead(file);
                        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream));
                        if (!string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Bundle SHA256 mismatch: " + entry.Entry);
                    }

                    // Prevent unexpected executable payloads not declared by the authoring tool.
                    var payloadRoot = Path.Combine(payloadDir, "payload");
                    int extractedCount = Directory.Exists(payloadRoot)
                        ? Directory.EnumerateFiles(payloadRoot, "*",
                            SearchOption.AllDirectories).Count() : 0;
                    if (extractedCount != entries.Count)
                        throw new InvalidDataException("Unexpected files in packaged payload.");
                }
            }

            var run = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                WorkingDirectory = Directory.Exists(payloadDir)
                    ? payloadDir : AppContext.BaseDirectory
            };
            run.ArgumentList.Add("-NoProfile");
            run.ArgumentList.Add("-ExecutionPolicy");
            run.ArgumentList.Add("Bypass");
            run.ArgumentList.Add("-File");
            run.ArgumentList.Add(scriptPath);
            run.Environment["ISG_LAUNCH_DIR"] = AppContext.BaseDirectory;
            run.Environment["ISG_PAYLOAD_DIR"] = Directory.Exists(payloadDir)
                ? payloadDir : AppContext.BaseDirectory;

            using var child = Process.Start(run) ??
                throw new InvalidOperationException("Unable to launch PowerShell.");
            await child.WaitForExitAsync();
            return child.ExitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Install Script Generator launcher: " + ex.Message);
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); }
            catch (IOException) { /* Retained temp contents may be removed manually. */ }
            catch (UnauthorizedAccessException) { /* File can be held by a child installer. */ }
        }
    }

    private static async Task CopyRangeAsync(
        FileStream input, long offset, long length, string outputPath)
    {
        input.Seek(offset, SeekOrigin.Begin);
        await using var output = new FileStream(outputPath, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 65536, useAsync: true);
        byte[] buffer = new byte[65536];
        while (length > 0)
        {
            int count = await input.ReadAsync(buffer.AsMemory(0,
                (int)Math.Min(length, buffer.Length)));
            if (count == 0) throw new EndOfStreamException("Truncated bundle.");
            await output.WriteAsync(buffer.AsMemory(0, count));
            length -= count;
        }
    }
}
