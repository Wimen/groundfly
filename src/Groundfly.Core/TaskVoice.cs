using System.Text.Json;

namespace Groundfly.Core;

// The audio worker may take control while WPF is busy. A pause is immediate.
// A resume wakes the observer, never a pending click. A stale speech result
// cannot release a newer hold, including a manual pause.
public sealed class TaskIntervention
{
    readonly Lock gate=new();
    TaskCompletionSource? held;
    long revision;
    string? update;

    public event Action? Changed;
    public bool Paused { get { lock (gate) return held!=null; } }
    public long Revision { get { lock (gate) return revision; } }
    public bool Current(long expected) { lock (gate) return held==null && revision==expected; }
    public long Pause()
    {
        long value;
        lock (gate)
        {
            held??=new(TaskCreationOptions.RunContinuationsAsynchronously);
            value=++revision;
        }
        Changed?.Invoke();
        return value;
    }
    public bool Resume(long expected,string? instruction=null)
    {
        if (instruction!=null && !DesktopCommand.Literal(instruction,120)) return false;
        TaskCompletionSource signal;
        lock (gate)
        {
            if (held==null || expected!=revision) return false;
            signal=held;
            held=null;
            ++revision;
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
// on its original connection. Only the separate visual planner can propose
// desktop input. In particular, a spoken correction is data for a fresh turn.
public sealed class TaskVoice(Func<string,TaskIntervention,CancellationToken,Task> run)
{
    internal const string Tool="control_task";
    string? goal;
    long speech;
    public TaskIntervention Control { get; }=new();
    public bool Stopped { get; private set; }
    public bool Active => Volatile.Read(ref goal)!=null;
    public void Begin(string text)
    {
        if (!DesktopCommand.Literal(text,256) || Interlocked.CompareExchange(ref goal,text,null)!=null)
            throw new InvalidOperationException("Invalid task transition");
    }
    internal Task RunAsync(CancellationToken ct) => run(goal!,Control,ct);

    // Capture happens before the cloud has decided whether this is speech.
    // The returned callback belongs only to the matching server VAD start.
    internal Action Capture()
    {
        long stamp=Control.Pause();
        return ()=>speech=stamp;
    }
    internal void SpeechStarted(Action? matched)
    {
        if (matched==null) speech=Control.Pause();
        else matched();
    }

    // The microphone is already streaming. Only update the tool and its
    // instructions. Reconfiguring the active audio format or VAD can abort
    // the original connection and lose the beginning of an interruption.
    internal static object Configuration => new
    {
        instructions="""
            用户已经开始一项持续协作。现在你只负责听取用户对当前任务的实时控制。仅根据用户最新的这一句话调用一次 control_task。
            “先等等、暂停、别动、先别下”用 pause。“继续、接着下、好了可以继续了”用 resume。明确结束或取消整项任务，例如“不下了、停止协作、结束这局”用 stop。
            用户明确要求调整当前任务并继续，例如“换个位置下”时用 revise，instruction 只填用户刚说的原话，不做任何推断。不明确、提问、否定继续、背景说话、无关内容或切换任务都用 pause。
            不执行桌面操作，不调用其他工具，不复述先前任务。每次只提交这次语音的一个决定。除 revise 外不要传 instruction。
            """,
        tools=new[]{new {type="function",function=new {
            name=Tool,description="控制当前任务。只听取最新一句语音。",
            parameters=new {type="object",required=new[]{"action"}, additionalProperties=false,
                properties=new {action=new {type="string",@enum=new[]{"pause","resume","stop","revise"}},
                    instruction=new {type="string",maxLength=120}}}
        }}}
    };

    internal string Apply(string? arguments)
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
            // A repeated pause merely acknowledges a hold that already
            // exists. Every state-changing directive still needs its own stamp.
            if (action=="pause" && data.EnumerateObject().Count()==1) return "paused";
            if (Control.Revision!=stamp) return "ignored";
            if (action=="revise" && data.EnumerateObject().Count()==2 &&
                RealtimeResponse.Str(data,"instruction") is { } text && Control.Resume(stamp,text))
                return "revised";
            if (data.EnumerateObject().Count()!=1) return "ignored";
            if (action=="stop") { Stopped=true; return "stopped"; }
            return action switch
            {
                "resume" when Control.Resume(stamp)=>"resumed",
                _=>"ignored"
            };
        }
        catch (JsonException) { return "ignored"; }
    }
}
