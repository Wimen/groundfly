using System.IO;
using System.Net.WebSockets;
using Groundfly.Core;

namespace Groundfly.Windows;

// A session-local reader for an existing speech task. No device access,
// alternate provider, desktop tool, history or background polling.
internal sealed class TaskScreenReader
{
    readonly CloudProfile profile;
    readonly ChangedControl controls=new();

    internal TaskScreenReader(CloudProfile profile)
    {
        if (!profile.UseRtc || profile.ConflictingKeys) throw new InvalidOperationException();
        this.profile=profile;
    }

    internal Task RememberAsync(CollaborationView view,CancellationToken ct) => controls.RememberAsync(view,ct);

    // Permission, quota and account rejections end the session through the
    // regular model-error path. A transient failed read needs human handback.
    internal static bool Unavailable(Exception ex) =>
        ex.Data[nameof(FailureKind)] is not (FailureKind.BillingOrLimit or FailureKind.Permission) &&
        ex is TimeoutException or WebSocketException or InvalidDataException or IOException;

    internal async Task<Collaboration.Evidence> ReadAsync(CollaborationView? before,CollaborationView scene,
        QwenVideoFrame video,Collaboration.ReadFocus focus,Action check,CancellationToken ct,bool canvas=false)
    {
        check();
        if (scene.Stamp.Revision!=video.Revision) throw new InvalidDataException("Stale published view");
        // An unrelated changed label cannot describe a drawing surface.
        var visible=canvas ? null : await controls.ReadAsync(before,scene,ct);
        check();
        if (visible!=null) return new(Collaboration.EvidenceSource.Control,visible);

        // When the control identity is ambiguous (e.g. a drawing surface),
        // ask the same Omni model for a single read-only description.
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var session=new ProviderSession(profile);
            // Both operations belong to this validated, current frame.
            // Only the transport handshake runs before encoding completes.
            var encode=Task.Run(()=>WindowFrame.PublishedJpeg(video),limit.Token);
            await Task.WhenAll(session.ConnectAsync(limit.Token),encode).WaitAsync(limit.Token);
            check();
            var text=await QwenImageObserver.ReadAsync(session.Wire,await encode,focus.Text,check,limit.Token,
                canvas,focus.OutcomeOnly);
            check();
            return new(Collaboration.EvidenceSource.Video,text);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            throw new TimeoutException("Screen observation timed out");
        }
    }
}
