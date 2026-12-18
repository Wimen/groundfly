using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Microsoft.Web.WebView2.Core;

namespace Groundfly.Windows;

// Preserve only a local remedy across the private renderer boundary.
internal sealed class MediaStartupException(bool missing=false) : IOException("Media host unavailable")
{
    internal bool MissingRuntime { get; }=missing;
}

// One in-memory peer page, one private controller, one STA. The caller owns
// signaling and interprets the envelope protocol. No host objects are exposed.
internal sealed class RtcHost : QwenRtcConnection.IRawPeer
{
    const string Page = "https://peer.groundfly.invalid/";
    const int MaxEnvelope = 2_097_152, MaxQueuedChars = 4_194_304, MaxItems = 64;
    static readonly Lazy<bool> Loader = new(SelectLoader);
    readonly Channel<string> received = Channel.CreateBounded<string>(MaxItems);
    readonly TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly bool playback;
    volatile bool missingRuntime;
    int outboundCount, outboundChars, inboundChars;
    int pendingPixels;
    long lastStamp = -1;
    Dispatcher dispatcher = null!;
    CoreWebView2? page; // Access only on the peer STA.

    RtcHost(bool playback) => this.playback = playback;

    public static async Task<RtcHost> CreateAsync(CancellationToken ct, bool playback = false)
    {
        ct.ThrowIfCancellationRequested();
        var host = new RtcHost(playback);
        var thread = new Thread(host.Run) { Name = "Groundfly media", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            if (!await host.started.Task.WaitAsync(TimeSpan.FromSeconds(12),ct).ConfigureAwait(false))
                throw new MediaStartupException(host.missingRuntime);
            ct.ThrowIfCancellationRequested();
            return host;
        }
        catch
        {
            // Native controller creation is not cancelable. Complete cleanup
            // on its owning STA if a late completion follows cancellation.
            host.Retire();
            throw;
        }
    }

    static IOException Unavailable() => new("The private WebRTC peer is unavailable.");

    void Retire()
    {
        if (!closing.TrySetResult()) return;
        started.TrySetResult(false);
        received.Writer.TryComplete();
        while (received.Reader.TryRead(out _)) { }
    }

    public async ValueTask DisposeAsync()
    {
        Retire();
        // Never block a WPF dispatcher on a defunct browser process.
        try { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (TimeoutException) { /* The isolated background STA still owns cleanup. */ }
    }

    public async Task<string> ReceiveAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string value;
        try { value = await received.Reader.ReadAsync(ct).ConfigureAwait(false); }
        catch (ChannelClosedException) { throw Unavailable(); }
        Interlocked.Add(ref inboundChars,-value.Length);
        if (closing.Task.IsCompleted) throw Unavailable();
        return value;
    }

    public async Task SendAsync(string envelope,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (closing.Task.IsCompleted) throw Unavailable();
        if (envelope is not { Length: > 0 and <= MaxEnvelope }) { Retire(); throw Unavailable(); }
        var items = Interlocked.Increment(ref outboundCount);
        var size = Interlocked.Add(ref outboundChars,envelope.Length);
        try
        {
            if (items > MaxItems || size > MaxQueuedChars) throw Unavailable();
            await dispatcher.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (closing.Task.IsCompleted || page == null) throw Unavailable();
                page.PostWebMessageAsJson(envelope);
            }, DispatcherPriority.Normal,ct).Task.WaitAsync(TimeSpan.FromSeconds(3),ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { Retire(); throw Unavailable(); }
        finally
        {
            Interlocked.Decrement(ref outboundCount);
            Interlocked.Add(ref outboundChars,-envelope.Length);
        }
    }

