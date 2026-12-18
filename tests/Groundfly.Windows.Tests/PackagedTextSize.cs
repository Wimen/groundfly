using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    // A separate test host receives typed instructions. The physical
    // Escape, Apply and Restore gestures still exercise real Windows Settings.
    internal static async Task<int> FixtureTextSize()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || Env("GITHUB_ACTIONS") != "true" ||
            Env("GITHUB_REPOSITORY") != "Wimen/groundfly" || !string.IsNullOrEmpty(Env("GROUNDFLY_PROVIDER")) ||
            !File.Exists(TypedFixture) || MeetingFilm.Requested) return 2;
        var initial = SystemTextSize.SavedPercent();
        if ((initial ?? 100) != 100)
            throw new InvalidOperationException("Expected the default Windows text size");
        SystemTextSizeTests.FocusTransfer();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(115));
        var ct = limit.Token;
        SystemTextSize.State? original = null;
        string stage = "startup";
        using var home = Start(TypedFixture, [], out var dock);

        // Starting Settings cold and reflowing the desktop both take longer
        // than a normal dock transition. Never repeat a pending click.
        async Task<AutomationElement> WaitFor(string id, string? title = null)
        {
            var clock = Stopwatch.StartNew();
            string? previous = null;
            while (!home.HasExited && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var item = Find(home.Id, id);
                    if (item != null && item.Current.IsEnabled && (title == null || item.Current.Name == title)) return item;
                    if (id == "TaskTitle")
                    {
                        // Read only the synthetic host's own strip. Distinguish
                        // a missed gesture from an explicitly refused change.
                        var state = item?.Current.Name switch
                        {
                            null => "no-strip",
                            "Windows 文字大小" => "preview",
                            "已停止调整" or "请核对设置" or "设置已变化" or "还原已停止" => "refused",
                            _ => "pending"
                        };
                        if (state != previous)
                        {
                            var reason = state == "refused" ? " " + item?.Current.ItemStatus : "";
                            Console.WriteLine($"TEXT FIXTURE / {stage}, {clock.ElapsedMilliseconds} ms: {state}{reason}, " +
                                $"settings foreground={SystemTextSize.ForegroundSettings()!=null}, " +
                                $"persisted={SystemTextSize.SavedPercent()?.ToString() ?? "absent"}");
                            previous = state;
                        }
                        if (state == "refused")
                            throw new InvalidOperationException("The fixture refused or could not verify the change");
                    }
                }
                catch (ElementNotAvailableException) { }
                await Task.Delay(90, ct);
            }
            throw new InvalidOperationException($"No matching fixture control {id}");
        }

        async Task<SystemTextSize.State> Read() =>
            await Task.Run(() => SystemTextSize.Observe(ct), ct).WaitAsync(ct);

        // The marker and the approval strip have the same process ID.
        // Verify the actual button under the pointer before the sole gesture.
        async Task PressSetting(AutomationElement button, Rect box, SystemTextSize.State expected)
        {
            int x = (int)(box.Left+box.Width/2), y = (int)(box.Top+box.Height/2);
            await MoveTo(home.Id,x,y);
            await Task.Delay(80,ct);
            var hit = AutomationElement.FromPoint(new Point(x,y));
            while (hit != null && hit.Current.ProcessId == home.Id && !Automation.Compare(hit,button))
                hit = TreeWalker.ControlViewWalker.GetParent(hit);
            GetWindowThreadProcessId(WindowFromPoint(new() { X=x, Y=y }),out int pid);
            ct.ThrowIfCancellationRequested();
            if (hit == null || hit.Current.ProcessId != home.Id || pid != home.Id ||
                GetForegroundWindow() != expected.Target.Handle || !button.Current.IsEnabled ||
                button.Current.BoundingRectangle != box || SystemTextSize.SavedPercent() != expected.RegistryPercent ||
                !WindowNavigation.GetCursorPos(out var actual) || actual.X != x || actual.Y != y ||
                SendInput(2,[new() { Flags=2 },new() { Flags=4 }],Marshal.SizeOf<MouseInput>()) != 2)
                throw new InvalidOperationException("The requested Windows setting gesture was not delivered");
        }

        async Task Change(string words, int from, int to, bool restore=false, bool cancel=false)
        {
            stage = $"enter {from} to {to}";
            await OpenBar(home.Id, GetForegroundWindow());
            await Enter(home.Id, words);
            stage = $"verify preview {from} to {to}";
            await WaitFor("TaskApply", "应用文字大小");
            await Task.Delay(600, ct);
            var before = await Read();
            if (before.Percent != from || before.RegistryPercent != (from == 100 ? initial : from) ||
                SystemTextSize.SavedPercent() != before.RegistryPercent ||
                Find(home.Id, "TaskTitle")?.Current.Name != "Windows 文字大小" ||
                Find(home.Id, "TaskDetail")?.Current.Name.Replace(" ", "") != $"{from}%→{to}%" ||
                Find(home.Id, "ShareOnce") != null || Find(home.Id, "Confirm") != null || Find(home.Id, "TaskRestore")!=null)
                throw new InvalidOperationException("Unverified text-size preview");
            original ??= before;
            if (from==100 && !cancel) SaveSystemPreview(before,"before");
            Console.WriteLine($"TEXT FIXTURE / preview {from}% to {to}%, slider and persisted value unchanged");
            if (cancel)
            {
                stage = "cancel before the first change";
                SettingsEscape(before.Target);
                await WaitFor("OpenBar");
                await Task.Delay(450, ct);
                var untouched = await Read();
                if (untouched.Percent != from || untouched.RegistryPercent != before.RegistryPercent ||
                    SystemTextSize.SavedPercent() != before.RegistryPercent || Find(home.Id,"TaskApply") != null ||
                    Find(home.Id,"TaskRestore") != null)
                    throw new InvalidOperationException("Escape changed Windows text size or left a pending action");
                Console.WriteLine("TEXT FIXTURE / physical Escape dismissed approval, slider and persisted value unchanged");
                return;
            }
            var apply = await WaitFor("TaskApply", "应用文字大小");
            var bounds = apply.Current.BoundingRectangle;
            if (bounds.IsEmpty || apply.Current.ControlType != ControlType.Button)
                throw new InvalidOperationException("Missing visible approval button");
            int x = (int)(bounds.Left + bounds.Width/2), y = (int)(bounds.Top + bounds.Height/2);
            await WaitHit(home.Id, x, y, true);
            if (to == 110) SaveTextSizePreview(home.Id, x, y, bounds);
            stage = $"physical approval {to}";
            ct.ThrowIfCancellationRequested();
            if (GetForegroundWindow() != before.Target.Handle || !apply.Current.IsEnabled ||
                apply.Current.BoundingRectangle != bounds || SystemTextSize.SavedPercent() != before.RegistryPercent)
                throw new InvalidOperationException("Preview moved or setting changed before approval");
            await PressSetting(apply,bounds,before);
            stage = $"verify receipt {to}";
            await WaitFor("TaskTitle", $"系统文字已调到 {to}%");
            var after = await Read();
            // Some builds represent 100% by removing the optional registry value.
            // A missing value can never satisfy the requested 110% change.
            if (after.Percent != to || (after.RegistryPercent ?? 100) != to ||
                SystemTextSize.SavedPercent() != after.RegistryPercent ||
                Find(home.Id, "TaskApply") != null)
                throw new InvalidOperationException("Windows readback disagreed with fixture result");
            var stored = after.RegistryPercent is int value ? $"{value}%" : "absent (default 100%)";
            Console.WriteLine($"TEXT FIXTURE / physical Apply, slider={after.Percent}%, persisted={stored}");
            SaveSystemPreview(after,"applied");
            stage = $"check restore offer {to} to {from}";
            var undo=await WaitFor("TaskRestore", "还原文字大小");
            if (Find(home.Id, "TaskDetail")?.Current.Name!=$"原来是 {from}%")
                throw new InvalidOperationException("The receipt does not identify the original scale");
            if (restore)
            {
                await Task.Delay(550,ct);
                Rect box=undo.Current.BoundingRectangle;
                int ux=(int)(box.Left+box.Width/2), uy=(int)(box.Top+box.Height/2);
                if (box.IsEmpty || undo.Current.ControlType!=ControlType.Button)
                    throw new InvalidOperationException("Missing visible restore button");
                await WaitHit(home.Id,ux,uy,true);
                SaveTextSizePreview(home.Id,ux,uy,box,restore:true);
                if (GetForegroundWindow()!=after.Target.Handle || !undo.Current.IsEnabled ||
                    undo.Current.BoundingRectangle!=box || SystemTextSize.SavedPercent()!=after.RegistryPercent)
                    throw new InvalidOperationException("Receipt changed before Restore");
                stage = $"physical restore {to} to {from}";
                await PressSetting(undo,box,after);
                await WaitFor("TaskTitle",$"系统文字已还原到 {from}%");
                var back=await Read();
                if (back.Percent!=from || back.RegistryPercent!=from || Find(home.Id,"TaskRestore")!=null ||
                    Find(home.Id,"TaskApply")!=null || SystemTextSize.SavedPercent()!=from)
                    throw new InvalidOperationException("Restore did not return to the previous non-default size");
                Console.WriteLine($"TEXT FIXTURE / physical Restore, slider={back.Percent}%, persisted={back.RegistryPercent}%");
                SaveSystemPreview(back,"restored");
            }
            SettingsEscape(after.Target);
            await WaitFor("OpenBar");
            await Task.Delay(250, ct);
        }

        try
        {
            if (!dock) throw new InvalidOperationException("Expected the typed fixture");
            await WaitFor("ConfigDock");
            CheckHotkeys(true);
            await RequireTypedDock(home.Id);
            await Task.Delay(300, ct);
            await Change("把系统字体放大", 100, 110, cancel:true);
            await Change("把系统字体放大", 100, 110);
            await Change("把系统文字调大一点", 110, 120, restore:true);
            await Change("把系统字体恢复到100%", 110, 100);
            stage = "exit";
            await Hover(home.Id, configured: false);
            await Click(home.Id, "ExitDock");
            await home.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
            if (home.ExitCode != 0) throw new InvalidOperationException("Unexpected fixture exit");
            CheckHotkeys(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL / fixture text size at {stage} ({ex.GetType().Name})");
            return 1;
        }
        finally
        {
            try
            {
                if (!home.HasExited)
                {
                    home.Kill();
                    await home.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                // A fresh deadline and the actual Settings controls are the
                // safety net even if the host or its second request fails.
                if (original != null)
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await SystemTextSizeTests.RestoreAsync(original, recovery.Token);
                }
            }
        }
        Console.WriteLine("PASS / typed fixture, Enter, physical Apply and Restore, verified 100 to 110 to 120 to 110 to 100 and clean exit");
        return 0;
    }

    // Optional evidence on a sterile Windows desktop. Print only the bound
    // Settings client and save its text sample and slider. Exclude the user
    // pane, title and desktop. A missing narrow crop is safer than a fallback.
    static void SaveSystemPreview(SystemTextSize.State state, string point)
    {
        if (!DayRecorder.Allowed || state.Percent!=(state.RegistryPercent??100) ||
            state.SettingsPid!=SystemTextSize.SettingsProcess(state.Target)) return;
        try
        {
            var app=AutomationElement.FromHandle(state.Target.Handle);
            var profile=app.FindFirst(TreeScope.Descendants,new PropertyCondition(
                AutomationElement.AutomationIdProperty,"UserProfileControlButton"));
            if (profile==null || profile.Current.IsOffscreen || profile.Current.ProcessId!=state.SettingsPid) return;
            var sidebar=profile.Current.BoundingRectangle;
            Rect slider=state.Slider, button=state.ApplyButton, client=state.Scope.Client;
            if (sidebar.IsEmpty || !client.Contains(sidebar) || sidebar.Right>=slider.Left ||
                slider.Height<16 || slider.Height>72 || button.Left<slider.Right) return;
            // Leave space for the text sample heading when it scales, while
            // keeping the entire crop to the right of the account column.
            var region=new Rect(new Point(Math.Ceiling(sidebar.Right+slider.Height*.75),
                Math.Ceiling(Math.Max(client.Top+2*slider.Height,slider.Top-9.5*slider.Height))),
                new Point(Math.Floor(button.Right+slider.Height*.75),
                    Math.Floor(Math.Max(slider.Bottom,button.Bottom)+slider.Height*.65)));
            if (!client.Contains(region) || !region.Contains(slider) || !region.Contains(button) ||
                region.IntersectsWith(sidebar) || region.Width>1600 || region.Height>720) return;
            bool Current()=>GetForegroundWindow()==state.Target.Handle && ControlScope.Read(state.Target)==state.Scope &&
                state.RegistryPercent==SystemTextSize.SavedPercent() && profile.Current.BoundingRectangle==sidebar;
            if (!Current()) return;
            int x=(int)(region.Left-client.Left), y=(int)(region.Top-client.Top);
            int w=(int)region.Width,h=(int)region.Height;
            var sample=WindowFrame.ReadPixels<BitmapSource?>(state.Target,(pixels,width,height)=>
            {
                if (client.Width!=width || client.Height!=height || x<0 || y<0 || x+w>width || y+h>height) return null;
                byte[] data=new byte[w*h*4];
                for (int row=0;row<h;row++)
                    Buffer.BlockCopy(pixels,((row+y)*width+x)*4,data,row*w*4,w*4);
                int ink=0,light=0;
                for (int k=0;k<data.Length;k+=4)
                {
                    if (data[k]<130 && data[k+1]<130 && data[k+2]<130) ink++;
                    if (data[k]>200 && data[k+1]>200 && data[k+2]>200) light++;
                }
                return ink<100 || light<1000 ? null :
                    BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,data,w*4);
            });
            if (sample==null || !Current()) return;
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(sample));
            Directory.CreateDirectory("artifacts/smoke");
            using var output=File.Create($"artifacts/smoke/fixture-text-size-windows-{point}-{state.Percent}.png");
            encoder.Save(output);
            Console.WriteLine($"TEXT FIXTURE / native sample only, {point} at {state.Percent}%");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or
            COMException or System.ComponentModel.Win32Exception or ElementNotAvailableException or NotSupportedException)
        {
            Console.WriteLine("TEXT FIXTURE / optional native sample unavailable");
        }
    }

    // Print only the command bar's own HWND. Some compositors return a blank
    // layered surface. In that case omit the image, never sample the desktop.
    static void SaveTextSizePreview(int owner, int x, int y, Rect button, bool restore=false)
    {
        try
        {
            var bar = new DesktopTarget(WindowFromPoint(new() { X = x, Y = y }));
            if (bar.Pid != owner) return;
            var scope = ControlScope.Read(bar);
            if (!scope.Client.Contains(button) || scope.Client.Width > 1400 || scope.Client.Height > 700) return;
            var shot = WindowFrame.ReadPixels<BitmapSource?>(bar, (pixels, width, height) =>
            {
                int rows = Math.Min(height, (int)Math.Ceiling(button.Bottom - scope.Client.Top + button.Height * .6));
                int blue = 0, light = 0;
                for (int i = 0; i < rows * width * 4; i += 4)
                {
                    if (pixels[i] > 180 && pixels[i] - pixels[i+2] > 90) blue++;
                    if (pixels[i] > 210 && pixels[i+1] > 210 && pixels[i+2] > 210) light++;
                }
                if (blue < 200 || light < 1000) return null;
                return BitmapSource.Create(width, rows, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            });
            if (shot == null || ControlScope.Read(bar) != scope ||
                Find(owner, restore ? "TaskRestore" : "TaskApply")?.Current.BoundingRectangle != button) return;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(shot));
            Directory.CreateDirectory("artifacts/smoke");
            using var output = File.Create(restore ? "artifacts/smoke/fixture-text-size-restore.png" :
                "artifacts/smoke/fixture-text-size.png");
            encoder.Save(output);
            Console.WriteLine("TEXT FIXTURE / captured the owned preview window only");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or
            COMException or System.ComponentModel.Win32Exception or ElementNotAvailableException or NotSupportedException)
        {
            Console.WriteLine("TEXT FIXTURE / preview image unavailable");
        }
    }
}
