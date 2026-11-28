using System.IO;
using System.Text.Json;

namespace InstallScriptGenerator.Core;

public sealed record PresetEntry(string RelativePath, bool Included, string Arguments);

public sealed record InstallerPreset(
    string Name,
    string SourceFolder,
    string Title,
    string[] Extensions,
    bool Recursive,
    ExportFormat Format,
    bool FullPaths,
    bool ProgressLines,
    bool CompletionDialog,
    string CompletionText,
    bool IncludeSerials,
    bool Diagnostics,
    bool StopOnError,
    List<PresetEntry> Files);

/// <summary>Local, unencrypted preset JSON. Product keys are never included.</summary>
public sealed class PresetStore
{
    private readonly Dictionary<string, InstallerPreset> _presets =
        new(StringComparer.OrdinalIgnoreCase);

    public string FilePath { get; }

    public PresetStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InstallScriptGenerator", "presets.json");
        if (!File.Exists(FilePath)) return;
        foreach (var preset in JsonSerializer.Deserialize<List<InstallerPreset>>(
                     File.ReadAllText(FilePath)) ?? [])
        {
            if (!string.IsNullOrWhiteSpace(preset.Name))
                _presets[preset.Name] = preset;
        }
    }

    public IReadOnlyList<string> Names() =>
        _presets.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    public InstallerPreset? Get(string name) =>
        _presets.TryGetValue(name, out var preset) ? preset : null;

    public void Save(InstallerPreset preset)
    {
        if (string.IsNullOrWhiteSpace(preset.Name))
            throw new ArgumentException("Preset name must not be empty.");
        _presets[preset.Name] = preset;
        Write();
    }

    public void Delete(string name)
    {
        if (_presets.Remove(name)) Write();
    }

    private void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tempPath = FilePath + ".tmp";
        try
        {
            File.WriteAllText(tempPath,
                JsonSerializer.Serialize(_presets.Values.OrderBy(x => x.Name),
                    new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static IReadOnlyList<InstallerFile> ApplyFiles(
        IReadOnlyList<InstallerFile> files, InstallerPreset preset)
    {
        var lookup = preset.Files
            .GroupBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!lookup.TryGetValue(file.RelativePath, out var saved)) continue;
            file.Arguments = saved.Arguments ?? "";
            file.IsIncluded = saved.Included;
        }
        var order = preset.Files.Select((entry, index) => (entry.RelativePath, index))
            .GroupBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First().index, StringComparer.OrdinalIgnoreCase);
        return files.OrderBy(file => order.TryGetValue(file.RelativePath, out int index)
                ? index : int.MaxValue)
            .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