    // Only the isolated top-level document may read these pixels. Reserve
    // a single mapping until the matching renderer acknowledgement. Audio
    // and the control channel can still be posted while the frame encodes.
    public async Task SendPixelsAsync(int id, ReadOnlyMemory<byte> bgrx, int width, int height,
        long stamp, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (closing.Task.IsCompleted) throw Unavailable();
        if (id <= 0 || stamp is < 0 or > 9_007_199_254_740_991 || !new QwenPixels(bgrx,width,height).Valid)
            throw new ArgumentException("Invalid WebRTC surface.");
        if (Interlocked.CompareExchange(ref pendingPixels,id,0) != 0) { Retire(); throw Unavailable(); }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var token = deadline.Token;
        try
        {
            // Cancellation withdraws a queued operation. Once it starts, wait
            // for the actual copy before allowing a pooled source to be reused.
            await dispatcher.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (closing.Task.IsCompleted || page?.Source != Page || stamp <= lastStamp) throw Unavailable();
                using var buffer = page.Environment.CreateSharedBuffer((ulong)bgrx.Length);
                using (var target = buffer.OpenStream()) target.Write(bgrx.Span);
                token.ThrowIfCancellationRequested();
                if (closing.Task.IsCompleted || page.Source != Page) throw Unavailable();
                var metadata = JsonSerializer.Serialize(new { type="pixels", id, width, height, stamp });
                page.PostSharedBufferToScript(buffer,CoreWebView2SharedBufferAccess.ReadOnly,metadata);
                // Closing the native handle does not invalidate the renderer's
                // view. The page releases it immediately after VideoFrame copies.
                lastStamp = stamp;
            }, DispatcherPriority.Normal,token).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Interlocked.CompareExchange(ref pendingPixels,0,id);
            throw;
        }
        catch (Exception) { Retire(); throw Unavailable(); }
    }

    void ReleasePixelTicket(string json)
    {
        int expected = Volatile.Read(ref pendingPixels);
        if (expected == 0 || json.Length > 128) return;
        using var doc = JsonDocument.Parse(json);
        var message = doc.RootElement;
        if (message.TryGetProperty("type",out var type) && type.ValueEquals("ack") &&
            message.TryGetProperty("id",out var id) && id.TryGetInt32(out int number) && number == expected)
            Interlocked.CompareExchange(ref pendingPixels,0,expected);
    }

    void Run()
    {
        try
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_,e) => { e.Handled = true; Retire(); };
            dispatcher.InvokeAsync(RunPeerAsync);
            Dispatcher.Run();
        }
        catch (Exception) { Retire(); }
        finally { Retire(); exited.TrySetResult(); }
    }

    async Task RunPeerAsync()
    {
        HwndSource? window = null;
        CoreWebView2Controller? controller = null;
        DirectoryInfo? folder = null;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (closing.Task.IsCompleted || HasDebugOverride() || !Loader.Value) return;
            // No WS_VISIBLE on the owner. Keep the child controller active
            // without a taskbar entry, a focusable window or any device access.
            window = new HwndSource(new HwndSourceParameters("Groundfly media", 8, 8)
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = 0x08000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                PositionX = -32000, PositionY = -32000
            });
            folder = Directory.CreateTempSubdirectory("groundfly-peer-");
            var env = await CoreWebView2Environment.CreateAsync(null,folder.FullName,new CoreWebView2EnvironmentOptions
            {
                AllowSingleSignOnUsingOSPrimaryAccount = false,
                ReleaseChannels = CoreWebView2ReleaseChannels.Stable,
                // The non-activating page can never receive a mouse gesture.
                // Only this opt-in peer gets an autoplay policy, for its lifetime.
                AdditionalBrowserArguments = playback ? "--autoplay-policy=no-user-gesture-required" : "",
                AreBrowserExtensionsEnabled = false,
                ExclusiveUserDataFolderAccess = true,
                IsCustomCrashReportingEnabled = true
            });
            if (closing.Task.IsCompleted || !string.Equals(Path.TrimEndingDirectorySeparator(env.UserDataFolder),
                folder.FullName,StringComparison.OrdinalIgnoreCase)) return;
            env.BrowserProcessExited += (_,_) => { released.TrySetResult(); Retire(); };
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            controller = await env.CreateCoreWebView2ControllerAsync(window.Handle,options);
            if (closing.Task.IsCompleted || !controller.CoreWebView2.Profile.IsInPrivateModeEnabled) return;
            controller.AllowExternalDrop = false;
            controller.Bounds = new System.Drawing.Rectangle(0,0,8,8);
            controller.IsVisible = true;
            page = controller.CoreWebView2;
            LoadPeer(page,env);
            await closing.Task;
        }
        catch (WebView2RuntimeNotFoundException) { missingRuntime=true; }
        catch (Exception) { /* No raw native error or media data crosses this boundary. */ }
        finally
        {
            Retire();
            page = null;
            try { controller?.Close(); } catch (Exception) { }
            try { window?.Dispose(); } catch (Exception) { }
            try
            {
                if (controller != null)
                {
                    try { await released.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (TimeoutException) { }
                }
                if (folder != null) await RemovePrivateFolder(folder);
            }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
        }
    }

    static async Task RemovePrivateFolder(DirectoryInfo folder)
    {
        for (var i = 0; i < 8; i++)
        {
            try
            {
                folder.Delete(recursive:true);
                return;
            }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            await Task.Delay(100);
        }
    }

    // Never opt the private page into another app's debugging arguments,
    // custom executable or shared profile. Leave machine policy untouched.
    static bool HasDebugOverride() =>
        new[] { "ADDITIONAL_BROWSER_ARGUMENTS", "PIPE_FOR_SCRIPT_DEBUGGER", "WAIT_FOR_SCRIPT_DEBUGGER",
            "BROWSER_EXECUTABLE_FOLDER", "USER_DATA_FOLDER" }.Any(name =>
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_" + name)));

    // The bundled SDK's loader must be resolved from the application or
    // the native extraction directory, never the process working directory.
    static bool SelectLoader()
    {
        if (!Environment.Is64BitProcess) return false;
        const string digest = "AAB9CEDC175F7C4173A864E4D8B5708CCDE7A2BD5FD07EA7365E85944E6AAFF3";
        var search = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "";
        foreach (var path in search.Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(AppContext.BaseDirectory,"runtimes","win-x64","native"))
            .Append(AppContext.BaseDirectory))
        {
            if (!Path.IsPathFullyQualified(path)) continue;
            var loader = Path.Combine(path,"WebView2Loader.dll");
            if (!File.Exists(loader)) continue;
            using var file = File.OpenRead(loader);
            if (Convert.ToHexString(SHA256.HashData(file)) != digest) continue;
            CoreWebView2Environment.SetLoaderDllFolderPath(path);
            return true;
        }
        return false;
    }

    // Deliver a secure context without a web server, internet navigation or
    // a temporary HTML file. Exactly one response may contain executable code.
    (byte[] Body,string Headers) Document()
    {
        using var source = typeof(RtcHost).Assembly.GetManifestResourceStream("Groundfly.Media.peer.js") ?? throw Unavailable();
        using var reader = new StreamReader(source,Encoding.UTF8);
        var script = reader.ReadToEnd().ReplaceLineEndings("\n");
        if (script.Length is 0 or > 131072 || script.Contains("</script",StringComparison.OrdinalIgnoreCase)) throw Unavailable();
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><script>" + script + "</script>");
        return (body,
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
            "X-Content-Type-Options: nosniff\r\nPermissions-Policy: microphone=(), camera=(), display-capture=(), " +
            (playback ? "autoplay=(self)\r\n" : "autoplay=()\r\n") +
            $"Content-Security-Policy: default-src 'none'; script-src 'sha256-{hash}'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'; frame-src 'none'; worker-src 'none'");
    }

    void LoadPeer(CoreWebView2 web, CoreWebView2Environment env)
    {
        var (body,headers) = Document();
        var settings = web.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsWebMessageEnabled = true;
        settings.IsScriptEnabled = true;
        web.IsMuted = !playback;
        bool navigating = false, served = false, loaded = false, heard = false;
        web.ProcessFailed += (_,_) => Retire();
        web.WindowCloseRequested += (_,_) => Retire();
        web.FrameCreated += (_,e) =>
        {
            e.Frame.NavigationStarting += (_,navigation) => navigation.Cancel = true;
            Retire();
        };
        web.NewWindowRequested += (_,e) => e.Handled = true;
        web.LaunchingExternalUriScheme += (_,e) => e.Cancel = true;
        web.BasicAuthenticationRequested += (_,e) => e.Cancel = true;
        web.ClientCertificateRequested += (_,e) => { e.Cancel = true; e.Handled = true; };
        web.DownloadStarting += (_,e) => { e.Cancel = true; e.Handled = true; };
        web.ScreenCaptureStarting += (_,e) => { e.Cancel = true; e.Handled = true; };
        web.PermissionRequested += (_,e) =>
        {
            e.State = playback && served && !closing.Task.IsCompleted && e.Uri == Page &&
                web.Source == Page && e.PermissionKind == CoreWebView2PermissionKind.Autoplay
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
        };
        web.NavigationStarting += (_,e) =>
        {
            if (closing.Task.IsCompleted || navigating || e.Uri != Page || e.IsRedirected)
            {
                e.Cancel = true;
                Retire();
            }
            navigating = true;
        };
        web.SourceChanged += (_,_) => { if (web.Source != Page) Retire(); };
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_,e) =>
        {
            if (!closing.Task.IsCompleted && navigating && !served && e.Request.Method == "GET" &&
                e.ResourceContext == CoreWebView2WebResourceContext.Document && e.Request.Uri == Page)
            {
                served = true;
                e.Response = env.CreateWebResourceResponse(new MemoryStream(body,writable:false),200,"OK",headers);
            }
            else e.Response = env.CreateWebResourceResponse(Stream.Null,403,"Forbidden","Cache-Control: no-store");
        };
        web.NavigationCompleted += (_,e) =>
        {
            if (!served || !e.IsSuccess || web.Source != Page) { Retire(); return; }
            loaded = true;
            if (heard) started.TrySetResult(true);
        };
        web.WebMessageReceived += (_,e) =>
        {
            if (closing.Task.IsCompleted) return;
            if (!served || e.Source != Page || web.Source != Page) { Retire(); return; }
            var json = e.WebMessageAsJson;
            ReleasePixelTicket(json);
            if (json is not { Length: > 0 and <= MaxEnvelope } ||
                Interlocked.Add(ref inboundChars,json.Length) > MaxQueuedChars || !received.Writer.TryWrite(json))
            {
                Retire();
                return;
            }
            heard = true;
            if (loaded) started.TrySetResult(true);
        };
        web.Navigate(Page);
    }
}
