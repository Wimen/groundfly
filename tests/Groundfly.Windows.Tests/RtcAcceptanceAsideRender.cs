using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    sealed partial class Document
    {
        internal bool InChild() => Current() && Volatile.Read(ref scopedTask)==1 &&
            !target.Desktop && !target.Background && Native.GetForegroundWindow()==target.Handle &&
            ControlScope.Read(target)==scope;

        internal async Task VerifyUntouched(CancellationToken ct)
        {
            var observed=await Task.Run(()=>Find(ControlType.Edit,Label,""),ct).WaitAsync(ct);
            Require(observed.Id.SequenceEqual(editor!.Id) && observed.Bounds==editor.Bounds);
            await child.StandardInput.WriteLineAsync("status");
            Require(await child.StandardOutput.ReadLineAsync(ct)=="empty");
        }

        // Render evidence, not a screen recording. Only a previously captured
        // test-client buffer and the actual live, click-through WPF layer are
        // eligible. Never read the desktop, chrome, taskbar or another app.
        // There is no second capture or video upload during the held question.
        internal void SaveRender(QwenPixels pixels,MarkLayer layer)
        {
            Require(Current() && !target.Desktop && !target.Background && ControlScope.Read(target)==scope &&
                pixels.Valid && layer.IsVisible && !layer.IsHitTestVisible && layer.ActualWidth>0 && layer.ActualHeight>0);
            string file=layer switch
            {
                AnchoredNotes note when note.Lines.Count==1 && ExpectedNote(note.Scene.Items.Single().Text) => "note.png",
                GuideLayer guide when guide.Count==1 && blue!=null => "circle.png",
                _ => throw new InvalidOperationException()
            };
            var first=layer.PointToScreen(new Point(0,0));
            var last=layer.PointToScreen(new Point(layer.ActualWidth,layer.ActualHeight));
            var area=scope.Client;
            var scaleX=pixels.Width/area.Width;
            var scaleY=pixels.Height/area.Height;
            var destination=new Rect((first.X-area.Left)*scaleX,(first.Y-area.Top)*scaleY,
                (last.X-first.X)*scaleX,(last.Y-first.Y)*scaleY);
            var bounds=new Rect(0,0,pixels.Width,pixels.Height);
            Require(destination.IntersectsWith(bounds) && layer.ActualWidth<=2000 && layer.ActualHeight<=2000);
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(layer.ActualWidth),(int)Math.Ceiling(layer.ActualHeight),
                96,96,PixelFormats.Pbgra32);
            bitmap.Render(layer);
            var original=pixels.Bgrx.ToArray();
            var client=BitmapSource.Create(pixels.Width,pixels.Height,96,96,PixelFormats.Bgr32,null,original,pixels.Width*4);
            var scene=new DrawingVisual();
            using(var context=scene.RenderOpen())
            {
                context.DrawImage(client,bounds);
                context.DrawImage(bitmap,destination);
            }
            var result=new RenderTargetBitmap(pixels.Width,pixels.Height,96,96,PixelFormats.Pbgra32);
            result.Render(scene);
            var proof=new byte[original.Length];
            result.CopyPixels(proof,pixels.Width*4,0);
            int changed=0;
            for(int i=0;i<proof.Length;i+=4)
                if(Math.Abs(original[i]-proof[i])+Math.Abs(original[i+1]-proof[i+1])+
                    Math.Abs(original[i+2]-proof[i+2])>60) changed++;
            Require(changed>=30);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(result));
            var path=Directory.CreateDirectory(Path.Combine("artifacts","voice-aside"));
            using var output=new FileStream(Path.Combine(path.FullName,file),FileMode.CreateNew,FileAccess.Write);
            png.Save(output);
        }
    }
}
