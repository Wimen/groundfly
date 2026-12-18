using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Groundfly.Core;

// A draft starts with a verified write to an empty editor. A later handoff
// may protect an appended user suffix. The document stays local to Windows.
public sealed class TextDraft
{
    public const int Limit = 2048;
    [JsonIgnore]
    public string Text { get; }
    [JsonIgnore]
    public int LastStart { get; }
    public bool CanReplaceLast => LastStart < Text.Length;

    TextDraft(string text, int lastStart)
    {
        Text = text;
        LastStart = lastStart;
    }

    public static TextDraft Start(string first) => DesktopCommand.Literal(first, 256)
        ? new(first, 0) : throw new ArgumentException("Invalid initial text");

    // Called only after Windows has identified the original native editor.
    // Never guess where an edit belongs. Exact UTF-16 prefix equality also
    // preserves every earlier user segment across repeated handoffs.
    public TextDraft? WithUserAppend(string? observed)
    {
        if (observed == null || observed.Length > Limit || !observed.StartsWith(Text,StringComparison.Ordinal))
            return null;
        if (observed.Length == Text.Length) return this;
        var suffix = observed.AsSpan(Text.Length);
        while (!suffix.IsEmpty)
        {
            if (suffix.StartsWith("\r\n")) { suffix = suffix[2..]; continue; }
            if (suffix[0] == '\t') { suffix = suffix[1..]; continue; }
            if (Rune.DecodeFromUtf16(suffix,out var rune,out int length) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return null;
            suffix = suffix[length..];
        }
        // No assistant-owned tail remains until the next successful append.
        return new(observed,observed.Length);
    }

    // Offsets are UTF-16 code units. In a native multiline EDIT, CRLF counts
    // as two. Revising the following segment leaves its line break in place.
    public TextDraft? Continue(DesktopCommand next, bool multiline, out int start)
    {
        start = next.Action == DesktopAction.ReplaceLast ? LastStart : Text.Length;
        if (next.Action == DesktopAction.ReplaceLast && !CanReplaceLast) return null;
        if (!next.ContinuesText || next.Target != null || next.Point != null || next.Note != null ||
            next.Shape != MarkerShape.Box || !DesktopCommand.Literal(next.Value, 256)) return null;
        bool line = next.Action == DesktopAction.NewLine;
        if (line && !multiline) return null;
        int last = start + (line ? 2 : 0);
        if (last + next.Value.Length > Limit) return null;
        var text = string.Concat(Text.AsSpan(0, start), line ? "\r\n" : "", next.Value);
        return new(text, last);
    }

    public override string ToString() => nameof(TextDraft);
}
