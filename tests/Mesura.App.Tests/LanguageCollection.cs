namespace Mesura.App.Tests;

/// <summary>Tests that switch the app's language run one after another: the language is one per process.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "language";
}
