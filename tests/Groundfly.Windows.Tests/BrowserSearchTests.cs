using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Groundfly.Windows;
using static Groundfly.Windows.Native;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Accessible=Accessibility.IAccessible;

// Temporary hosted diagnostic. Two approved public pages, no debugger,
// no pointer movement, UIA Invoke, input, game participation or mutations.
// Classify the foreground public document and stop on access gates.
// Never emit a URL, label, page text, DOM, screenshot or attribute dump.
internal sealed class BrowserSearchTests(IsolatedEdge edge,DesktopTarget target,CancellationToken ct,int site)
{
    internal const string First="https://gomoku.com/zh-cn/";
    internal const string Second="https://wuziqi.xuecan.net/";
    static string Report => Environment.GetEnvironmentVariable("SEARCH_REPORT") ?? throw new InvalidOperationException();
    static void Log(string text)=>File.AppendAllText(Report,"OBS "+text+"\n",new UTF8Encoding(false));
    static readonly TreeWalker Walker=TreeWalker.RawViewWalker;
    static readonly Guid Service=typeof(Accessible).GUID;
    static readonly Condition Shown=new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
    static bool ReadError(Exception ex)=>ex is COMException or ElementNotAvailableException or ArgumentException or
        InvalidOperationException or InvalidCastException or NotSupportedException or NotImplementedException or TimeoutException;
    static T Try<T>(Func<T> read,T fallback)
    {
        try{return read();}catch(Exception ex) when(ReadError(ex)){return fallback;}
    }

    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromPoint(WindowNavigation.Point point,
        [MarshalAs(UnmanagedType.Interface)] out Accessible? accessible,[MarshalAs(UnmanagedType.Struct)] out object? child);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProvider
    {
        [PreserveSig] int QueryService(in Guid service,in Guid iid,[MarshalAs(UnmanagedType.Interface)] out IAccessible2_2? node);
    }
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActionProvider
    {
        [PreserveSig] int QueryService(in Guid service,in Guid iid,[MarshalAs(UnmanagedType.Interface)] out IAction? actions);
    }
    // Public IA2 IDLs from LinuxA11y/IAccessible2, matching Chromium's
    // documented accessibility provider. Only read methods are called.
    [ComImport,Guid("B70D9F59-3B5A-4DBA-AB9E-22012F607DF5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAction
    {
        [PreserveSig] int Count(out int actions);
    }
    [ComImport,Guid("6C9430E9-299D-4E6F-BD01-A82A1E88D3FF"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAccessible2_2
    {
        void GetTypeInfoCount(); void GetTypeInfo(); void GetIDsOfNames(); void Invoke();
        void Parent(); void ChildCount(); void Child(); void Name(); void Value(); void Description();
        void Role(); void State(); void Help(); void HelpTopic(); void KeyboardShortcut(); void Focus();
        void Selection(); void DefaultAction(); void Select(); void Location(); void Navigate(); void HitTest();
        void DoDefaultAction(); void PutName(); void PutValue();
        void RelationCount(); void Relation(); void Relations(); [PreserveSig] int RoleId(out int role); void ScrollTo();
        void ScrollToPoint(); void GroupPosition(); [PreserveSig] int States(out int states); void ExtendedRole(); void LocalizedExtendedRole();
        void ExtendedStateCount(); void ExtendedStates(); void LocalizedExtendedStates();
        [PreserveSig] int UniqueId(out int id);
        void WindowHandle(); void IndexInParent(); void Locale(); void Attributes();
        [PreserveSig] int Attribute([MarshalAs(UnmanagedType.BStr)] string key,[MarshalAs(UnmanagedType.Struct)] out object? value);
    }

    static IAccessible2_2? Node(Accessible? element) => element is IProvider provider &&
        provider.QueryService(Service,typeof(IAccessible2_2).GUID,out var node)==0 ? node : null;
    static int? Id(Accessible? el) => Node(el) is { } node && node.UniqueId(out var id)==0 ? id:null;
    static int Actions(Accessible el)
    {
        IAction? actions=el as IAction;
        if(actions==null && el is IActionProvider provider)
            _=provider.QueryService(Service,typeof(IAction).GUID,out actions);
        return actions!=null && actions.Count(out var count)>=0 ? count : -1;
    }
    static string Field(IAccessible2_2 node,string key)
    {
        int status=node.Attribute(key,out var data);
        if(status!=0||data==null) return status==1||status==0 ? "absent" : "unsupported";
        return data.ToString()?.ToLowerInvariant() switch
        {
            "true"=>"true","false"=>"false","0"=>"zero","1"=>"one","none"=>"none","block"=>"block",
            "div"=>"div","span"=>"span","svg"=>"svg","a"=>"link","section"=>"section","main"=>"main",
            "img"=>"img","application"=>"application","group"=>"group","grid"=>"grid","generic"=>"generic",
            "inline"=>"inline","inline-block"=>"inline-block","canvas"=>"canvas",
            "presentation"=>"presentation","auto"=>"auto","visible"=>"visible","hidden"=>"hidden",
            "static"=>"static","absolute"=>"absolute","relative"=>"relative","button"=>"button",
            "graphics-document"=>"graphics-document","image"=>"image",_=>"other"
        };
    }
    static Rect Bounds(Accessible item)
    {
        item.accLocation(out int x,out int y,out int w,out int h,0);
        return w>0&&h>0?new Rect(x,y,w,h):Rect.Empty;
    }
    static Accessible? At(Point p)
    {
        var point=new WindowNavigation.Point { X=(int)p.X,Y=(int)p.Y };
        if(AccessibleObjectFromPoint(point,out var element,out var child)!=0 || element==null)return null;
        if(child is 0)return element;
        return child is int n && n>0 ? element.get_accChild(n) as Accessible : null;
    }
    static Accessible? ParentHit(Accessible? parent,Point p)
    {
        if(parent==null)return null;
        var child=parent.accHitTest((int)p.X,(int)p.Y);
        return child switch
        {
            Accessible a=>a,
            0=>parent,
            int n when n>0=>parent.get_accChild(n) as Accessible,
            _=>null
        };
    }
    bool Current => edge.Owns(target.Handle) && GetForegroundWindow()==target.Handle && InputSurface.Available(target.Handle);
    void Guard()
    {
        ct.ThrowIfCancellationRequested();
        if(!Current)throw new InvalidOperationException();
    }
    static AutomationElement[] Visible(AutomationElement root,ControlType role) =>
        root.FindAll(TreeScope.Descendants,new AndCondition(Shown,
            new PropertyCondition(AutomationElement.ControlTypeProperty,role))).Cast<AutomationElement>().ToArray();
    const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    static readonly Regex Verify=new(@"captcha|just a moment|one more step|verifying (your|you)|verify (that )?(you('|’| a)?re|you are|your (identity|browser|connection))|confirm (that )?you are|checking (your|if the site|the browser)|performing security verification|security (check|verification|challenge)|automated requests|bot detection|prove you.re (a )?human|are you (a )?(robot|human)|prove you are|human verification|robot check|unusual traffic|人机验证|人机识别|浏览器验证|机器人验证|验证您|验证你|确认您是|确认你是|请稍候.*安全|需要验证|安全检查|安全验证|安全校验|真人验证|验证码|验证浏览器|请完成验证|正在检查.*连接",Options);
    static readonly Regex Denied=new(@"access denied|not allowed to access|permission denied|you have been blocked|temporarily blocked|request blocked|too many requests|403 forbidden|error 10(15|20)|访问受限|访问已被拒绝|拒绝访问|禁止访问|请求过于频繁|无法访问此地区|无法访问此地區",Options);
    static readonly Regex Error=new(@"ERR_[A-Z_]+|DNS_PROBE|INET_E_|can't reach this page|cannot reach this page|t be reached|your connection is(n't| not) private|problem loading this page|not secure connection|certificate error|无法访问此页面|无法访问此网站|无法连接该网页|连接不是专用连接|连接不安全|无法打开此页面|证书错误|无法连接到服务器",Options);
    static readonly Regex Missing=new(@"bad gateway|service unavailable|gateway time-out|gateway timeout|page not found|404 not found|server error|找不到页面|找不到该页面|网页不存在|服务器错误",Options);
    static readonly Regex Subject=new(@"五子棋|gomoku|five in a row|five-in-a-row",Options);
    static readonly Regex Board=new(@"棋盘|回合|黑方|白方|黑棋|白棋|棋手|玩家|落子|悔棋|人机|对战|棋子|新游戏|游戏状态|对弈|开始游戏|在线玩|游戏模式|先手|后手|new game|undo|resign|black to|white to|game board|player|play ai|turn to|black stones|white stones|game mode|play online",Options);

    static string? Special(string text) =>
        Verify.IsMatch(text) ? "verification" : Denied.IsMatch(text) ? "restriction" :
        Error.IsMatch(text) ? "browser_error" : Missing.IsMatch(text) ? "server_error" : null;

    static bool Same(AutomationElement? a,AutomationElement? b)=>a!=null&&b!=null&&Automation.Compare(a,b);
    static bool Top(AutomationElement root,AutomationElement e)
    {
        for(int i=0;i<32;i++)
        {
            e=Walker.GetParent(e);
            if(e==null || e.Current.ControlType==ControlType.Document)return false;
            if(Same(root,e))return true;
        }
        return false;
    }
    static string Kind(AutomationElement? item)
    {
        if(item==null)return "none";
        var type=item.Current.ControlType;
        if(type==ControlType.Image)return "image";
        if(type==ControlType.Button)return "button";
        if(type==ControlType.Group)return "group";
        if(type==ControlType.Pane)return "pane";
        if(type==ControlType.Custom)return "custom";
        if(type==ControlType.Document)return "document";
        if(type==ControlType.Hyperlink)return "link";
        if(type==ControlType.Text)return "text";
        if(type==ControlType.DataGrid)return "grid";
        return "other";
    }
    static bool Square(Rect r,Rect viewport) => !r.IsEmpty && r.Width>=185 && r.Height>=185 &&
        r.Width<=viewport.Width && Math.Abs(r.Width-r.Height)<Math.Max(32,r.Width*.18) &&
        Rect.Intersect(r,viewport) is {Width:>=180,Height:>=180};
    static string Short(string name)=>name.Length>480?name[..480]:name;
    static string Geometry(Rect r,Rect viewport) =>
        $"left={r.Left-viewport.Left:F0} top={r.Top-viewport.Top:F0} width={r.Width:F0} height={r.Height:F0} full={viewport.Contains(r)}";

    sealed record Evidence(string Classification,bool Exact,int Signals,int Boxes,int Images,
        int Buttons,AutomationElement? Document,Rect? Largest);
    Evidence Observe()
    {
        Guard();
        Evidence End(string kind,bool exact=false)=>new(kind,exact,0,0,0,0,null,null);
        var root=AutomationElement.FromHandle(target.Handle);
        if(Special(Short(root.Current.Name)) is { } titleGate)return End(titleGate);
        var docs=Visible(root,ControlType.Document).Where(e=>!e.Current.IsPassword &&
            e.Current.ProcessId==target.Pid && e.Current.BoundingRectangle is {Width:>=200,Height:>=160} &&
            Top(root,e)).ToArray();
        if(docs.Length!=1)return End("pending");
        var doc=docs[0];
        var url=doc.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
        bool exact=url==(site==1?First:Second);
        var title=Short(doc.Current.Name);
        if(Special(title) is { } docGate)return End(docGate,exact);
        if(url!=null && (url.StartsWith("edge-error:") || url.StartsWith("chrome-error:") ||
            url.StartsWith("edge://network-error") || url.StartsWith("ms-appx-web:")))return End("browser_error");
        var all=doc.FindAll(TreeScope.Descendants,Shown).Cast<AutomationElement>().Take(460).ToArray();
        bool subject=Subject.IsMatch(title);
        int signals=0,boxes=0,images=0,buttons=0;
        var viewport=doc.Current.BoundingRectangle;
        Rect? largest=null;
        foreach(var item in all)
        {
            ct.ThrowIfCancellationRequested();
            var c=item.Current;
            if(c.IsPassword || c.ProcessId!=target.Pid)continue;
            if(c.ControlType==ControlType.Text || c.ControlType==ControlType.Button ||
               c.ControlType==ControlType.Document || c.ControlType==ControlType.CheckBox ||
               c.ControlType==ControlType.Image || c.ControlType==ControlType.Hyperlink)
            {
                string name=Short(c.Name);
                if(Special(name) is { } gate)return End(gate,exact);
                subject|=Subject.IsMatch(name);
                if(Board.IsMatch(name))signals++;
            }
            if(c.ControlType==ControlType.Button)buttons++;
            if(!Square(c.BoundingRectangle,viewport))continue;
            boxes++;
            if(c.ControlType==ControlType.Image)images++;
            if(largest==null||c.BoundingRectangle.Width>largest.Value.Width)largest=c.BoundingRectangle;
        }
        Guard();
        if(doc.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string!=url)return End("pending");
        if(!Uri.TryCreate(url,UriKind.Absolute,out var page) || page.Scheme!="https")return End("pending");
        bool domain=site==1?page.Host is "gomoku.com" or "www.gomoku.com":page.Host=="wuziqi.xuecan.net";
        if(!domain)return End("moved");
        string kind=subject && signals>=2 && boxes>0 ? "game_surface" :
            subject && signals>=2 ? "game_controls" : subject ? "game_title" : all.Length>0?"unclassified":"pending";
        return new(kind,exact,signals,boxes,images,buttons,doc,largest);
    }
    static void DescribeNative(int depth,Accessible native,Rect viewport)
    {
        if(Node(native) is not { } node)return;
        var bounds=Bounds(native);
        var tag=Try(()=>Field(node,"tag"),"unavailable");
        var display=Try(()=>Field(node,"display"),"unavailable");
        var pointer=Try(()=>Field(node,"pointer-events"),"unavailable");
        var role=Try(()=>node.RoleId(out int n)==0?n:-1,-1);
        var action=Try(()=>!string.IsNullOrWhiteSpace(native.get_accDefaultAction(0)),false);
        var count=Try(()=>Actions(native),-1);
        int children=Try(()=>native.accChildCount,-1);
        int overlap=0;
        if(children is >0 and <=48)
        {
            for(int i=1;i<=children;i++)
                if(Try(()=>native.get_accChild(i) as Accessible,null) is { } child &&
                    Square(Try(()=>Bounds(child),Rect.Empty),viewport))overlap++;
        }
        Log($"site=2 depth={depth} tag={tag} role={role} display={display} pointer={pointer} "+
            $"default={action} actions={count} children={children} large_children={overlap} {Geometry(bounds,viewport)}");
    }
    void AnalyzeSurface(Evidence e)
    {
        Guard();
        if(site!=2 || e.Document is not { } doc || !e.Exact)return;
        var viewport=doc.Current.BoundingRectangle;
        var scope=ControlScope.Read(target);
        var probe=e.Largest ?? viewport;
        var p=new Point(probe.Left+probe.Width/2,probe.Top+probe.Height/2);
        if(!viewport.Contains(p))return;
        var ui=AutomationElement.FromPoint(p);
        var ms=At(p);
        if(ui==null || ui.Current.IsPassword || ui.Current.ProcessId!=target.Pid)return;
        var actual=ms==null?Rect.Empty:Bounds(ms);
        var box=Square(actual,viewport)?actual:ui.Current.BoundingRectangle;
        var range=Rect.Intersect(box,viewport);
        bool clickable=Try(()=>ui.TryGetClickablePoint(out _),false);
        Log($"site=2 center={Kind(ui)} focusable={ui.Current.IsKeyboardFocusable} enabled={ui.Current.IsEnabled} "+
            $"point={clickable} invoke={Try(()=>ui.TryGetCurrentPattern(InvokePattern.Pattern,out _),false)} "+
            $"native={ms!=null} {Geometry(box,viewport)}");
        for(var (layer,depth)=(ms,0);layer!=null && depth<5;depth++)
        {
            if(depth!=0 && !Square(Bounds(layer),viewport))break;
            DescribeNative(depth,layer,viewport);
            layer=layer.accParent as Accessible;
        }
        if(range.IsEmpty || range.Width<64 || range.Height<64)return;
        var points=new Point[]{p,new(range.Left+16,range.Top+16),new(range.Right-16,range.Top+16),
            new(range.Left+16,range.Bottom-16),new(range.Right-16,range.Bottom-16)};
        int same=0,native=0,owner=0,product=0,parent=0,inside=0;
        var id=Try(()=>Id(ms),null);
        var ancestor=Try(()=>ms?.accParent as Accessible,null);
        foreach(var point in points)
        {
            Guard();
            if(!viewport.Contains(point))continue;
            var hwnd=WindowFromPoint(new(){X=(int)point.X,Y=(int)point.Y});
            if(hwnd==0 || GetAncestor(hwnd,2)!=target.Handle || GetWindowThreadProcessId(hwnd,out var pid)==0 ||
                pid!=target.Pid)continue;
            owner++;
            if(Same(ui,AutomationElement.FromPoint(point)))same++;
            if(id.HasValue && id==Try(()=>Id(At(point)),null))native++;
            if(id.HasValue && id==Try(()=>Id(ParentHit(ancestor,point)),null))parent++;
            if(Try(()=>BrowserCanvas.At(scope,point,ct)!=null,false))product++;
            if(Square(box,viewport)&&box.Contains(point))inside++;
        }
        Log($"site=2 tested={points.Length} owner={owner} same_uia={same} same_ia2={native} parent_hit={parent} "+
            $"inside={inside} canvas_ok={product} visible_height={range.Height:F0}");
    }
    async Task<int> Measure()
    {
        Guard();
        var start=LastInputTick();
        var scope=ControlScope.Read(target);
        ChromiumAccessibility.Prepare(target,scope,ct);
        int good=0;
        Evidence? latest=null;
        for(int i=0;i<8;i++)
        {
            Guard();
            if(start!=LastInputTick())return 1;
            try
            {
                var seen=Observe();
                latest=seen;
                if(seen.Classification is "verification" or "restriction" or "browser_error" or "server_error" or "moved")
                {
                    Log($"site={site} category={seen.Classification} sampling_stopped=True no_input={start==LastInputTick()}");
                    return 0;
                }
                if(seen.Classification is "game_surface" or "game_controls")
                {
                    good++;
                    if(good>=3)break;
                }
                else good=0;
            }
            catch(Exception ex) when(ReadError(ex)){good=0;latest=null;}
            await Task.Delay(i<2?650:1300,ct);
        }
        if(latest==null) {Log($"site={site} category=unavailable");return 1;}
        Log($"site={site} category={latest.Classification} exact={latest.Exact} signals={latest.Signals} "+
            $"squares={latest.Boxes} square_images={latest.Images} buttons={latest.Buttons} stable={good}");
        if(latest.Document is { } doc)
        {
            var area=doc.Current.BoundingRectangle;
            Log($"site={site} viewport={area.Width:F0}x{area.Height:F0}");
            if(latest.Largest is { } largest)Log($"site={site} largest=True {Geometry(largest,area)}");
        }
        if(site==2 && good>0 && latest.Exact)
        {
            try{AnalyzeSurface(latest);}catch(Exception ex) when(ReadError(ex)){Log("site=2 detail=unavailable");}
        }
        Log($"site={site} complete=True no_input={start==LastInputTick()}");
        return 0;
    }
    internal static async Task<int> Run()
    {
        if(!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/test/browser-task")return 2;
        int observed=0;
        for(int site=1;site<=2;site++)
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(65));
            try
            {
                await using var edge=new IsolatedEdge(publicBoard:site==1?First:Second);
                var browser=await BrowserResultFixture.Launch(edge,stop.Token);
                if(await new BrowserSearchTests(edge,browser,stop.Token,site).Measure()==0)observed++;
            }
            catch(Exception){Log($"site={site} category=unavailable");}
        }
        return observed==2?0:1;
    }
}
