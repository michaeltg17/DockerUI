using System.Text;

namespace DockerUI.Api.Features;

/// <summary>
/// Keeps a log read small enough to send and to lay out. Both runtimes bound a log tail by
/// <em>lines</em>, and a line is not a size: a container that redraws one status line (a throbber,
/// a progress bar) writes its frames with <c>\r</c> and no newline, so "the last 500 lines" of one
/// such container measured 8 MB of text for one visible line - which froze the dialog's tab
/// (issue #241). A byte bound therefore sits on top of the line bound, and it keeps the
/// <strong>newest</strong> bytes: those are the frames a terminal would show.
/// </summary>
internal static class LogTail
{
    /// <summary>
    /// Bytes of one unit's output an answer carries. Far more than a terminal screen holds and far
    /// less than a browser lays out at once.
    /// </summary>
    public const int MaxUnitBytes = 256 * 1024;

    /// <summary>
    /// Bytes to take from a log stream at all. A daemon's json-file log is never rotated by this
    /// app, so its size is whatever the container has ever printed; reading it whole to keep the
    /// last kilobytes of it would put the difference in this process's memory first.
    /// </summary>
    public const int MaxStreamBytes = 16 * 1024 * 1024;

    private const char Escape = '\u001b';

    /// <summary>
    /// The newest bytes of a log text, cut at a character boundary, and whether the cut happened.
    /// A slice can begin inside a control sequence - the <c>ESC</c> of <c>ESC[2K</c> is on the other
    /// side of the cut, and what is left would be painted as text - so a partial leading escape run
    /// goes with the bytes before it.
    /// </summary>
    public static (string Text, bool Truncated) KeepLatest(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (Encoding.UTF8.GetByteCount(text) <= MaxUnitBytes)
        {
            return (text, false);
        }

        // Walk back from the newest character counting bytes, so the newest content is what stays.
        var bytes = 0;
        var start = 0;
        for (var index = text.Length - 1; index >= 0; index--)
        {
            bytes += Encoding.UTF8.GetByteCount(text.AsSpan(index, 1));
            if (bytes > MaxUnitBytes)
            {
                start = index + 1;
                break;
            }
        }

        // A surrogate pair cut in half would be a character this answer cannot carry.
        if (start < text.Length && char.IsLowSurrogate(text[start]))
        {
            start++;
        }

        return (StripPartialControlRun(text[start..]), true);
    }

    /// <summary>
    /// Drops a control sequence that starts the slice, whether its <c>ESC</c> survived the cut or not,
    /// and the <c>\r</c>/<c>\n</c> that ends the frame it belonged to.
    /// </summary>
    static string StripPartialControlRun(string text)
    {
        var index = 0;

        while (index < text.Length)
        {
            var rest = text.AsSpan(index);

            if (rest[0] == Escape)
            {
                var length = ControlSequenceLength(rest[1..]);
                if (length == 0)
                {
                    break;
                }

                index += length + 1;
                continue;
            }

            // A cut 'ESC[' leaves '[2K': a control sequence without its introducer, which is text.
            if (rest[0] == '[')
            {
                var length = ControlSequenceLength(rest);
                if (length == 0)
                {
                    break;
                }

                index += length;
                continue;
            }

            if (rest[0] is not ('\r' or '\n'))
            {
                break;
            }

            index++;
        }

        return index == 0 ? text : text[index..];
    }

    /// <summary>
    /// The length of a control sequence that begins at the start of <paramref name="span"/> (at its
    /// '[' introducer), or 0 when the span does not hold a complete one. A CSI runs from '[' through
    /// parameter bytes to a final byte in '@'..'~'.
    /// </summary>
    static int ControlSequenceLength(ReadOnlySpan<char> span)
    {
        if (span.Length < 2 || span[0] != '[')
        {
            return 0;
        }

        for (var index = 1; index < span.Length; index++)
        {
            var character = span[index];

            if (character is >= '@' and <= '~')
            {
                return index + 1;
            }

            // Anything outside the CSI parameter range is not a sequence this should guess at.
            if (character is not ((>= '0' and <= '9') or ';' or '?' or ':'))
            {
                return 0;
            }
        }

        return 0;
    }
}
