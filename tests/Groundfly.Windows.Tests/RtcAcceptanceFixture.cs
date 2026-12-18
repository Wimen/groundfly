using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    const string Label="会议主题", Expected="项目复盘";
    static Process StartFixture(string? silent,bool readOnly)
    {
        var launch=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Groundfly.Windows.Tests.exe"))
        {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            CreateNoWindow=true, ArgumentList={"--rtc-window-live","--fixture"}
        };
        launch.Environment.Clear();
        foreach(var name in Allowed)
            if(Env(name) is { } value) launch.Environment[name]=value;
        launch.Environment["GROUNDFLY_RTC_CHILD"]="1";
        if(readOnly) launch.Environment["GROUNDFLY_RTC_READ_ONLY"]="1";
        if(silent!=null) launch.Environment["GROUNDFLY_RTC_SILENT"]=silent;
        return Process.Start(launch) ?? throw new InvalidOperationException();
    }

    internal static int Fixture()
    {
        if(Env("GROUNDFLY_RTC_CHILD")!="1" || Env("DASHSCOPE_API_KEY")!=null || Env("DASHSCOPE_BASE_URL")!=null ||
            !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
        var app=new Application();
        bool readOnly=Env("GROUNDFLY_RTC_READ_ONLY")=="1";
        var field=new TextBox { IsReadOnly=readOnly, FontSize=27, Padding=new Thickness(9), Height=62, MaxLength=16, CaretBrush=Brushes.Transparent };
        AutomationProperties.SetName(field,Label);
        int writes=0,clicks=0;
        field.TextChanged+=(_,_)=>writes++;
        var panel=new StackPanel { Margin=new Thickness(32,22,32,18) };
        panel.Children.Add(new TextBlock { Text=Label,FontSize=22,Margin=new Thickness(0,0,0,9) });
        panel.Children.Add(field);
        string? mode=Env("GROUNDFLY_RTC_SILENT");
        string? expected=mode==null ? Expected : null;
        var badge=new Button { Height=76,Width=390,FontSize=34,Margin=new Thickness(0,24,0,0),
            Background=Brushes.RoyalBlue,Foreground=Brushes.White,FontWeight=FontWeights.SemiBold };
        badge.Click+=(_,_)=>clicks++;
        var picture=new Image { Height=76,Width=390,Margin=badge.Margin };
        void Paint(string label)
        {
            if(mode=="control") { badge.Content=label; return; }
            var drawing=new DrawingGroup();
            using(var pen=drawing.Open())
            {
                pen.DrawRectangle(Brushes.RoyalBlue,null,new Rect(0,0,390,76));
                var text=new FormattedText(label,System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),36,Brushes.White,1);
                pen.DrawText(text,new Point(195-text.Width/2,38-text.Height/2));
            }
            picture.Source=new DrawingImage(drawing);
        }
        if(mode!=null)
        {
            Require(mode is "control" or "video");
            panel.Children.Add(mode=="control" ? badge : picture);
            Paint("等待编号");
        }
        var page=new StackPanel();
        page.Children.Add(new Border { Height=62,Background=new SolidColorBrush(Color.FromRgb(24,53,93)),
            Child=new TextBlock { Text="Meeting notes",FontSize=25,Foreground=Brushes.White,Margin=new Thickness(32,12,0,0) } });
        page.Children.Add(panel);
        var window=new Window { Title="Groundfly test document", Width=580, Height=438, Left=24, Top=154,
            ResizeMode=ResizeMode.NoResize, ShowActivated=false, Background=Brushes.White, Content=page };
        void Add(string name,Brush fill)
        {
            var button=new Button { Content=new Border { Height=66,Background=fill,
                Child=new TextBlock { Text=name, FontSize=32, FontWeight=FontWeights.SemiBold, Foreground=Brushes.White,
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center } },
                Padding=new Thickness(0), BorderThickness=new Thickness(0), HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Margin=new Thickness(0,16,0,0) };
            AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>clicks++;
            panel.Children.Add(button);
        }
        window.Loaded+=async (_,_) =>
        {
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Console.WriteLine(new WindowInteropHelper(window).Handle);
                bool revealed=false;
                while(await Task.Run(Console.ReadLine) is { } command)
                {
                    if(command=="publish")
                    {
                        Require(mode!=null && expected==null && field.Text=="" && writes==0 && clicks==0);
                        expected=RandomNumberGenerator.GetInt32(100000,1000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        Paint("编号 "+expected);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Console.WriteLine(expected);
                        continue;
                    }
                    if(command=="status")
                    {
                        Console.WriteLine(writes==1 && field.Text==expected && clicks==0 ? "once" :
                            writes==0 && field.Text=="" && clicks==0 ? "empty" : "other");
                        continue;
                    }
                    if(readOnly) Require(field.IsReadOnly && writes==0 && field.Text=="" && clicks==0);
                    else Require(writes==1 && field.Text==expected && clicks==0);
                    if(command=="check") { Console.WriteLine("ok"); continue; }
                    Require(mode==null && command=="reveal" && !revealed);
                    revealed=true;
                    // This challenge does not exist when Qwen makes its edit.
                    int blue=RandomNumberGenerator.GetInt32(1100,9900);
                    int gray;
                    do { gray=RandomNumberGenerator.GetInt32(1100,9900); } while(gray==blue);
                    var order=RandomNumberGenerator.GetInt32(2)==1 ? new[]{blue,gray} : [gray,blue];
                    foreach(int code in order)
                        Add("NOTE "+code,new SolidColorBrush(code==blue?Color.FromRgb(19,92,240):Color.FromRgb(91,102,117)));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Console.WriteLine($"{blue} {gray}");
                }
                if(readOnly) Require(field.IsReadOnly && writes==0 && field.Text=="" && clicks==0);
                app.Shutdown(0);
            }
            catch(Exception) { app.Shutdown(1); }
        };
        return app.Run(window);
    }

    sealed partial class Document(Process child,DesktopTarget target,ControlScope scope,nint bar)
    {
        sealed record Element(int[] Id,Rect Bounds);
        Element? editor,blue,gray;
        string expectedText=Expected;
        internal async Task<string> Publish(CancellationToken ct)
        {
            Require(Current() && Volatile.Read(ref scopedTask)==1 && expectedText==Expected);
            await child.StandardInput.WriteLineAsync("publish");
            expectedText=await child.StandardOutput.ReadLineAsync(ct) ?? "";
            Require(expectedText.Length==6 && expectedText.All(char.IsAsciiDigit));
            return expectedText;
        }
        string? blueName;
        int writing;
        internal bool SawProviderFocus;
        internal void BeginWrite()=>Volatile.Write(ref writing,1);
        internal void EndWrite()=>Volatile.Write(ref writing,0);
        int scopedTask;
        internal void StartTask()
        {
            Require(Current() && !target.Desktop && !target.Background && ControlScope.Read(target)==scope);
            Volatile.Write(ref scopedTask,1);
        }
        internal void EndTask()
        {
            Require(Current() && Native.GetForegroundWindow()==bar && !target.Desktop && !target.Background &&
                ControlScope.Read(target)==scope && Interlocked.Exchange(ref scopedTask,0)==1);
        }
        internal byte[] TaskImage(CollaborationView view)
        {
            Require(Volatile.Read(ref scopedTask)==1 && Current() && view.Target==target && view.Layout==null &&
                Native.GetForegroundWindow()==target.Handle && view.Frame?.Matches(scope)==true);
            return view.Frame!.Jpeg;
        }
        bool SameClient()=>!child.HasExited && target.Pid==child.Id && target.Visible && target.Frame==scope.Frame;

        // UIA SetValue can put the owned document in front while the
        // provider is replying. Mirror the window-only submission grant in
        // DesktopVoice. No other HWND or screen is eligible, even briefly.
        internal bool Current()
        {
            if(!SameClient() || !Native.IsWindowVisible(bar)) return false;
            nint owner=Native.GetForegroundWindow();
            if(owner==bar) return true;
            if(owner!=target.Handle) return false;
            // RunCollaborationAsync intentionally activates the single authorized
            // child for its lifetime. Never grant the rest of its desktop.
            if(Volatile.Read(ref scopedTask)==1) return true;
            if(Volatile.Read(ref writing)==0) return false;
            Volatile.Write(ref SawProviderFocus,true);
            return true;
        }

        // After any uncertain dispatch, inspect the isolated process once.
        // This diagnostic cannot turn an unknown receipt into a pass.
        internal async Task Diagnose(Action<string> log)
        {
            try
            {
                using var time=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if(!SameClient() || ControlScope.Read(target)!=scope) { log("audit=client-lost"); return; }
                await child.StandardInput.WriteLineAsync("status");
                var code=await child.StandardOutput.ReadLineAsync(time.Token);
                log("audit_child="+(code is "once" or "empty" or "other" ? code : "unexpected"));
                var state=await Task.Run(()=>
                {
                    var root=AutomationElement.FromHandle(target.Handle);
                    Require(root.Current.ProcessId==child.Id && SameClient());
                    var item=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
                    Require(item.Current.ProcessId==child.Id && item.GetRuntimeId().SequenceEqual(editor!.Id));
                    var current=((ValuePattern)item.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                    return current==expectedText ? "exact" : current=="" ? "empty" : "other";
                },time.Token).WaitAsync(time.Token);
                log("audit_uia="+state);
            }
            catch(Exception) { log("audit=unavailable"); }
        }

        Element Find(ControlType type,string name,string? text=null)
        {
            Require(Current() && ControlScope.Read(target)==scope);
            var root=AutomationElement.FromHandle(target.Handle);
            Require(root.Current.ProcessId==child.Id);
            var found=root.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,type),
                new PropertyCondition(AutomationElement.NameProperty,name)));
            Require(found.Count==1);
            var item=found[0];
            var info=item.Current;
            Require(info.ProcessId==child.Id && info.IsEnabled && !info.IsOffscreen && !info.IsPassword &&
                scope.Client.Contains(info.BoundingRectangle) && !info.BoundingRectangle.IsEmpty);
            if(text!=null) Require(((ValuePattern)item.GetCurrentPattern(ValuePattern.Pattern)).Current.Value==text);
            return new(item.GetRuntimeId(),info.BoundingRectangle);
        }

        // PrintWindow(PW_CLIENTONLY) on our child's HWND. Never copy screen
        // coordinates, the bar, another process, or an arbitrary active HWND.
        internal Task<QwenPixels> Capture(CancellationToken ct) => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            Require(Current() && ControlScope.Read(target)==scope);
            var image=WindowFrame.ReadPixels(target,(data,width,height)=>
                WindowFrame.Video(BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,data,width*4)));
            Require(Current() && ControlScope.Read(target)==scope && image.Valid);
            Color At(double x,double y)
            {
                int pos=((int)(y*image.Height)*image.Width+(int)(x*image.Width))*4;
                var b=image.Bgrx.Span;
                return Color.FromRgb(b[pos+2],b[pos+1],b[pos]);
            }
            var header=At(.025,.055);
            Require(header.R<65 && header.B>header.R+35 && header.B<150);
            bool IsBlue(Rect bounds)
            {
                var pixel=At((bounds.Left+bounds.Width*.12-scope.Client.Left)/scope.Client.Width,
                    (bounds.Top+bounds.Height*.5-scope.Client.Top)/scope.Client.Height);
                return pixel.B>170 && pixel.B>pixel.R+85 && pixel.B>pixel.G+60;
            }
            if(Volatile.Read(ref blue) is { } expected)
                Require(IsBlue(expected.Bounds) && !IsBlue(gray!.Bounds));
            return image;
        },ct);

        internal async Task ValidateBlank(CancellationToken ct)
        {
            editor=await Task.Run(()=>Find(ControlType.Edit,Label,""),ct).WaitAsync(ct);
            Require(editor.Id.Length>0);
            await Capture(ct).WaitAsync(ct);
        }
        internal async Task VerifyWrite(CancellationToken ct)
        {
            var observed=await Task.Run(()=>Find(ControlType.Edit,Label,expectedText),ct).WaitAsync(ct);
            Require(observed.Id.SequenceEqual(editor!.Id) && observed.Bounds==editor.Bounds);
            await child.StandardInput.WriteLineAsync("check");
            Require(await child.StandardOutput.ReadLineAsync(ct)=="ok");
        }
        internal async Task Reveal(CancellationToken ct)
        {
            await child.StandardInput.WriteLineAsync("reveal");
            var numbers=(await child.StandardOutput.ReadLineAsync(ct) ?? "").Split(' ');
            Require(numbers.Length==2 && numbers[0]!=numbers[1] &&
                numbers.All(n=>n.Length==4 && n.All(char.IsAsciiDigit)));
            blueName="NOTE "+numbers[0];
            var expected=await Task.Run(()=>Find(ControlType.Button,blueName),ct).WaitAsync(ct);
            gray=await Task.Run(()=>Find(ControlType.Button,"NOTE "+numbers[1]),ct).WaitAsync(ct);
            Require(expected.Id.Length>0 && !expected.Id.SequenceEqual(gray.Id) && !expected.Bounds.IntersectsWith(gray.Bounds));
            Volatile.Write(ref blue,expected);
        }

        internal bool Matches(DesktopMatch match,bool guide)
        {
            var expected=guide?blue:editor;
            return expected!=null && Current() && match.Frame==scope.Frame &&
                match.Id.SequenceEqual(expected.Id) && expected.Bounds.Contains(
                    new Point(match.Bounds.Left+match.Bounds.Width/2,match.Bounds.Top+match.Bounds.Height/2)) &&
                (guide ? match.ReadOnly && match.Command.Value==blueName && match.Command.Shape==MarkerShape.Circle :
                    match.Method==Mechanism.Fill && match.Command.Value==expectedText && match.Scope==scope);
        }
        internal bool CorrectLabel(string value) => blueName!=null && value==blueName;
    }
}
