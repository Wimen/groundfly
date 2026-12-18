using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;
using SkiaSharp;

// Optional, test-only observation. The desktop is never a recording source.
// The neutral matte holds only the real bar until the disposable Edge window
// is visible. No provider messages, window titles or screen DC in the film.
sealed class StartFilm
{
    readonly DesktopBar bar;
    readonly IsolatedEdge clean;
    readonly Stopwatch clock;
    readonly nint owner;
    readonly Rect bounds;
    readonly byte[] publicKey;
    readonly CancellationTokenSource done=new();
    readonly MemoryStream data=new();
    readonly Task worker;
    readonly List<long> times=[];
    readonly List<(long Start,long End)> speech=[];
    DesktopTarget? browser;
    long seenEdge, stopped;
    bool truncated;
    int images;

    StartFilm(DesktopBar bar,IsolatedEdge clean,Stopwatch clock,Rect bounds,byte[] key)
    {
        this.bar=bar;
        this.clean=clean;
        this.clock=clock;
        owner=new WindowInteropHelper(bar).Handle;
        this.bounds=new Rect(bounds.Left,bounds.Top,(int)bounds.Width & ~1,(int)bounds.Height & ~1);
        publicKey=key;
        worker=Task.Factory.StartNew(()=>Collect(done.Token),CancellationToken.None,
            TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }

    internal static StartFilm? Begin(DesktopBar bar,IsolatedEdge clean,Stopwatch clock,WindowFrame frame,string? encoded)
    {
        if(string.IsNullOrEmpty(encoded)) return null;
        try
        {
            if(frame.Screen is not { Count:1 } screen || screen.Bounds.Width is <640 or >2048 ||
                screen.Bounds.Height is <450 or >1536 || !bar.IsVisible || clean.Started)
                throw new InvalidOperationException();
            var key=Convert.FromBase64String(encoded);
            using var rsa=RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(key,out var read);
            if(read!=key.Length || rsa.KeySize!=3072) throw new InvalidDataException();
            return new(bar,clean,clock,screen.Bounds,key);
        }
        catch(Exception error) { Console.WriteLine("film disabled "+error.GetType().Name); return null; }
    }

    internal void Clip(long start,long end)
    {
        if(start>0 && end>start && (speech.Count==0 || speech[^1].End<start)) speech.Add((start,end));
    }

    internal void Stop()
    {
        stopped=clock.ElapsedMilliseconds;
        done.Cancel();
    }

    // Bind once to the actual new browser process and HWND. Browser content,
    // including changes of tab, comes solely from that window's client paint.
    bool InFront()
    {
        var front=Native.GetForegroundWindow();
        return browser is { } edge
            ? (front==owner || front==edge.Handle) && edge.Visible && clean.Owns(edge.Handle)
            : front==owner;
    }

    BitmapSource? Read(out Rect area)
    {
        area=Rect.Empty;
        var front=Native.GetForegroundWindow();
        if(browser==null && front!=owner && front!=0 && clean.Owns(front))
        {
            var candidate=new DesktopTarget(front);
            if(BrowserWindow.IsBrowser(candidate,chromiumOnly:true)) browser=candidate;
        }
        if(browser is not { } edge || !InFront()) return null;
        var scope=ControlScope.Read(edge);
        area=scope.Client;
        if(area.Width>bounds.Width+64 || area.Height>bounds.Height+64 || !bounds.IntersectsWith(area))
            return null;
        var image=WindowFrame.ReadPixels(edge,(pixels,width,height)=>
        {
            var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,width*4);
            source.Freeze();
            return source;
        });
        return scope==ControlScope.Read(edge) && InFront() ? image : null;
    }

    (long Time,BitmapSource Image)? Sample(BitmapSource? client,Rect area,long ready)
    {
        long time=clock.ElapsedMilliseconds;
        if(!InFront() || !bar.IsVisible || time-ready>170 || client==null && browser!=null) return null;
        var scene=new DrawingVisual();
        using(var dc=scene.RenderOpen())
        {
            var canvas=new Rect(bounds.Size);
            dc.PushClip(new RectangleGeometry(canvas));
            dc.DrawRectangle(Brushes.Gainsboro,null,canvas);
            if(client!=null)
            {
                area.Offset(-bounds.Left,-bounds.Top);
                dc.DrawImage(client,area);
            }
            foreach(Window overlay in Application.Current.Windows)
                if(overlay.Tag is MarkLayer) Include(overlay);
            if(!Include(bar)) return null;
            dc.Pop();

            bool Include(Window window)
            {
                if(!window.IsVisible || window.Content is not FrameworkElement root ||
                    root.ActualWidth<1 || root.ActualHeight<1 || PresentationSource.FromVisual(root)==null)
                    return false;
                var origin=root.PointToScreen(new Point())-bounds.TopLeft;
                var end=root.PointToScreen(new Point(root.ActualWidth,root.ActualHeight))-bounds.TopLeft;
                var box=new Rect(origin.X,origin.Y,end.X-origin.X,end.Y-origin.Y);
                if(!canvas.IntersectsWith(box)) return false;
                var brush=new VisualBrush(root)
                {
                    AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(0,0,root.ActualWidth,root.ActualHeight)
                };
                dc.DrawRectangle(brush,null,box);
                return true;
            }
        }
        var image=new RenderTargetBitmap((int)bounds.Width,(int)bounds.Height,96,96,PixelFormats.Pbgra32);
        image.Render(scene);
        image.Freeze();
        return (time,image);
    }

