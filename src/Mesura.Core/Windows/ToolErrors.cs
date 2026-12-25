namespace Mesura.Core.Windows;

/// <summary>One error a Windows tool reported, as the adapter script writes it (<see cref="ToolErrors.Marker"/>).</summary>
/// <param name="Category">PowerShell's error category (<c>ErrorCategory</c>), an English enum name on every display language.</param>
/// <param name="ErrorId">The fully qualified error id, also never translated (for example <c>Windows System Error 87,Set-NetAdapterAdvancedProperty</c>).</param>
/// <param name="HResult">The exception's HRESULT, eight hex digits.</param>
/// <param name="Message">The exception's message, in the display language: for the technical details only, never for deciding anything.</param>
public sealed record ToolError(string Category, string ErrorId, string HResult, string Message);

/// <summary>
/// Reading what a Windows tool said when it failed (product quality, Phase 1, MQ-07). Before this, the writer dropped the tools' text, so a refused adapter
/// setting, an unsupported one and a denied one all read "exit code 1". Classification uses only the error's category and id, which PowerShell never
/// translates; when those don't establish a cause, the failure stays <see cref="WindowsFailure.ToolFailed"/> rather than a guess.
/// </summary>
public static class ToolErrors
{
    /// <summary>The prefix of the one line the adapter script writes to its error output when a cmdlet fails.</summary>
    public const string Marker = "MESURA-ERROR";

    /// <summary>The most text kept from a tool, so a record or a log line can't grow without bound.</summary>
    public const int MaxText = 600;

    /// <summary>The error line in a tool's error output, or <c>null</c> when there is none (the tool failed some other way).</summary>
    public static ToolError? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var at = line.IndexOf(Marker + "|", StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            var parts = line[(at + Marker.Length + 1)..].Split('|', 4);
            if (parts.Length == 4)
            {
                return new ToolError(parts[0].Trim(), parts[1].Trim(), parts[2].Trim(), Bounded(parts[3]));
            }
        }

        return null;
    }

    /// <summary>
    /// A failure code from PowerShell's error category (and, for "not found", its id): what the category establishes, nothing more. A category this doesn't
    /// know, or one that only says "the operation failed", stays <see cref="WindowsFailure.ToolFailed"/>.
    /// </summary>
    public static string Classify(string category, string errorId)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(errorId);
        return category switch
        {
            "NotImplemented" or "NotEnabled" or "NotInstalled" => WindowsFailure.NotSupported,

            // The driver doesn't have the keyword (or the adapter its power-management interface).
            "ObjectNotFound" => WindowsFailure.NotSupported,
            "InvalidArgument" or "InvalidData" or "InvalidType" or "InvalidResult" => WindowsFailure.ValueRefused,
            "PermissionDenied" or "SecurityError" => WindowsFailure.AccessDenied,
            "OperationTimeout" => WindowsFailure.TimedOut,
            _ => WindowsFailure.ToolFailed,
        };
    }

    /// <summary>A failure code in a short English clause for a record's detail (the window words the code itself, in the user's language).</summary>
    public static string Explain(string failure) => failure switch
    {
        WindowsFailure.NotSupported => "Windows or the driver reports this setting as not supported here.",
        WindowsFailure.ValueRefused => "Windows or the driver rejected the value.",
        WindowsFailure.AccessDenied => "access was denied.",
        WindowsFailure.TimedOut => "the change didn't finish in time.",
        WindowsFailure.AdapterNotBack => "the adapter didn't come back up.",
        WindowsFailure.NotKept => "a new reading shows another value.",
        WindowsFailure.Unreadable => "the current value couldn't be read in a form Mesura can restore, so nothing was written.",
        _ => "the reason isn't one Windows classified; its own text is below.",
    };

    /// <summary>Text on one line, whitespace collapsed, cut to <see cref="MaxText"/> characters.</summary>
    public static string Bounded(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= MaxText ? flat : flat[..(MaxText - 1)] + "…";
    }
}
