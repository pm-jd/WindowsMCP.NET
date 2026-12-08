using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace WindowsMcpNet.Tools;

/// <summary>
/// Shared helpers for tool implementations: pagination, format detection, JSON serialization options,
/// output capping for streamed process output.
/// </summary>
public static class ToolHelpers
{
    public const int DefaultListLimit = 200;

    /// <summary>Upper limit for streamed tool output (PowerShell <c>max_output</c>); mirrors the FileSystem 1 MB read limit.</summary>
    public const int MaxOutputChars = 1_000_000;

    /// <summary>
    /// <paramref name="text"/> unchanged when it fits in <paramref name="maxChars"/>; otherwise its first half and
    /// its last half of the budget with <see cref="OmissionMarker"/> between them. A surrogate pair is never split.
    /// </summary>
    public static string KeepHeadAndTail(string text, int maxChars)
    {
        if (text.Length <= maxChars)
            return text;

        var head = maxChars / 2;
        if (head > 0 && char.IsHighSurrogate(text[head - 1]))
            head--;
        var tailStart = text.Length - (maxChars - maxChars / 2);
        if (tailStart < text.Length && char.IsLowSurrogate(text[tailStart]))
            tailStart++;

        return text[..head] + OmissionMarker(tailStart - head) + text[tailStart..];
    }

    /// <summary>The line put where output was left out, e.g. <c>[… 12,345 characters omitted …]</c>.</summary>
    public static string OmissionMarker(long omittedChars) =>
        $"\n[… {omittedChars.ToString("N0", CultureInfo.InvariantCulture)} characters omitted …]\n";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static CallToolResult TextResult(string text) =>
        new() { Content = [new TextContentBlock { Text = text }] };

    /// <summary>
    /// JSON envelope delivered twice: as indented text for text-only clients and as
    /// <c>structuredContent</c> (MCP 2025-06-18+) so agents can consume it without re-parsing.
    /// </summary>
    public static CallToolResult JsonResult(object envelope)
    {
        var element = JsonSerializer.SerializeToElement(envelope, JsonOptions);
        return new()
        {
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(element, JsonOptions) }],
            StructuredContent = element,
        };
    }

    /// <summary>Tool failure: keeps the human-readable "[ERROR]" text and sets IsError directly.</summary>
    public static CallToolResult ErrorResult(Exception ex) =>
        new()
        {
            Content = [new TextContentBlock { Text = $"[ERROR] {ex.GetType().Name}: {ex.Message}" }],
            IsError = true,
        };

    /// <summary>[x, y] coordinate array to point; null when missing or too short.</summary>
    public static (int X, int Y)? ToPoint(int[]? coords) =>
        coords is { Length: >= 2 } ? (coords[0], coords[1]) : null;

    /// <summary>Lower-case enum name for human-readable tool output ("left", "json").</summary>
    public static string Lower(this Enum value) => value.ToString().ToLowerInvariant();

    public static int ResolveLimit(int limit, int defaultLimit = DefaultListLimit) =>
        limit > 0 ? limit : defaultLimit;

    /// <summary>
    /// Lazily slices an enumerable: skips offset, takes limit+1 items so HasMore can be
    /// determined without materializing the whole sequence.
    /// </summary>
    public static (List<T> Page, bool HasMore) Paginate<T>(IEnumerable<T> source, int offset, int limit)
    {
        if (offset < 0) offset = 0;
        if (limit <= 0) limit = DefaultListLimit;

        var slice = source.Skip(offset).Take(limit + 1).ToList();
        bool hasMore = slice.Count > limit;
        if (hasMore) slice.RemoveAt(slice.Count - 1);
        return (slice, hasMore);
    }

    public static string FormatPaginationFooter(int count, int offset, int limit, bool hasMore, string itemNoun)
    {
        var nextHint = hasMore ? $" Use offset={offset + count} for more." : "";
        return $"Returned: {count} {itemNoun}(s) (offset={offset}, limit={limit}, has_more={hasMore.ToString().ToLowerInvariant()}).{nextHint}";
    }
}
