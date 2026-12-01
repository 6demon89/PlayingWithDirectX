// ============================================================================
// File: EnOceanIdNormalizer.cs
// Purpose: Provides pure helper functions for cleaning, standardizing, and
//          validating EnOcean radio sender IDs and user-friendly aliases.
//          Think of it like a postal-code formatter that turns "01-8a:bc de"
//          into a canonical "018ABCDE" key before database or dictionary lookup.
// C# keywords used:
//   - "public static class": a utility toolbox class that cannot be created
//     with "new"; its methods are called directly on the class name.
//   - "string?": nullable string (the '?' means the value may be null).
// ============================================================================

namespace DataGathering.WPF.Models;

/// <summary>
/// Utility methods for cleaning, standardizing, and validating EnOcean radio sender IDs and aliases.
/// </summary>
/// <remarks>
/// <c>public static class</c> cannot be instantiated; its methods are called directly on the type name,
/// e.g. <c>EnOceanIdNormalizer.Normalize(id)</c>.
/// </remarks>
public static class EnOceanIdNormalizer
{
    /// <summary>
    /// Converts a raw EnOcean sender ID string (which might include spaces, dashes, colons, or lowercase hex)
    /// into a clean uppercase hexadecimal string with no separators (e.g., "01-8A-BC-DE" -&gt; "018ABCDE").
    /// </summary>
    /// <param name="raw">User-entered or device-reported sender ID string (nullable).</param>
    /// <returns>Uppercase separator-free ID string, or <see cref="string.Empty"/> if blank.</returns>
    public static string Normalize(string? raw)
    {
        // Return an empty string immediately if the input is null, empty, or only whitespace.
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        // Strip common formatting separators (" ", "-", ":"), trim whitespace, and force uppercase.
        return raw.Replace(" ", string.Empty)
                  .Replace("-", string.Empty)
                  .Replace(":", string.Empty)
                  .Trim()
                  .ToUpperInvariant();
    }

    /// <summary>
    /// Trims surrounding whitespace from a sender alias, returning <c>null</c> if the result is empty.
    /// </summary>
    /// <param name="alias">Raw user-entered alias name (nullable).</param>
    /// <returns>Trimmed alias text, or <c>null</c> if no alias was provided.</returns>
    public static string? NormalizeAlias(string? alias)
    {
        // Treat null or whitespace-only strings as "no alias" (null).
        if (string.IsNullOrWhiteSpace(alias))
            return null;

        // Trim leading/trailing spaces and return null if nothing remains.
        string trimmed = alias.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>
    /// Checks whether a raw sender ID is a valid EnOcean hexadecimal ID (6, 8, or 12 hex characters)
    /// and is not an all-zero or all-FF broadcast/placeholder address.
    /// </summary>
    /// <param name="raw">Raw sender ID text to validate.</param>
    /// <returns><c>true</c> if the ID has valid hex length and is neither all-0 nor all-F; otherwise <c>false</c>.</returns>
    public static bool IsValidRadioSenderId(string? raw)
    {
        // Clean the input first so separators like dashes or colons don't cause false failures.
        string normalized = Normalize(raw);

        // EnOcean radio IDs must be 3 bytes (6 hex chars), 4 bytes (8 hex chars), or 6 bytes (12 hex chars).
        // C# syntax note: "is not (6 or 8 or 12)" checks multiple values cleanly with pattern matching.
        if (normalized.Length is not (6 or 8 or 12))
            return false;

        // Track whether every character is '0' or every character is 'F' (invalid reserved IDs).
        bool allZero = true;
        bool allFf = true;

        // Inspect each character to confirm it is a valid hex digit (0-9, A-F).
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (!Uri.IsHexDigit(c))
                return false;
            if (c != '0')
                allZero = false;
            if (c != 'F')
                allFf = false;
        }

        // Valid only if at least one character wasn't '0' and at least one wasn't 'F'.
        return !allZero && !allFf;
    }
}
