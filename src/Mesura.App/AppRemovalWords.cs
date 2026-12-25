using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>How an app a PC setup would remove is named.</summary>
public static class AppRemovalWords
{
    /// <summary>The app's own name, taken from the entry that removes it ("Remove Weather" is Weather); an entry for several apps doesn't say which one, so the package name follows.</summary>
    public static string Name(WindowsOperation? operation, string package)
    {
        if (operation is null)
        {
            return package;
        }

        var name = Loc.Name(operation);
        var prefix = Loc.Get("Profiles.RemovePrefix");
        name = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
        return (WindowsCatalog.Default.ById(operation.Id) ?? operation).AppxSettings.Count > 1 ? $"{name}: {package}" : name;
    }
}
