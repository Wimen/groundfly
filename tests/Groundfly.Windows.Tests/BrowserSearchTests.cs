using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Groundfly.Windows;
using static Groundfly.Windows.Native;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Accessible=Accessibility.IAccessible;

// Temporary hosted diagnostic. A single approved public page, no debugger,
// no pointer movement, UIA Invoke, input, game participation or mutations.
// Only aligned image accessibility nodes and their immediate parents are
// examined. No host, URL, label, page text, DOM or full attribute dump.
internal sealed class BrowserSearchTests(IsolatedEdge edge,DesktopTarget target,CancellationToken ct)
{
    internal const string Ply="https://gomoku.plyyard.com/zh/board/";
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
            "inline"=>"inline","inline-block"=>"inline-block","canvas"=>"canvas","img"=>"img",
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
    AutomationElement? Document()
    {
        Guard();
        var root=AutomationElement.FromHandle(target.Handle);
        var docs=Visible(root,ControlType.Document).Where(e=>e.Current.ProcessId==target.Pid &&
            !e.Current.IsPassword && e.Current.IsEnabled &&
            e.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string url && url==Ply).ToArray();
        if(docs.Length!=1)return null;
        var probe=docs[0];
        for(int i=0;i<32;i++)
        {
            probe=Walker.GetParent(probe);
            if(probe==null||probe.Current.ControlType==ControlType.Document)return null;
            if(Automation.Compare(root,probe))return docs[0];
        }
        return null;
    }
    static bool Same(AutomationElement first,AutomationElement? second) =>
        second!=null && Automation.Compare(first,second);
    static bool Pattern(AutomationElement item,AutomationPattern pattern) => item.TryGetCurrentPattern(pattern,out _);
    static void UiaInfo(string prefix,AutomationElement item)
    {
        var c=item.Current;
        bool clickable=item.TryGetClickablePoint(out var pt);
        // UIA_AriaRolePropertyId and UIA_AriaPropertiesPropertyId are
        // optional in the managed Windows automation client.
        var roleKey=Try(()=>AutomationProperty.LookupById(30101),null);
        var propertiesKey=Try(()=>AutomationProperty.LookupById(30102),null);
        string role=(roleKey==null?null:Try(()=>item.GetCurrentPropertyValue(roleKey,true) as string,null)) switch
            {"img"=>"img","image"=>"image","presentation"=>"presentation","button"=>"button","none"=>"none","" or null=>"absent",_=>"other"};
        string aria=(propertiesKey==null?null:Try(()=>item.GetCurrentPropertyValue(propertiesKey,true) as string,null)) ?? "";
        bool Has(string s)=>aria.Split(';').Any(p=>p.Trim().StartsWith(s+"=",StringComparison.OrdinalIgnoreCase));
        Log($"{prefix} image={c.ControlType==ControlType.Image} role={role} focusable={c.IsKeyboardFocusable} focus={c.HasKeyboardFocus} "+
            $"enabled={c.IsEnabled} control={c.IsControlElement} content={c.IsContentElement} supplied_point={clickable} "+
            $"point_self={clickable && Same(item,AutomationElement.FromPoint(pt))}");
        Log($"{prefix} invoke={Pattern(item,InvokePattern.Pattern)} toggle={Pattern(item,TogglePattern.Pattern)} "+
            $"selection={Pattern(item,SelectionItemPattern.Pattern)} value={Pattern(item,ValuePattern.Pattern)} "+
            $"uia_aria={propertiesKey!=null} uia_role={roleKey!=null} has_aria_hidden={Has("hidden")||Has("aria-hidden")} has_pointer={Has("pointer-events")} has_opacity={Has("opacity")}");
    }
    static void NativeInfo(string prefix,Accessible el)
    {
        if(Node(el) is not { } node) {Log($"{prefix} has_ia2=False");return;}
        string Read(string key)=>Try(()=>Field(node,key),"failed");
        int bits=Try(()=>Convert.ToInt32(el.get_accState(0)),-1);
        bool action=Try(()=>!string.IsNullOrWhiteSpace(el.get_accDefaultAction(0)),false);
        int count=Try(()=>Actions(el),-1);
        int role=Try(()=>node.RoleId(out int value)==0?value:-1,-1);
        int state=Try(()=>node.States(out int value)==0?value:-1,-1);
        Log($"{prefix} tag={Read("tag")} display={Read("display")} xml_role={Read("xml-roles")} pointer={Read("pointer-events")} "+
            $"opacity={Read("opacity")} visibility={Read("visibility")} position={Read("position")} z_index={Read("z-index")}");
        Log($"{prefix} hidden={Read("hidden")} aria_hidden={Read("aria-hidden")} clickable={Read("clickable")} "+
            $"focusable={Read("focusable")} has_actions={Read("has-actions")} msaa_default={action} action_count={count} "+
            $"role={role} ia2_states={state} msaa_states={bits} msaa_focusable={bits>=0 && (bits&0x100000)!=0} "+
            $"msaa_invisible={bits>=0 && (bits&0x8000)!=0}");
    }
    static Point[] Points(Rect r)
    {
        double inset=16,x=r.Left+r.Width/2,y=r.Top+r.Height/2;
        return [new(x,y),new(r.Left+inset,r.Top+inset),new(r.Right-inset,r.Top+inset),
            new(r.Left+inset,r.Bottom-inset),new(r.Right-inset,r.Bottom-inset)];
    }
    bool Sample(int sample)
    {
        Guard();
        if(Document() is not { } doc)return false;
        var scope=ControlScope.Read(target);
        var images=Visible(doc,ControlType.Image).Where(e=>!e.Current.IsPassword && e.Current.ProcessId==scope.Pid &&
            e.Current.BoundingRectangle is {Width:>=210,Height:>=210} r && Math.Abs(r.Width-r.Height)<4 &&
            doc.Current.BoundingRectangle.Contains(r)).ToArray();
        if(images.Length!=2 || images[0].Current.BoundingRectangle!=images[1].Current.BoundingRectangle)
        { Log($"pass={sample} aligned=False image_count={images.Length}");return false; }
        var r=images[0].Current.BoundingRectangle;
        var points=Points(r);
        var parent=Walker.GetParent(images[0]);
        bool sameParent=parent!=null && Same(parent,Walker.GetParent(images[1]));
        var center=At(points[0]);
        var msaaParent=center?.accParent as Accessible;
        int count=Try(()=>msaaParent?.accChildCount??-1,-1);
        var native=new List<Accessible>();
        if(msaaParent!=null && count is >0 and <=48)
            for(int i=1;i<=count;i++)
            {
                if(Try(()=>msaaParent.get_accChild(i) as Accessible,null) is { } peer &&
                    Try(()=>Bounds(peer),Rect.Empty)==r)native.Add(peer);
            }
        if(native.Count==0 && center!=null && Bounds(center)==r)native.Add(center);
        Log($"pass={sample} aligned=True same_uia_parent={sameParent} width={r.Width} height={r.Height} "+
            $"system_hit={center!=null} parent_children={count} aligned_native={native.Count}");
        if(sample==1 || sample==3)
        {
            for(int i=0;i<images.Length;i++)
            {
                try{UiaInfo($"u{sample}.{i}",images[i]);}
                catch(Exception e) when(ReadError(e)) {Log($"u{sample}.{i} unavailable=True");}
            }
            for(int i=0;i<native.Count;i++)
            {
                try{NativeInfo($"n{sample}.{i}",native[i]);}
                catch(Exception e) when(ReadError(e)) {Log($"n{sample}.{i} unavailable=True");}
            }
        }
        var ids=native.Select(e=>Try(()=>Id(e),null)).ToArray();
        var direct=new int[native.Count];
        var delegated=new int[native.Count];
        var uia=new int[images.Length];
        int rootHits=0,tags=0,eligible=0;
        foreach(var p in points)
        {
            Guard();
            var hwnd=WindowFromPoint(new(){X=(int)p.X,Y=(int)p.Y});
            if(hwnd!=0 && GetAncestor(hwnd,2)==target.Handle && GetWindowThreadProcessId(hwnd,out int pid)!=0 && pid==target.Pid)rootHits++;
            var a=Try(()=>Id(At(p)),null);
            var b=Try(()=>Id(ParentHit(msaaParent,p)),null);
            var hit=AutomationElement.FromPoint(p);
            for(int i=0;i<images.Length;i++)if(Same(images[i],hit))uia[i]++;
            for(int i=0;i<ids.Length;i++)
            {
                if(a.HasValue && a==ids[i])direct[i]++;
                if(b.HasValue && b==ids[i])delegated[i]++;
            }
            if(Try(()=>CanvasNode.At(p,r),false))tags++;
            if(Try(()=>BrowserCanvas.At(scope,p,ct)!=null,false))eligible++;
        }
        Log($"hits={sample} total={points.Length} owner={rootHits} uia={string.Join(',',uia)} "+
            $"unique_ia2_ids={ids.Where(i=>i.HasValue).Distinct().Count()} msaa={string.Join(',',direct)} "+
            $"parent_hit={string.Join(',',delegated)} tag_canvas={tags} product_ready={eligible}");
        return Current && Document() is { } end && Same(doc,end);
    }
    async Task<int> Measure()
    {
        Guard();
        ChromiumAccessibility.Prepare(target,ControlScope.Read(target),ct);
        for(int n=0;n<20 && Try(()=>Document(),null)==null;n++)await Task.Delay(250,ct);
        await Task.Delay(2100,ct);
        var tick=LastInputTick();
        int clean=0;
        for (int sample=1;sample<=4;sample++)
        {
            if(!Current || tick!=LastInputTick())return 1;
            try{if(Sample(sample))clean++;}
            catch(Exception e) when(ReadError(e)){Log($"pass={sample} unavailable=True");}
            if(sample!=4)await Task.Delay(750,ct);
        }
        Log($"complete={clean} foreground={Current} input_unchanged={tick==LastInputTick()}");
        return clean>0?0:1;
    }
    internal static async Task<int> Run()
    {
        if(!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/test/browser-task")return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        try
        {
            await using var edge=new IsolatedEdge(publicBoard:Ply);
            var browser=await BrowserResultFixture.Launch(edge,stop.Token);
            return await new BrowserSearchTests(edge,browser,stop.Token).Measure();
        }
        catch(Exception){Log("unavailable=True");return 1;}
    }
}
