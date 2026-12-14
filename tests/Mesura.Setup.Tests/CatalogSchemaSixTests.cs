using Mesura.Core.Windows;
using Mesura.Setup.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 P7: the catalog's step to schema 6 and the edited copies users already have. A copy made by 0.8 or 0.9 (schema 5) is still used as it is, with its own edits; an older one is set aside,
/// untouched on disk, as every earlier step did; a copy from a later Mesura is refused with a message, never misread. Nothing rewrites the user's file. Temporary folders only.
/// </summary>
public sealed class CatalogSchemaSixTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-schema6-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string json)
    {
        var path = Path.Combine(_dir, WindowsCatalog.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    private LoadedCatalog<WindowsCatalog> Load() =>
        CatalogFiles.Load(WindowsCatalog.FileName, WindowsCatalog.Default, WindowsCatalog.Parse, [_dir], WindowsCatalog.OldestUsableSchema);

    private static string WithSchema(int schema) =>
        WindowsCatalog.BuiltInJson().Replace("\"schemaVersion\": 6", $"\"schemaVersion\": {schema}", StringComparison.Ordinal);

    [Fact]
    public void A_schema_5_copy_with_its_owners_edit_is_still_used_and_left_byte_for_byte()
    {
        // A 0.9 user's edit: a different name for one operation.
        var edited = WithSchema(5).Replace("\"name\": \"Turn on Game Mode\"", "\"name\": \"My Game Mode\"", StringComparison.Ordinal);
        var path = Write(edited);

        var loaded = Load();

        Assert.Equal(path, loaded.Source);
        Assert.Null(loaded.SetAside);
        Assert.Null(loaded.Error);
        Assert.Equal(WindowsCatalog.Default.Operations.Count, loaded.Catalog!.Operations.Count);
        Assert.Equal("My Game Mode", loaded.Catalog.ById("gaming.game-mode-on")!.Name);
        Assert.Empty(CatalogFiles.NewSinceCopied(loaded)); // held-back operations aren't "missing"
        Assert.Equal(edited, File.ReadAllText(path));
    }

    [Fact]
    public void An_older_copy_is_set_aside_untouched_and_a_newer_one_is_refused_not_misread()
    {
        var old = WithSchema(4);
        var path = Write(old);
        var aside = Load();
        Assert.Equal(("built-in", path), (aside.Source, aside.SetAside));
        Assert.Same(WindowsCatalog.Default, aside.Catalog);
        Assert.Equal(old, File.ReadAllText(path));
        Assert.Contains("older Mesura", CatalogFiles.SetAsideNote(WindowsCatalog.FileName, aside), StringComparison.Ordinal);

        Write(WithSchema(7));
        var later = Load();
        Assert.Null(later.Catalog);
        Assert.Contains("schema 7", later.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_6_copy_keeps_its_held_back_entries_held_back()
    {
        Write(WindowsCatalog.BuiltInJson());
        var loaded = Load();
        Assert.Null(loaded.Catalog!.ById("gpu.nvidia-vrr-set"));
        Assert.Null(loaded.Catalog.ById("display.windowed-optimizations-on"));
        Assert.NotNull(loaded.Catalog.ById("display.graphics-defaults"));
    }
}
