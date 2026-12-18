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
    bool awaitingControl, watching, rebaseWait, choosing;
    long? missedControl, missedPosition;
    EndRequest? ending;

    public QwenTrackPlanner? TrackPlanner { get; internal set; }
    public event Action? Changed;
    // A side question may only display text. Its payload has no target,
    // coordinates, app command, instruction update or handback flag.
    public readonly record struct Answer(long Revision,string Text,bool OnScreen,bool Watching)
    {
        // Keep the provider's display choice available for diagnostics.
        // An active visual wait already has a place for a short reply.
        public bool PreferMargin => OnScreen || Watching;
    }
    public event Action<Answer>? Answered;
    internal readonly record struct EndRequest(long Revision,string Call);
    internal EndRequest? Ending { get { lock (gate) return ending; } }
    public bool EndingTask => Ending!=null;
    internal bool OwnsEnd(EndRequest request)
    {
        lock (gate) return ending==request && revision==request.Revision && !awaitingControl && held!=null;
    }
    public bool Paused { get { lock (gate) return held!=null; } }
    public bool CanResume { get { lock (gate) return held!=null && !awaitingControl && ending==null; } }
    public bool NeedsSpokenChoice { get { lock (gate) return choosing; } }
    public bool NeedsPositionHelp { get { lock (gate) return held!=null && missedPosition==revision; } }
    public bool RepeatControl { get { lock (gate) return missedControl==revision; } }
    public bool RepeatSpokenChoice { get { lock (gate) return choosing && missedControl==revision; } }
    internal bool MissedControl(long expected)
    {
        lock (gate)
        {
            // A superseded utterance must never change a newer hold's UI.
            if (!awaitingControl || held==null || expected!=revision || ending!=null) return false;
            missedControl=expected;
        }
        Changed?.Invoke();
        return true;
    }
    public bool RestoringWait { get { lock (gate) return held==null && watching && rebaseWait; } }
    public long Revision { get { lock (gate) return revision; } }
    internal long SpeechBarrier { get { lock (gate) return speechBarrier; } }
    public bool Current(long expected) { lock (gate) return held==null && revision==expected; }
    // A revised request can replace the words allowed for a browser
    // search. Never expose a pending or already superseded correction.
    public string? PendingInstruction(long expected)
    {
        lock (gate) return held==null && revision==expected ? update : null;
    }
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
            if (!speech) choosing=false;
            value=++revision;
            if (!speech)
            {
                speechBarrier=value;
                watching=rebaseWait=false;
            }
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
    public bool Hold(long expected) => Hold(expected,false,false);
    internal bool HoldForChoice(long expected) => Hold(expected,true,false);
    public bool RecheckSelection(long expected) => Hold(expected,true,true);
    internal bool HoldForPosition(long expected) => Hold(expected,false,false,position:true);
    bool Hold(long expected,bool choice,bool clearSelection,bool position=false)
    {
        lock (gate)
        {
            if (revision!=expected || held!=null || choice && TrackPlanner==null) return false;
            held=new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (choice)
            {
                // There is no outstanding call for a button to answer. Only
                // a new, attributed control may own a fresh observation.
                choosing=awaitingControl=true;
                // Keep a pending spoken choice through a text omission.
                // Never reuse it after the host reports reordered results.
                if (clearSelection) update=null;
            }
            watching=rebaseWait=false;
            speechBarrier=++revision;
            if (position) missedPosition=revision;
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
            // Never infer a return to passive observation across a second,
            // unresolved utterance. It could itself have requested a pause.
            if (awaitingControl) watching=rebaseWait=false;
            awaitingControl=true;
        }
        Changed?.Invoke();
    }
    internal bool AcceptPause(long expected,string spokenCall)
    {
        lock (gate)
        {
            if (held==null || expected!=revision || ending!=null || !awaitingControl || TrackPlanner==null) return false;
            TrackPlanner.Handoff(spokenCall);
            watching=rebaseWait=awaitingControl=choosing=false;
        }
        Changed?.Invoke();
        return true;
    }
    // Only a displayed visual wait may resume observation after a question.
    // Never infer this from a proposal that may still be in flight.
    internal void Watch(long expected,bool active)
    {
        lock (gate) if (revision==expected && held==null) watching=active;
    }
    internal bool TakeWaitBaseline(long expected)
    {
        lock (gate)
        {
            if (revision!=expected || held!=null || !watching || !rebaseWait) return false;
            rebaseWait=false;
            return true;
        }
    }
    internal bool AcceptQuery(long expected,string spokenCall,string text,bool onScreen)
    {
        TaskCompletionSource? wake=null;
        Answer answer;
        Action<Answer> show;
        lock (gate)
        {
            if (held==null || expected!=revision || ending!=null || !awaitingControl ||
                TrackPlanner==null || Answered is not { } listener) return false;
            show=listener;
            // Like pause, this call owns at most one future observation.
            // A subsequent spoken control replaces it without a second receipt.
            TrackPlanner.Handoff(spokenCall);
            awaitingControl=choosing=false;
            if (watching)
            {
                wake=held;
                held=null;
                speechBarrier=++revision;
                rebaseWait=true;
            }
            answer=new(revision,text,onScreen,watching);
        }
        try
        {
            Changed?.Invoke();
            show(answer);
        }
        finally { wake?.TrySetResult(); }
        return true;
    }
    internal bool EndTask(long expected,string spokenCall)
    {
        TaskCompletionSource wake;
        lock (gate)
        {
            if (held==null || expected!=revision || ending!=null || !awaitingControl || TrackPlanner==null) return false;
            ending=new(expected,spokenCall);
            watching=rebaseWait=awaitingControl=choosing=false;
            wake=held;
        }
        // Keep input revoked. Let any issued operation finish its readback
        // before the next observer boundary acknowledges the end request.
        wake.TrySetResult();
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
            if (held==null || expected!=revision || ending!=null || awaitingControl && spokenCall==null) return false;
            watching=rebaseWait=awaitingControl=choosing=false;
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
                if (held==null || ending!=null) return (revision,update);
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
    internal const string AnswerTool="answer_user";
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
    internal bool MissingDirective()
    {
        long stamp=speech;
        speech=0;
        return stamp!=0 && Control.MissedControl(stamp);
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
        tools=new[]{ControlTool(false)}
    };

    internal static object ControlTool(bool onTracks)
    {
        string[] actions=onTracks ? ["pause","resume","stop","revise","end_task"]
            : ["pause","resume","stop","revise"];
        var fields=new Dictionary<string,object>
        {
            ["action"]=new {type="string",@enum=actions},
            ["instruction"]=new {type="string",minLength=1,maxLength=120,
                description="只在 revise 时填写本句原话。resume 和其余动作必须省略此字段。"}
        };
        return new {type="function",function=new {
            name=Tool,description=onTracks
                ? "交还原任务用 resume（包括说明自己已做完某步并请继续）。要求新操作或改目标用 revise。提问和屏幕旁注用 answer_user。"
                : "控制当前任务。只听取最新一句语音。",
            parameters=new {type="object",required=new[]{"action"},additionalProperties=false,properties=fields}
        }};
    }

    // A separate tool gives the model somewhere to put an answer without
    // requesting a new plan. It has no instruction, target or input fields.
    internal static object AnswerDefinition => new { type="function",function=new {
        name=AnswerTool,description="回答用户插话，或按要求在屏幕旁写一条提示。保持原任务和等待条件。",
        parameters=new { type="object",required=new[]{"display","text"},additionalProperties=false,properties=new {
            display=new {type="string",@enum=new[]{"screen_note","reply"},description="要求在旁边写字或标注用 screen_note，其他回答用 reply。看屏等待时简答也优先在窗口旁显示。"},
            text=new {type="string",maxLength=80,description="直接给用户看的短句。没有可信数据就说明无法判断，不能猜测或均分数值。"}
        }}
    }};

    internal string Apply(string? arguments,string? spokenCall=null,bool answerOnly=false)
    {
        if (speech==0) return "ignored";
        long stamp=speech;
        speech=0;
        var state=ApplyDirective(arguments,spokenCall,stamp,answerOnly);
        if (state=="ignored") Control.MissedControl(stamp);
        return state;
    }

    string ApplyDirective(string? arguments,string? spokenCall,long stamp,bool answerOnly)
    {
        if (arguments is not {Length:>0 and <=1024}) return "ignored";
        try
        {
            using var doc=JsonDocument.Parse(arguments,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=3});
            var data=doc.RootElement;
            if (data.ValueKind!=JsonValueKind.Object || !Control.Paused) return "ignored";
            string? Field(string name)
            {
                try { return RealtimeResponse.Str(data,name); }
                catch (InvalidOperationException) { return null; } // Unpaired Unicode escape.
            }
            if (answerOnly)
            {
                var display=Field("display");
                var reply=Field("text");
                return spokenCall!=null && data.EnumerateObject().Count()==2 &&
                    display is "screen_note" or "reply" && DesktopCommand.Literal(reply,80) &&
                    Control.AcceptQuery(stamp,spokenCall,reply!.Trim(),display=="screen_note")
                    ? "answered" : "ignored";
            }
            var action=Field("action");
            // A confirmed pause keeps its own tool pending for a later
            // manual handback. It cannot grant control over a newer hold.
            if (action=="pause" && data.EnumerateObject().Count()==1)
            {
                if (Control.TrackPlanner==null) return "paused";
                return spokenCall!=null && Control.AcceptPause(stamp,spokenCall) ? "paused" : "ignored";
            }
            if (Control.Revision!=stamp) return "ignored";
            if (action=="revise" && data.EnumerateObject().Count()==2 &&
                Field("instruction") is { } text && Control.Resume(stamp,text,spokenCall))
                return "revised";
            if (data.EnumerateObject().Count()!=1) return "ignored";
            if (action=="stop") { Stopped=true; return "stopped"; }
            return action switch
            {
                "end_task" when spokenCall!=null && Control.EndTask(stamp,spokenCall)=>"ending",
                "resume" when Control.Resume(stamp,null,spokenCall)=>"resumed",
                _=>"ignored"
            };
        }
        catch (JsonException) { return "ignored"; }
    }
}