    void Collect(CancellationToken token)
    {
        using var zip=new ZipArchive(data,ZipArchiveMode.Create,leaveOpen:true);
        using var buffer=new SKBitmap(new SKImageInfo((int)bounds.Width,(int)bounds.Height,
            SKColorType.Bgra8888,SKAlphaType.Opaque));
        byte[]? prior=null;
        while(!token.IsCancellationRequested)
        {
            bool reduce=data.Length>32*1024*1024;
            var due=clock.ElapsedMilliseconds+(reduce?330:155);
            try
            {
                var client=Read(out var area);
                var ready=clock.ElapsedMilliseconds;
                token.ThrowIfCancellationRequested();
                // At most one pending sample. Never compete with the live
                // audio, previews, input checks or higher-priority rendering.
                var sample=bar.Dispatcher.InvokeAsync(()=>Sample(client,area,ready),
                    DispatcherPriority.SystemIdle,token).Task.WaitAsync(token).GetAwaiter().GetResult();
                if(sample is { } frame && InFront())
                {
                    frame.Image.CopyPixels(Int32Rect.Empty,buffer.GetPixels(),buffer.ByteCount,buffer.RowBytes);
                    using var jpeg=buffer.Encode(SKEncodedImageFormat.Jpeg,reduce?81:88)
                        ?? throw new InvalidDataException();
                    if(data.Length+(long)jpeg.Size>50*1024*1024) { truncated=true; break; }
                    var digest=SHA256.HashData(jpeg.AsSpan());
                    if(prior==null || !digest.AsSpan().SequenceEqual(prior))
                    {
                        using var file=zip.CreateEntry($"{frame.Time:D8}.jpg",CompressionLevel.NoCompression).Open();
                        jpeg.SaveTo(file);
                        images++;
                        prior=digest;
                    }
                    times.Add(frame.Time);
                    if(client!=null && seenEdge==0) seenEdge=frame.Time;
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { break; }
            catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                // During a resize or a focus transition, skip the sample.
                // Never substitute a desktop capture for an unavailable paint.
            }
            token.WaitHandle.WaitOne((int)Math.Clamp(due-clock.ElapsedMilliseconds,20,330));
        }
    }

    internal async Task SaveAsync(bool verified,byte[][] clips,object[] targetEvidence)
    {
        try
        {
            await worker.WaitAsync(TimeSpan.FromSeconds(3));
            if(images<2 || speech.Count is <1 or >4 || times.Count<3 || times[0]>speech[0].Start)
                throw new InvalidDataException();
            var meta=new {
                verified,truncated,stopped,seenEdge,times,targetEvidence,
                speech=speech.Select((turn,index)=>new {
                    start=turn.Start,end=turn.End,pcm=Convert.ToHexString(SHA256.HashData(clips[index])) })
            };
            using(var zip=new ZipArchive(data,ZipArchiveMode.Update,leaveOpen:true))
            using(var file=zip.CreateEntry("timeline.json").Open()) JsonSerializer.Serialize(file,meta);
            Seal(data.GetBuffer().AsSpan(0,(int)data.Length),publicKey);
            Console.WriteLine($"film frames={times.Count} unique={images} clips={speech.Count} limited={truncated} bytes={data.Length}");
        }
        catch(Exception error) { Console.WriteLine("film unavailable "+error.GetType().Name); }
        finally
        {
            if(worker.IsCompleted) { done.Dispose(); data.Dispose(); }
        }
    }

    // Only authenticated ciphertext leaves the runner. The one-time review
    // private key is never installed in Actions or in the source tree.
    internal static void Seal(ReadOnlySpan<byte> payload,byte[] publicKey)
    {
        using var rsa=RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey,out _);
        var key=RandomNumberGenerator.GetBytes(32);
        try
        {
            var wrapped=rsa.Encrypt(key,RSAEncryptionPadding.OaepSHA256);
            var nonce=RandomNumberGenerator.GetBytes(12);
            var body=new byte[payload.Length+16];
            using var aes=new AesGcm(key,16);
            aes.Encrypt(nonce,payload,body.AsSpan(0,payload.Length),body.AsSpan(payload.Length),wrapped);
            using(var file=new FileStream("voice.gfr.part",FileMode.CreateNew,FileAccess.Write))
            {
                file.Write(wrapped);
                file.Write(nonce);
                file.Write(body);
            }
            File.Move("voice.gfr.part","voice.gfr");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
