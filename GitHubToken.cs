namespace DeskCards;

/// <summary>The GitHub token in Windows Credential Manager: one saved for DeskCards, or else the one gh stores.</summary>
internal static class GitHubToken
{
    // gh names its entry "gh:<host>:<user>" and leaves the user empty for the account in use.
    internal static string? Load() => Clean(CalendarAddresses.Read("DeskCards GitHub")) ?? Clean(CalendarAddresses.Read("gh:github.com:"));

    /// <summary>
    /// The token, or null for anything that can't be one. A header would refuse a space or line break
    /// with an error that may repeat the value.
    /// </summary>
    internal static string? Clean(string? stored)
    {
        string token = stored?.Trim(' ', '\t', '\r', '\n', '\0') ?? "";
        foreach (char c in token) if (c is <= ' ' or > '~') return null;
        return token.Length == 0 ? null : token;
    }
}
