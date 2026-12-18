using System.Text.Json;

namespace Groundfly.Core;

// The audio worker may take control while WPF is busy. A pause is immediate.
// A resume wakes the observer, never a pending click. A stale speech result
// cannot release a newer hold, including a manual pause.
public sealed class TaskIntervention
{
    readonly Lock gate=new();
    TaskCompletionSource? held;
    long revision, speechBarrier;
    string? update;
    bool awaitingControl;

    public QwenTrackPlanner? TrackPlanner { get; internal set; }
    public event Action? Changed;
    public bool Paused { get { lock (gate) return held!=null; } }
    public bool CanResume { get { lock (gate) return held!=null && !awaitingControl; } }
    public long Revision { get { lock (gate) return revision; } }
    internal long SpeechBarrier { get { lock (gate) return speechBarrier; } }
    public bool Current(long expected) { lock (gate) return held==null && revision==expected; }
    // Only a pre-dispatch check may signal a retired observation. Once a
    // native effect has been issued, its actual readback must be settled.
    internal sealed class Superseded : Exception { }
    public void CheckObservation(long expected)
    {
        if (!Current(expected)) throw new Superseded();
    }

    public long Pause() => Pause(false);
    internal long PauseForSpeech() => Pause(true);
    long Pause(bool speech)
    {
        long value;
        lock (gate)
        {
            held??=new(TaskCreationOptions.RunContinuationsAsynchronously);
            value=++revision;
            if (!speech) speechBarrier=value;
        }
        Changed?.Invoke();
        return value;
    }
    // A VAD item may contain several microphone onsets. Only consecutive
    // speech holds can extend it. An intervening F8, focus change or manual
    // handback invalidates the entire old utterance, including later syllables.
    internal bool ExtendsSpeech(long first,long next)
    {
        lock (gate) return first>speechBarrier && first<next && next==revision;
    }
    // A tool asking for an explicit hold must not overwrite a newer pause
    // or a correction that arrived between display and the state transition.
    public bool Hold(long expected)
    {
        lock (gate)
        {
            if (revision!=expected || held!=null) return false;
            held=new(TaskCreationOptions.RunContinuationsAsynchronously);
            speechBarrier=++revision;
        }
        Changed?.Invoke();
        return true;
    }
    // A new server speech turn retires the previous tool ID. Do not let a
    // button click answer that old tool while the new control is unresolved.
    // Local noise alone has no server turn and leaves manual resume available.
    internal void AwaitControl()
    {
        if (TrackPlanner==null) return;
        lock (gate)
        {
            if (held==null)
            {
                held=new(TaskCreationOptions.RunContinuationsAsynchronously);
                speechBarrier=++revision;
            }
            awaitingControl=true;
        }
        Changed?.Invoke();
    }
    internal bool AcceptPause(long expected,string spokenCall)
    {
        lock (gate)
        {
            if (held==null || expected!=revision || !awaitingControl || TrackPlanner==null) return false;
            TrackPlanner.Handoff(spokenCall);
            awaitingControl=false;
        }
        Changed?.Invoke();
        return true;
    }
    public bool Resume(long expected,string? instruction=null) => Resume(expected,instruction,null);
    internal bool Resume(long expected,string? instruction,string? spokenCall)
    {
        if (instruction!=null && !DesktopCommand.Literal(instruction,120)) return false;
        TaskCompletionSource signal;
        lock (gate)
        {
            if (held==null || expected!=revision || awaitingControl && spokenCall==null) return false;
            awaitingControl=false;
            // Publish ownership before the observer can see this hold lift.
            // A stale speech result must never claim the next observation.
            if (spokenCall!=null) TrackPlanner?.Handoff(spokenCall);
            signal=held;
            held=null;
            speechBarrier=++revision;
            if (instruction!=null) update=instruction;
        }
        signal.TrySetResult();
        Changed?.Invoke();
        return true;
    }

    internal async Task<(long Revision,string? Update)> Ready(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Task wait;
            lock (gate)
            {
                if (held==null) return (revision,update);
                wait=held.Task;
            }
            await wait.WaitAsync(ct);
        }
    }
    internal void Consume(long expected)
    {
        lock (gate) if (revision==expected) update=null;
    }
}

