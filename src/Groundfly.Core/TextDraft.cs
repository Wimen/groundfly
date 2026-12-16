namespace Groundfly.Core;

// The Windows executor can continue only text it wrote and verified in an
// initially empty editor. Values from unrelated documents never enter a draft.
public sealed class TextDraft
{
    public const int Limit = 2048;
    public string Text { get; }
    public int LastStart { get; }

    TextDraft(string text, int lastStart)
    {
        Text = text;
        LastStart = lastStart;
    }

    public static TextDraft Start(string first) => DesktopCommand.Literal(first, 256)
        ? new(first, 0) : throw new ArgumentException("Invalid initial text");

    // Offsets are UTF-16 code units. In a native multiline EDIT, CRLF counts
    // as two. Revising the following segment leaves its line break in place.
    public TextDraft? Continue(DesktopCommand next, bool multiline, out int start)
    {
        start = next.Action == DesktopAction.ReplaceLast ? LastStart : Text.Length;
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
