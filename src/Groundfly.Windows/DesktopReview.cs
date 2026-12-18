using Groundfly.Core;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

// Created only after per-share opt-in. A plan has one immutable human request.
// New plans and revoked turns cannot reuse a prior review or an image pair.
internal sealed class DesktopReview(IDecider service, string? request, bool spoken = false)
{
    internal Action<DecisionStage, DecisionResult?, long>? Observed { get; init; }

    internal async Task<DecisionResult?> Ask(DecisionStage stage, DesktopCommand step, byte[][] frames,
        Action stillActive, CancellationToken ct, string[]? candidates = null)
    {
        stillActive();
        ct.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        var input = new DecisionInput(stage, step.Label, frames, request, candidates, spoken);
        var result = await service.DecideAsync(input, ct).WaitAsync(ct);
        stillActive();
        ct.ThrowIfCancellationRequested();
        Observed?.Invoke(stage,result,(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        return result;
    }

    internal bool CanAutomate(DecisionResult? result) => result?.SupportsPreview(spoken) == true;

    // UIA uses screen pixels. PrintWindow captures only the selected client,
    // and resizing preserves the fractions along each axis.
    internal static Point ClientCenter(WindowFrame picture, DesktopMatch choice)
    {
        if (choice.Origin is not { } origin || !picture.Matches(origin.Scope) ||
            choice.Frame != picture.Bounds || choice.Scope is { } scope && scope != origin.Scope)
            throw new InvalidOperationException("Candidate source changed");
        var b = choice.Bounds;
        var client = origin.Scope.Client;
        var x = (b.Left + b.Width / 2 - client.Left) / client.Width;
        var y = (b.Top + b.Height / 2 - client.Top) / client.Height;
        if (!(x >= 0 && x < 1 && y >= 0 && y < 1))
            throw new InvalidOperationException("Candidate outside the captured client");
        return new Point(x,y);
    }

    // Use the client image, not desktop pixels. Ignore tiny caret and compression
    // changes. Even a large difference does not by itself mean the step worked.
    static byte[] Sample(BitmapSource s)
    {
        var scaled = new TransformedBitmap(s, new ScaleTransform(96d/s.PixelWidth,64d/s.PixelHeight));
        var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
        var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
        gray.CopyPixels(pixels,gray.PixelWidth,0);
        return pixels;
    }

    internal static double Change(WindowFrame before, WindowFrame after)
    {
        if (!before.SameSource(after)) return 1;
        if (before.Jpeg.AsSpan().SequenceEqual(after.Jpeg)) return 0;
        var left = Sample(before.Preview);
        var right = Sample(after.Preview);
        if (left.Length != right.Length) return 1;
        int changed = 0;
        for (var i = 0; i < left.Length; i++)
            if (Math.Abs(left[i] - right[i]) >= 12) changed++;
        return (double)changed / left.Length;
    }
}

public partial class DesktopBar
{
    async Task<WindowFrame> ReviewFrame(Action check, CancellationToken ct)
    {
        check();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var selected = target;
        var frame = await Task.Run(() => WindowFrame.Capture(selected), timeout.Token).WaitAsync(timeout.Token);
        check();
        if (selected != target || !frame.IsClientCurrent(selected)) throw new InvalidOperationException("Frame changed");
        return frame;
    }

    async Task<DesktopMatch> ResolvePoint(DesktopCommand point, DesktopReview? review, Action check,
        CancellationToken ct, DisplayBinding? displays)
    {
        Rect? projected = null;
        if (displays != null && point.Point is { } pixel)
        {
            var (area, active) = displays.Mark(pixel);
            // The foreground control tree cannot identify a thumbnail target.
            if (!active || target.Background || !target.Frame.IntersectsWith(area))
                return new(point, target.Frame, area, [], Mechanism.Highlight);
            projected = area;
        }
        if (review == null && projected == null) return await LocateAsync(point, ct);
        async Task<DesktopMatch[]> Candidates()
        {
            check();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var token = timeout.Token;
            var options = await Task.Run(() => target.PointCandidates(point, token, projected), token).WaitAsync(token);
            check();
            return options;
        }
        var choices = await Candidates();
        if (choices.Length == 1) return choices[0];
        if (review == null || choices.Length is < 2 or > 8) throw new InvalidOperationException("Ambiguous highlights");
        var picture = await ReviewFrame(check, ct);
        var labels = choices.Select((choice,i) =>
        {
            var center = DesktopReview.ClientCenter(picture,choice);
            return $"{i + 1}. {point.Value}，中心约在横向 {center.X:P0}，纵向 {center.Y:P0}";
        }).ToArray();
        Hint.Text = "有多个同名位置，正在核对…";
        var answer = await review.Ask(DecisionStage.Target,point,[picture.Jpeg],check,ct,labels);
        if (answer?.Target is not int index || index < 0 || index >= choices.Length)
            throw new InvalidOperationException("Unclear choice");
        var newest = await Candidates();
        if (!picture.IsClientCurrent(target) || newest.Length != choices.Length ||
            newest.Where((m,i) => m.Origin != choices[i].Origin || m.Bounds != choices[i].Bounds ||
                !m.Id.SequenceEqual(choices[i].Id)).Any()) throw new InvalidOperationException("Candidate moved");
        return newest[index];
    }

    async Task<Applied> CheckEffect(DesktopReview review, DesktopMatch match, WindowFrame before, Action check,
        CancellationToken ct)
    {
        Hint.Text = "操作已发出，正在核对画面…";
        // The first image must be acquired after Commit has returned. Never use
        // the most recently *received* frame of the independent live stream.
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(i == 0 ? 65 : 155,ct);
            var after = await ReviewFrame(check, ct);
            if (!before.SameSource(after)) throw new InvalidOperationException("Review source changed");
            if (DesktopReview.Change(before,after) < .0015) continue;
            var result = await review.Ask(DecisionStage.After,match.Command,[before.Jpeg,after.Jpeg],check,ct);
            if (result?.Verified == true)
            {
                var current = await ReviewFrame(check, ct);
                if (DesktopReview.Change(after,current) < .035)
                    return new(Outcome.Done,"画面复核通过。");
            }
            return new(Outcome.Unverified, result?.NeedsNewPlan == true ?
                "窗口内容已改变，后续步骤已停止。请按新画面重新指示。" : "结果未能确认。已暂停，没有再次执行。");
        }
        return new(Outcome.Unverified, "画面没有明显变化，已暂停。请核对结果，不会重复操作。");
    }
}
