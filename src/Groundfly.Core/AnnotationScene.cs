namespace Groundfly.Core;

public enum MarkPlacement { Auto, Top, Right, Bottom, Left, TopLeft, TopRight, BottomLeft, BottomRight, Center }

// Id is local and stable for the lifetime of this mark. Number is its
// optional spoken/displayed number in the current group.
public sealed record AnnotationItem(long Id, int Number, string? Text, MarkStyle Style = default,
    MarkPlacement Placement = MarkPlacement.Auto);

// A new scene supersedes the previous group. An edit cannot add a target,
// renumber the remaining labels, or refer to a mark in a retired scene.
public sealed class AnnotationScene
{
    static long nextId;
    public IReadOnlyList<AnnotationItem> Items { get; }
    public bool IsNote { get; }

    AnnotationScene(AnnotationItem[] items, bool note)
    {
        Items = Array.AsReadOnly(items);
        IsNote = note;
    }

    public static AnnotationScene Note(string text, MarkStyle style = default)
    {
        if (!DesktopCommand.Literal(text, 80)) throw new ArgumentException(nameof(text));
        return new([new(Interlocked.Increment(ref nextId),0,text,style)],true);
    }

    // Keep each line's identity when appending. Removing an earlier line
    // cannot renumber a reference that might still be in flight.
    public AnnotationScene? AppendNote(string text)
    {
        if (!IsNote || Items.Count is 0 or >= DesktopPlan.Limit || !DesktopCommand.Literal(text,80)) return null;
        var existing=Items.Select(item=>item.Number==0 ? item with { Number=1 } : item).ToArray();
        int number=Enumerable.Range(1,DesktopPlan.Limit).First(n=>existing.All(i=>i.Number!=n));
        return new([..existing,new(Interlocked.Increment(ref nextId),number,text)],true);
    }

    public static AnnotationScene Guide(IReadOnlyList<string?> captions, MarkStyle style = default)
    {
        if (captions.Count is < 1 or > DesktopPlan.Limit ||
            captions.Any(s=>s != null && !DesktopCommand.Literal(s,36)))
            throw new ArgumentException(nameof(captions));
        return new(captions.Select((s,index) => new AnnotationItem(Interlocked.Increment(ref nextId),
            captions.Count == 1 ? 0 : index + 1, s, style)).ToArray(),false);
    }

    internal static MarkPlacement? Position(string value) => value switch
    {
        "top" => MarkPlacement.Top, "bottom" => MarkPlacement.Bottom,
        "left" => MarkPlacement.Left, "right" => MarkPlacement.Right,
        "top_left" => MarkPlacement.TopLeft, "top_right" => MarkPlacement.TopRight,
        "bottom_left" => MarkPlacement.BottomLeft, "bottom_right" => MarkPlacement.BottomRight,
        "center" => MarkPlacement.Center,
        _ => null
    };

    // An empty result means the user cleared the last mark. A null result
    // means the request was invalid and leaves the original scene untouched.
    public AnnotationScene? Edit(DesktopCommand command)
    {
        if (!command.ValidDrawing || command.Action != DesktopAction.Annotation || Items.Count == 0) return null;
        if (command.Value == "text" && (Items.Count > 1 && command.MarkNumber == null ||
            !DesktopCommand.Literal(command.Replacement, IsNote ? 80 : 36))) return null;

        var next = new List<AnnotationItem>(Items.Count);
        bool found = false;
        foreach (var item in Items)
        {
            if (command.MarkNumber is int requested && Math.Max(1,item.Number) != requested)
            {
                next.Add(item);
                continue;
            }
            found = true;
            if (command.Value == "clear") continue;
            next.Add(command.Value switch
            {
                "text" => item with { Text = command.Replacement },
                "reset" => item with { Style = default, Placement = MarkPlacement.Auto },
                _ when Position(command.Value) is { } place => item with { Placement = place },
                _ => item with { Style = item.Style.Change(command.Value)!.Value }
            });
        }
        return found ? new(next.ToArray(),IsNote) : null;
    }
}
