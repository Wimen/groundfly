using System.Diagnostics;
using System.IO;
using Groundfly.Windows;

static partial class FloatingTests
{
    // The test project references the non-published Windows build. The host
    // beside this driver is the only binary ever given a typed instruction.
    static string TypedFixture => Path.Combine(AppContext.BaseDirectory, "Groundfly.exe");
    static string TypedProfile => ProfileStore.TemporaryFolder;

    static async Task RequireTypedDock(int owner)
    {
        await Wait(owner, "OpenBar", "输入指令");
        if (Find(owner, "QuickStartTitle") != null)
            throw new InvalidOperationException("Unexpected voice setup in the command fixture");
    }

    static void ConfigureTypedFixture(ProcessStartInfo start)
    {
        if (!DayRecorder.Allowed || start.FileName != TypedFixture || start.ArgumentList.Count != 0 ||
            !File.Exists(TypedFixture) || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Expected the isolated Windows command fixture");
        start.ArgumentList.Add("--typed-fixture");
        // Reuse the driver's disposable profile across relaunches. Only its
        // generated basename is accepted, never a user-supplied path.
        start.Environment[ProfileStore.FixtureFolderVariable] = Path.GetFileName(TypedProfile);
    }
}
