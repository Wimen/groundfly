using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

static class NativeEditingTests
{
    const string Title = "工作记录 🚀", First = Title+"\r\n原定周五", Revised = Title+"\r\n改到周四",
        Foreign = Title+"\r\n手动改动", User = "\r\n\t用户补充 📝  \r\n";

    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern nint CreateWindowEx(uint ex, string cls, string text, uint style, int x, int y, int w, int h,
        nint owner, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetFocus();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern nint SendMessage(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll", EntryPoint="SendMessageW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern nint Insert(nint hwnd, uint msg, nint w, string text);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool SetWindowText(nint hwnd, string text);
    // Pointer-bearing Rich Edit messages belong only in this control's own
    // process. Use them here as an independent oracle for the remote writer.
    [StructLayout(LayoutKind.Sequential)] struct LengthRequest { public uint Flags, CodePage; }
    [StructLayout(LayoutKind.Sequential)] struct Selection { public int Start, End; }
    [DllImport("user32.dll", EntryPoint="SendMessageW")]
    static extern nint Measure(nint hwnd, uint message, ref LengthRequest request, nint unused);
    [DllImport("user32.dll", EntryPoint="SendMessageW")]
    static extern nint ReadSelection(nint hwnd, uint message, nint unused, out Selection selection);

    delegate nint Subclass(nint hwnd, uint message, nuint w, nint l, nuint id, nuint apply);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint hwnd, Subclass proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint hwnd, Subclass proc, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd, uint message, nuint w, nint l);

    // Only the fixture's own UI thread installs this callback on its freshly
    // created control. Keep the delegate rooted until that process exits.
    static int replacements;
    static readonly Subclass DelayedReply = (hwnd,message,w,l,_,apply) =>
    {
        if (message != 0xC2) return DefSubclassProc(hwnd,message,w,l);
        if (++replacements != 1) return 0;
        var result = apply != 0 ? DefSubclassProc(hwnd,message,w,l) : 0;
        Thread.Sleep(850); // Exceed the 650 ms reply deadline after handling the input.
        return result;
    };

    static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text)));

    // Only this process creates the test fields or changes their state. The
    // parent receives handles, selection positions and a digest, never the text.
    internal static int Fixture()
    {
        bool rich = Environment.GetEnvironmentVariable("GROUNDFLY_TEST_MSFTEDIT")=="1";
        var library = rich ? NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,"Msftedit.dll")) : 0;
        var app = new Application();
        var host = new Window { Title="Groundfly native edit fixture", Width=540, Height=380, Left=24, Top=24 };
        host.Loaded += async (_,_) =>
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var root = new WindowInteropHelper(host).Handle;
            nint Field(int top, uint style, string cls="EDIT") => CreateWindowEx(0,cls,"",0x50810000 | style,
                8,top,360,top==8 ? 110 : 30,root,0,0,0);
            var edit = Field(8,0x10C4,rich ? "RICHEDIT50W" : "EDIT");
            var other = Field(130,0);
            var secret = Field(176,0x20);
            var readOnly = Field(220,0x800);
            var formatted = rich ? Field(266,0x10C4,"RICHEDIT50W") : 0;
            if (edit==0 || other==0 || secret==0 || readOnly==0 ||
                rich && (formatted==0 || SendMessage(edit,0x400+89,1|32,0)!=0)) // TM_PLAINTEXT | TM_MULTICODEPAGE
            { app.Shutdown(1); return; }
            int Units()
            {
                if (!rich) return (int)SendMessage(edit,0x0E,0,0);
                var request = new LengthRequest { Flags=2|8, CodePage=1200 }; // no GTL_USECRLF
                return (int)Measure(edit,0x400+95,ref request,0);
            }
            void Caret(int offset) => SendMessage(edit,0xB1,offset,offset);
            Console.WriteLine($"{root} {edit} {other} {secret} {readOnly} {formatted}");
            while (await Task.Run(Console.ReadLine) is { } command)
            {
                switch (command)
                {
                    case "focus": host.Activate(); Native.SetForegroundWindow(root); SetFocus(edit); break;
                    case "other": SetFocus(other); break;
                    case "select": SendMessage(edit,0xB1,1,3); break;
                    case "home": SendMessage(edit,0xB1,0,0); break;
                    case "end": Caret(Units()); break;
                    case "back": Caret(Units()-1); break;
                    case "limit": SendMessage(edit,0xC5,Title.Length+1,0); break;
                    case "reset": SendMessage(edit,0xC5,32767,0); break;
                    case "undo": SendMessage(edit,0xC7,0,0); break;
                    case "delay-write" or "delay-drop" when rich:
                        replacements = 0;
                        if (Native.GetWindowThreadProcessId(edit,out var pid)==0 || pid!=Environment.ProcessId ||
                            !SetWindowSubclass(edit,DelayedReply,1,command=="delay-write" ? 1u : 0u))
                        { app.Shutdown(1); return; }
                        break;
                    case "release" when rich:
                        if (!RemoveWindowSubclass(edit,DelayedReply,1)) { app.Shutdown(1); return; }
                        Console.WriteLine(replacements);
                        break;
                    case "foreign":
                        SetWindowText(edit,Foreign);
                        Caret(Units());
                        break;
                    case "blank": SetWindowText(edit,""); Caret(0); break;
                    case "user": Insert(edit,0xC2,1,User); break;
                    case "rename": host.Title += " (new document)"; break;
                    case "inspect": break;
                    default: app.Shutdown(1); return;
                }
                var text = new StringBuilder(2050);
                GetWindowText(edit,text,text.Capacity);
                int range;
                if (rich)
                {
                    ReadSelection(edit,0x400+52,0,out var selection); // EM_EXGETSEL
                    range = selection.Start | (selection.End<<16);
                }
                else range = (int)SendMessage(edit,0xB0,0,0);
                Console.WriteLine($"{Units()} {Digest(text.ToString().ReplaceLineEndings("\r\n"))} {range} {GetFocus()}");
            }
            app.Shutdown();
        };
        try { return app.Run(host); }
        finally { if (library != 0) NativeLibrary.Free(library); }
    }

    static void Require(bool ok, string stage)
    {
        if (!ok) throw new InvalidOperationException("Native edit test: "+stage);
    }

    internal static async Task<int> Run()
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOSS_API_KEY"))) return 2;
        await Exercise(false);
        await Exercise(true);
        return 0;
    }

    static async Task Exercise(bool rich)
    {
        var kind = rich ? "system Msftedit RICHEDIT50W plain text" : "Unicode EDIT";
        Console.WriteLine("Checking "+kind);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
            start.ArgumentList.Add(typeof(NativeEditingTests).Assembly.Location);
        start.ArgumentList.Add("--native-edit-fixture");
        start.Environment.Clear();
        if (rich) start.Environment["GROUNDFLY_TEST_MSFTEDIT"]="1";
        foreach (var key in new[] { "SystemRoot","WINDIR","TEMP","TMP","USERPROFILE","APPDATA","LOCALAPPDATA","DOTNET_ROOT","DOTNET_ROOT_X64" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key]=value;
        using var child = Process.Start(start)!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = stop.Token;
        try
        {
            var fields = (await child.StandardOutput.ReadLineAsync(ct))?.Split(' ').Select(nint.Parse).ToArray();
            if (fields is not [var root,var edit,var other,var secret,var readOnly,var formatted]) throw new InvalidOperationException();
            var target = new DesktopTarget(root);
            Require(target.Pid==child.Id && !child.HasExited,"process identity");
            async Task State(string command, string value, int? a=null, int? b=null)
            {
                await child.StandardInput.WriteLineAsync(command);
                if (command=="release")
                    Require(await child.StandardOutput.ReadLineAsync(ct)=="1","exactly one EM_REPLACESEL");
                var response = (await child.StandardOutput.ReadLineAsync(ct))?.Split(' ');
                if (response is not [var length,var digest,var selection,var focus] || !int.TryParse(length,out var end))
                    throw new InvalidOperationException("Invalid fixture response");
                Require(end==value.Length || rich && end==value.Length-value.AsSpan().Count('\n'),"native character count");
                int caret = command=="back" ? end-1 : end;
                int range = (a ?? caret) | ((b ?? caret)<<16);
                Require(digest==Digest(value) && int.Parse(selection)==range &&
                    nint.Parse(focus)==(command=="other" ? other : edit),"fixture "+command);
                if (value==First && command=="inspect")
                    Console.WriteLine($"Verified line break, CRLF units {value.Length}, native units {end}");
            }

            await State("focus","");
            Require(Native.GetForegroundWindow()==root && ClassicEdit.Empty(target,edit) &&
                ClassicEdit.Supported(target,edit,true) && ClassicEdit.Supported(target,other) &&
                !ClassicEdit.Supported(target,other,true) && !ClassicEdit.Supported(target,secret) &&
                !ClassicEdit.Supported(target,readOnly) && !ClassicEdit.Supported(target,root),"class and style checks");
            if (rich) Require(formatted!=0 && !ClassicEdit.Supported(target,formatted,true),"default rich text rejection");
            var dispatch = new DesktopDispatch();
            async Task Write(string before, int index, string insert, Outcome? expected=Outcome.Done, bool fill=false,
                Func<Task>? race=null, bool timeout=false)
            {
                var input = Native.LastInputTick();
                int claims = 0;
                bool? acknowledged = null;
                int error = 0;
                void Sent(bool ok, int code) { acknowledged=ok; error=code; }
                Applied? result = null;
                try
                {
                    result = await dispatch.RunAsync(ticket =>
                    {
                        var element = AutomationElement.FromHandle(edit);
                        void Check()
                        {
                            ticket.Token.ThrowIfCancellationRequested();
                            Require(!child.HasExited && Native.GetForegroundWindow()==root,"foreground");
                        }
                        bool done = fill ? ClassicEdit.Fill(target,element,insert,Check,ticket,Sent) :
                            ClassicEdit.Change(target,element,before,index,insert,Check,ticket,Sent);
                        return done ? new Applied(Outcome.Done,"") : Applied.Unknown;
                    },ct,onClaim:() =>
                    {
                        Interlocked.Increment(ref claims);
                        race?.Invoke().GetAwaiter().GetResult();
                    });
                }
                catch (InvalidOperationException) when (expected==null) { }
                if (timeout || acknowledged==false || result?.Outcome!=expected)
                    Console.WriteLine($"EM_REPLACESEL acknowledged {acknowledged}, error {error}, result {result?.Outcome}");
                if (timeout) Require(acknowledged==false && error is 0 or 1460,"missing native reply");
                if (result?.Outcome!=expected)
                {
                    int Read(uint message, int param=0) => (int)SendMessage(edit,message,param,0);
                    var lines = Read(0xba);
                    var last = Read(0xbb,lines-1);
                    var after = before[..Math.Clamp(index,0,before.Length)]+insert;
                    Console.WriteLine($"Native diagnostics, foreground {Native.GetForegroundWindow()==root}, input changed {Native.LastInputTick()!=input}, matches {ClassicEdit.Matches(target,edit,after)}, supported {ClassicEdit.Supported(target,edit,true)}");
                    Console.WriteLine($"Editor readback: length {Read(0x0e)}, selection {Read(0xb0):x}, lines {lines}, last {last}, count {Read(0xc1,last)}, undo {Read(0xc6)}");
                }
                Require(result?.Outcome==expected && claims==(expected==null ? 0 : 1) && !dispatch.Busy,
                    $"dispatch {claims} at {index}/{before.Length} plus {insert.Length}, result {result?.Outcome}, expected {expected}");
            }

            await Write("",0,Title,fill:true);
            await State("inspect",Title);
            await State("undo","");
            await Write("",0,Title);
            await Write(Title,Title.Length-1,"!",null); // Split surrogate pair.
            await Write(Title,-1,"!",null);
            await Write(Title,Title.Length+1,"!",null);
            await Write(Title,Title.Length,"\nNot CRLF",null);
            await Write(Title,Title.Length,"\0",null);
            await Write(Title,Title.Length,new string('x',2049-Title.Length),null);
            await State("limit",Title);
            await Write(Title,Title.Length,"xx",null);
            await State("reset",Title);
            await State("other",Title);
            await Write(Title,Title.Length,"!",null);
            await State("focus",Title);
            await State("select",Title,1,3);
            Require(ClassicEdit.Supported(target,edit,true) && !ClassicEdit.Matches(target,edit,Title),"selection");
            await Write(Title,0,"!",null);
            await State("inspect",Title,1,3);
            await State("home",Title,0,0);
            await Write(Title,Title.Length,"!",null);
            await State("inspect",Title,0,0);
            await State("end",Title);
            await Write(Title,0,"!",Outcome.Unverified,race:()=>State("select",Title,1,3));
            await State("inspect",Title,1,3);
            await State("end",Title);
            await Write(Title,Title.Length,First[Title.Length..]);
            await State("inspect",First);
            await State("back",First);
            Require(!ClassicEdit.Matches(target,edit,First),"caret moved by one after CRLF");
            await Write(First,First.Length,"!",null);
            await State("end",First);
            await Write(First,Title.Length+1,"!",null); // Split CRLF.
            await Write(First,Title.Length+2,Revised[(Title.Length+2)..]);
            await State("inspect",Revised);
            Require(ClassicEdit.Matches(target,edit,Revised),"verified suffix");
            const string Three = Revised+"\r\n\r\n🟢 复核", Final = Revised+"\r\n\r\n✅ 完成";
            await Write(Revised,Revised.Length,Three[Revised.Length..]);
            await State("inspect",Three);
            await Write(Three,Revised.Length+4,Final[(Revised.Length+4)..]);
            await State("inspect",Final);
            await Write(Final,Revised.Length,"");
            await State("inspect",Revised);
            await Write(Revised,Revised.Length,"\r\n");
            await State("inspect",Revised+"\r\n");
            await Write(Revised+"\r\n",Revised.Length,"");
            await State("inspect",Revised);
            var full = Revised.PadRight(2048,'x');
            await Write(Revised,Revised.Length,full[Revised.Length..]);
            await State("inspect",full);
            await Write(full,0,Revised);
            await State("inspect",Revised);
            if (rich)
            {
                // Same lost reply, opposite document outcomes. The second
                // case even has an existing undo entry from the earlier edit.
                await State("delay-write",Revised);
                await Write(Revised,Revised.Length,"!",timeout:true);
                await State("release",Revised+"!");
                await Write(Revised+"!",Revised.Length,"");
                await State("delay-drop",Revised);
                await Write(Revised,Revised.Length,"?",Outcome.Unverified,timeout:true);
                await State("release",Revised);
                Console.WriteLine("PASS / two delayed replies, one replacement each, only the verified change accepted");
            }
            await Write(Revised,0,"attempt",Outcome.Unverified,race:()=>State("foreign",Foreign));
            await State("inspect",Foreign);
            await Write(Revised,0,"attempt",null);
            await State("inspect",Foreign);
            // Fresh blank document, then a verified native write. These
            // observations must never alter the caret, focus or document.
            await State("blank","");
            await Write("",0,Title,fill:true);
            await State("inspect",Title);
            var item = AutomationElement.FromHandle(edit);
            var scope = ControlScope.Read(target);
            var bounds = item.Current.BoundingRectangle;
            var id = item.GetRuntimeId();
            var caption = WindowCatalog.TitleStamp(target);
            EditorDraft Seed(Rect area, int[] runtime, Mechanism kind) =>
                new(scope,area,runtime,edit,kind,null,TextDraft.Start(Title),caption);
            var seed = Seed(bounds,id,Mechanism.StandardEdit);
            Require(ReferenceEquals(seed,seed.TryContinue(target,ct)) &&
                Seed(bounds,id,Mechanism.Fill).TryContinue(target,ct) == null &&
                Seed(Rect.Empty,id,Mechanism.StandardEdit).TryContinue(target,ct) == null &&
                Seed(bounds,[],Mechanism.StandardEdit).TryContinue(target,ct) == null,
                "only the original native editor can continue");
            await State("other",Title);
            Require(seed.TryContinue(target,ct)==null,"handoff to a different focused control");
            await State("focus",Title);
            await State("select",Title,1,3);
            Require(seed.TryContinue(target,ct)==null,"handoff over a selection");
            await State("inspect",Title,1,3);
            await State("home",Title,0,0);
            Require(seed.TryContinue(target,ct)==null,"handoff with a moved caret");
            await State("inspect",Title,0,0);
            await State("end",Title);
            await State("user",Title+User);
            var resumed = seed.TryContinue(target,ct) ?? throw new InvalidOperationException("Missing user suffix");
            Require(resumed.Draft.Text == Title+User && !resumed.Draft.CanReplaceLast &&
                resumed.Draft.Continue(new(DesktopAction.ReplaceLast,"changed"),true,out _) == null &&
                ReferenceEquals(resumed,resumed.TryContinue(target,ct)) && seed.Draft.Text == Title,
                "user text retained exactly once without transferable replacement rights");
            await State("inspect",Title+User);
            bool cancelled=false;
            try { resumed.TryContinue(target,new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled=true; }
            Require(cancelled,"a cancelled handoff returns no draft");
            await State("foreign",Foreign);
            Require(resumed.TryContinue(target,ct)==null,"a changed suffix cannot rebase the protected draft");
            await State("blank","");
            Require(seed.TryContinue(target,ct)==null,"a cleared document has no assistant prefix");
            await Write("",0,Title,fill:true);
            await State("rename",Title);
            Require(seed.TryContinue(target,ct)==null,"title change at a stable HWND with identical text");
            await State("inspect",Title);
            Console.WriteLine($"PASS / {kind}, user handoff, native focus, selection, title, retained CRLF and stale edits");
            child.StandardInput.Close();
            await child.WaitForExitAsync(ct);
            Require(child.ExitCode==0,"fixture exit");
            Console.WriteLine($"PASS / {kind}, undo, CRLF append, suffix replacement, focus, selection and concurrent input");
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
