using System.Text.Json;
using Mesura.Core.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 F5-01: <see cref="LocalizationTests"/> checks the Russian catalog texts of the catalog the product loads, which leaves out every operation held back with its switch off. Those
/// operations reach the window as soon as their switch is on (and FreeSync, D2 = A, is a default entry of Maximum then), so their Russian name, summary, description and limitations are
/// held to the same rule here. Read from the source tree.
/// </summary>
public sealed class HeldBackLocalizationTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mesura.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Mesura.slnx) wasn't found above the test folder.");
    }

    public static TheoryData<string> Withheld() => [.. WindowsCatalog.WithheldIds];

    [Theory]
    [MemberData(nameof(Withheld))]
    public void A_held_back_operation_has_its_russian_text_like_a_released_one(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.App", "Localization", "catalog-ru.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var op = WindowsCatalog.Full.ById(id);
        Assert.NotNull(op);

        Assert.True(doc.RootElement.GetProperty("operations").TryGetProperty(id, out var text), $"catalog-ru.json lacks '{id}'");
        foreach (var field in new[] { "name", "summary", "description" })
        {
            Assert.True(text.TryGetProperty(field, out var value) && value.GetString() is { Length: > 0 }, $"'{id}' lacks its Russian {field}");
        }

        Assert.Equal(op.Limitations.Length > 0, text.TryGetProperty("limitations", out _));
        Assert.True(doc.RootElement.GetProperty("categories").TryGetProperty(op.Category, out _), $"catalog-ru.json lacks the category '{op.Category}'");
    }
}