// A live invitation hands the microphone to a narrower control vocabulary
// on its original connection. Only the planner for a fresh observation may
// propose desktop input. A spoken correction is data for that next turn.
public sealed class TaskVoice(Func<string,TaskIntervention,CancellationToken,Task> run)
{
    internal const string Tool="control_task";
    string? goal;
    long speech;
    TaskIntervention control=new();
    public TaskIntervention Control => Volatile.Read(ref control);
    public bool Stopped { get; private set; }
    internal string Goal => goal ?? throw new InvalidOperationException("Missing task");
    public bool Active => Volatile.Read(ref goal)!=null;
    public void Begin(string text)
    {
        if (!DesktopCommand.Literal(text,256) || Interlocked.CompareExchange(ref goal,text,null)!=null)
            throw new InvalidOperationException("Invalid task transition");
    }
    internal Task RunAsync(CancellationToken ct) => run(goal!,Control,ct);

    // The event reader calls this while the microphone's onset gate is
    // closed. A hold or callback on the old control can never own a second task.
    internal bool Rearm(QwenTrackPlanner planner)
    {
        if (!Active || Stopped || !ReferenceEquals(Control.TrackPlanner,planner) || !planner.CanReturn) return false;
        speech=0;
        Volatile.Write(ref control,new TaskIntervention());
        Volatile.Write(ref goal,null);
        return true;
    }

    // Capture happens before the cloud has decided whether this is speech.
    // The returned callback belongs only to the matching server VAD start.
    internal Action Capture()
    {
        var owner=Control;
        long stamp=owner.PauseForSpeech();
        return ()=>
        {
            if (ReferenceEquals(owner,Control) && (speech==0 || owner.ExtendsSpeech(speech,stamp)))
                speech=stamp;
        };
    }
    internal void SpeechStarted(Action? matched)
    {
        speech=0;
        if (matched==null) speech=Control.PauseForSpeech();
        else matched();
        Control.AwaitControl();
    }

    // The microphone is already streaming. Only update the tool and its
    // instructions. Reconfiguring the active audio format or VAD can abort
    // the original connection and lose the beginning of an interruption.
    internal static object Configuration => new
    {
        instructions="""
            用户已经开始一项持续协作。现在你只负责听取用户对当前任务的实时控制。仅根据用户最新的这一句话调用一次 control_task。
            按整句意图判断交接。要求等待或暂停用 pause，明确交还控制权用 resume，明确结束整项任务用 stop。提问、否定、转述、引用、条件未满足或将来才会交接的说法均不能作为已经交接的依据。
            用户明确要求调整当前任务并继续，例如“把这一行改成周三”时用 revise，instruction 只填用户刚说的原话，不做任何推断。不明确、提问、否定继续、背景说话、无关内容或切换任务都用 pause。
            不执行桌面操作，不调用其他工具，不复述先前任务。每次只提交这次语音的一个决定。除 revise 外不要传 instruction。
            """,
        tools=new[]{new {type="function",function=new {
            name=Tool,description="控制当前任务。只听取最新一句语音。",
            parameters=new {type="object",required=new[]{"action"}, additionalProperties=false,
                properties=new {action=new {type="string",@enum=new[]{"pause","resume","stop","revise"}},
                    instruction=new {type="string",maxLength=120}}}
        }}}
    };

    internal string Apply(string? arguments,string? spokenCall=null)
    {
        if (arguments is not {Length:>0 and <=1024} || speech==0) return "ignored";
        long stamp=speech;
        speech=0;
        try
        {
            using var doc=JsonDocument.Parse(arguments,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=3});
            var data=doc.RootElement;
            if (data.ValueKind!=JsonValueKind.Object || !Control.Paused) return "ignored";
            var action=RealtimeResponse.Str(data,"action");
            // A confirmed pause keeps its own tool pending for a later
            // manual handback. It cannot grant control over a newer hold.
            if (action=="pause" && data.EnumerateObject().Count()==1)
            {
                if (Control.TrackPlanner==null) return "paused";
                return spokenCall!=null && Control.AcceptPause(stamp,spokenCall) ? "paused" : "ignored";
            }
            if (Control.Revision!=stamp) return "ignored";
            if (action=="revise" && data.EnumerateObject().Count()==2 &&
                RealtimeResponse.Str(data,"instruction") is { } text && Control.Resume(stamp,text,spokenCall))
                return "revised";
            if (data.EnumerateObject().Count()!=1) return "ignored";
            if (action=="stop") { Stopped=true; return "stopped"; }
            return action switch
            {
                "resume" when Control.Resume(stamp,null,spokenCall)=>"resumed",
                _=>"ignored"
            };
        }
        catch (JsonException) { return "ignored"; }
    }
}
