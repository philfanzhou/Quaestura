using System;

namespace Quaestura.Service.Models;

/// <summary>
/// The single formatting rule for the timestamps the API returns. Every response mapper used
/// the same ISO-8601 UTC pattern inline, so the wire format was repeated at each call site;
/// keeping it here makes the pattern one named constant and lets every mapper emit the same
/// string for the same instant.
/// </summary>
internal static class ResponseTimestamp
{
    /// <summary>The ISO-8601 UTC pattern every response timestamp is formatted with.</summary>
    internal const string Pattern = "yyyy-MM-ddTHH:mm:ss.fffZ";

    /// <summary>Formats a timestamp the way every response mapper formats one.</summary>
    internal static string Format(DateTimeOffset value) => value.UtcDateTime.ToString(Pattern);

    /// <summary>
    /// Formats an optional timestamp; an absent timestamp stays absent instead of becoming an
    /// empty string.
    /// </summary>
    internal static string? Format(DateTimeOffset? value) => value?.UtcDateTime.ToString(Pattern);
}
