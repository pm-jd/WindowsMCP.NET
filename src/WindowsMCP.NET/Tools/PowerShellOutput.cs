using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WindowsMcpNet.Tools;

/// <summary>
/// Pure rules for the PowerShell tool's input and output: the progress-silencing prefix, turning the
/// CLIXML Windows PowerShell writes to a redirected stderr into readable text, and splitting the
/// output budget between stdout and stderr.
/// </summary>
public static partial class PowerShellOutput
{
    public const string ClixmlMarker = "#< CLIXML";

    private const string SilenceProgressLine = "$ProgressPreference='SilentlyContinue'";
    private const string SilenceProgress = SilenceProgressLine + "\n";

    /// <summary>
    /// The command with <c>$ProgressPreference='SilentlyContinue'</c> in front, so progress records
    /// ("Module werden für erstmalige Verwendung vorbereitet…") are not produced at all. A script that
    /// starts with <c>using</c>, <c>#requires</c>, <c>[CmdletBinding()]</c> or a <c>param()</c> block runs
    /// unchanged — those must come first — and its progress records are dropped by <see cref="CleanStderr"/>.
    /// </summary>
    public static string PrepareCommand(string command) =>
        MustComeFirst().IsMatch(command) ? command : SilenceProgress + command;

    /// <summary>
    /// stderr as readable text: <c>#&lt; CLIXML</c> marker lines are dropped; in serialized lines
    /// (<c>&lt;Objs …&gt;</c>) error records become their plain text, warning/verbose/debug records a
    /// <c>WARNING: </c>/<c>VERBOSE: </c>/<c>DEBUG: </c> line, and progress records are discarded; every
    /// other line (written directly to stderr) is kept as it is, wherever it stands. The progress prefix
    /// <see cref="PrepareCommand"/> added is taken out of the script text that error records quote.
    /// </summary>
    public static string CleanStderr(string stderr)
    {
        if (!stderr.Contains(ClixmlMarker, StringComparison.Ordinal) && !stderr.Contains("<Objs", StringComparison.Ordinal))
            return stderr.TrimEnd();

        var sb = new StringBuilder();
        foreach (var raw in stderr.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == ClixmlMarker)
                continue;

            if (!IsSerialized(line))
            {
                sb.Append(line).Append('\n');
                continue;
            }

            foreach (Match m in StreamRecord().Matches(line))
            {
                var text = Decode(m.Groups["text"].Value);
                var prefix = m.Groups["stream"].Value.ToLowerInvariant() switch
                {
                    "error" => null,
                    "warning" => "WARNING: ",
                    "verbose" => "VERBOSE: ",
                    "debug" => "DEBUG: ",
                    _ => "",
                };

                if (prefix is null)
                {
                    sb.Append(text); // error records arrive line by line, each with its own CR LF
                    continue;
                }
                if (sb.Length > 0 && sb[^1] != '\n')
                    sb.Append('\n');
                sb.Append(prefix).Append(text).Append('\n');
            }
        }

        return TrimLineEnds(sb.Replace("\r\n", "\n").ToString());
    }

    /// <summary>
    /// How many characters of stdout and of (cleaned) stderr fit in <paramref name="maxChars"/>. When both
    /// together are too long, stderr keeps up to half the budget — more if stdout needs less — so errors are
    /// never pushed out by a long stdout; stdout gets the rest.
    /// </summary>
    public static (int Stdout, int Stderr) SplitBudget(long stdoutChars, int stderrChars, int maxChars)
    {
        if (stdoutChars + stderrChars <= maxChars)
            return ((int)stdoutChars, stderrChars);

        var stderr = (int)Math.Min(stderrChars, Math.Max(maxChars / 2, maxChars - stdoutChars));
        return (maxChars - stderr, stderr);
    }

    private static bool IsSerialized(string line) =>
        line.Contains("<Objs", StringComparison.Ordinal)
        || line.Contains("<Obj ", StringComparison.Ordinal)
        || line.Contains("</Objs>", StringComparison.Ordinal);

    /// <summary>XML entities first, then the <c>_xHHHH_</c> escapes PowerShell uses for control characters.</summary>
    private static string Decode(string s) => XmlConvert.DecodeName(WebUtility.HtmlDecode(s));

    /// <summary>Trailing blanks off every line, and without the <see cref="SilenceProgress"/> line: an error record
    /// from the top level of the command echoes the whole script, prefix included.</summary>
    private static string TrimLineEnds(string text) =>
        string.Join('\n', text.Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => l != SilenceProgressLine)).Trim('\n');

    // A stream record is an <S S="Error|warning|…"> directly under <Objs>; the strings inside a progress
    // <Obj> carry N="…" instead of S="…", so they never match.
    [GeneratedRegex("""<S S="(?<stream>[^"]+)">(?<text>.*?)</S>""")]
    private static partial Regex StreamRecord();

    [GeneratedRegex("""\A\s*(using\s|#requires|\[CmdletBinding|param\s*\()""", RegexOptions.IgnoreCase)]
    private static partial Regex MustComeFirst();
}
