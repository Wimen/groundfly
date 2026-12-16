using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;

static partial class Program
{
    // The same hosted job, clean process and single empty native EDIT checks
    // as the actual four-turn test. No recording of a local developer session.
    internal static bool CanRecordHandoff(bool online, Process child, DesktopTarget note) =>
        NotepadJob(online) && (online || Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") == "Windows validation") &&
        BlankNote(child, note);
}

sealed partial class MeetingFilm
{
    readonly Handoff? handoff;

    // Called only after the fixture has independently verified the fresh
    // browser's origin, document, empty grid and the newly launched editor.
    internal static MeetingFilm? StartHandoff(bool online, DesktopTarget browser, BoardPage board,
        DesktopTarget note, Process child, DesktopBar bar, Stopwatch clock)
    {
        if (Environment.GetEnvironmentVariable("GROUNDFLY_RECORD_HANDOFF") != "true") return null;
        if (!Program.CanRecordHandoff(online, child, note) || !browser.Desktop || browser.Pid == note.Pid ||
            !BrowserWindow.IsBrowser(browser, true) || board.Scope != ControlScope.Read(browser) ||
            string.IsNullOrEmpty(board.DocumentId) || board.Grid.Cells.Any(c => c != '.') ||
            !bar.IsVisible || !bar.IsActive || bar.CurrentTarget != browser)
            throw new PracticeFailure("handoff recording requires the verified hosted fixture");

        using var edge = Process.GetProcessById(browser.Pid);
        var editor = ControlScope.Read(note);
        if (!string.Equals(edge.ProcessName, "msedge", StringComparison.OrdinalIgnoreCase) ||
            !board.Scope.Client.Contains(editor.Frame))
            throw new PracticeFailure("expected Edge and a fully visible new Notepad");
        var pair = new Handoff(browser, board.Scope, note, editor, child, new WindowInteropHelper(bar).Handle);
        return new MeetingFilm(browser, bar, clock, "handoff", pair);
    }

    sealed class Handoff(DesktopTarget browser, ControlScope page, DesktopTarget note, ControlScope editor,
        Process child, nint bar)
    {
        readonly Int32Rect noteClient = ClientArea(note);
        BitmapSource? background;
        long? firstNote, lastNote;
        readonly Rect visible = VisibleBounds(editor);

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out Native.Box bounds, int size);

        static Rect VisibleBounds(ControlScope editor)
        {
            // PrintWindow includes the invisible resize margins returned by
            // GetWindowRect. DWM supplies their visible extent in device pixels.
            const uint ExtendedFrameBounds = 9;
            if (DwmGetWindowAttribute(editor.Handle, ExtendedFrameBounds, out var area, Marshal.SizeOf<Native.Box>()) != 0 ||
                area.Right <= area.Left || area.Bottom <= area.Top || !editor.Frame.Contains(area.Rect) ||
                !area.Rect.Contains(editor.Client))
                throw new PracticeFailure("cannot verify the system editor's visible bounds");
            return area.Rect;
        }

        internal void DrawNote(DrawingContext context, BitmapSource image)
        {
            var origin = (Vector)page.Client.TopLeft;
            context.PushClip(new RectangleGeometry(new Rect(visible.TopLeft - origin, visible.Size)));
            context.DrawImage(image, new Rect(editor.Frame.TopLeft - origin, editor.Frame.Size));
            context.Pop();
        }

        void Check()
        {
            // ControlScope includes the HWND, PID, process start, outer bounds,
            // absolute client origin and dimensions, and per-window DPI.
            if (child.HasExited || ControlScope.Read(browser) != page || ControlScope.Read(note) != editor)
                throw new PracticeFailure("handoff recording surfaces changed");
        }

        internal bool Current(bool showNote)
        {
            var foreground = Native.GetForegroundWindow();
            return showNote ? foreground == note.Handle && note.Frame == editor.Frame :
                foreground == browser.Handle || foreground == bar;
        }

        internal (BitmapSource Pixels, BitmapSource? Note) Capture(Int32Rect client)
        {
            Check();
            if (Current(true))
            {
                // An occluded Chromium surface can stop painting. Keep its last
                // verified, unoccluded frame. Only Notepad's own HWND supplies
                // its native title, nonclient border and editor pixels.
                var board = background ?? throw new PracticeFailure("missing browser background");
                var pixels = ReadPixels(note, editor.Frame, noteClient, wholeWindow: true);
                Check();
                return (board, pixels);
            }
            var wasCurrent = Current(false);
            var image = ReadPixels(browser, page.Frame, client);
            Check();
            if (wasCurrent && Current(false)) background = image;
            return (image, null);
        }

        internal void Recorded(long ready)
        {
            firstNote ??= ready;
            lastNote = ready;
        }

        internal bool Verified(List<long> speech, long checkedAt)
        {
            Check();
            return speech.Count == 4 && speech[0] < speech[1] && speech[1] < speech[2] && speech[2] < speech[3] &&
                firstNote > speech[2] && lastNote > checkedAt && Current(true);
        }
    }
}
