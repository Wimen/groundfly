using Groundfly.Windows;
using System.IO;
using System.Text;

internal static class NativePageProof
{
    internal const string Landing="https://playgomokuonline.com/zh-hans/";
    internal const string Play=Landing+"play/";
    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed) return 2;
        var file=Environment.GetEnvironmentVariable("SEARCH_REPORT")!;
        void Log(string text)=>File.AppendAllText(file,"OBS "+text+"\n",new UTF8Encoding(false));
        for(int n=1;n<=2;n++)
        {
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(38));
            var ct=budget.Token;
            await using var edge=new IsolatedEdge(page:n);
            var target=await BrowserResultFixture.Launch(edge,ct);
            int reads=0;
            for(int tries=0;tries<18 && reads<3;tries++)
            {
                await Task.Delay(650,ct);
                if (!edge.Owns(Native.GetForegroundWindow())) {Log($"page={n} focus_lost"); return 3;}
                string? proof;
                try { proof=await Task.Run(()=>BrowserSearch.PageProof(target,n==1?Landing:Play,ct),ct); }
                catch(Exception ex) when(!ct.IsCancellationRequested){ Log($"page={n} error={ex.GetType().Name}"); continue; }
                if (proof==null) continue;
                Log($"page={n} {proof}");
                if (proof=="interrupted") return 4;
                reads++;
            }
            if (reads==0) {Log($"page={n} unavailable"); return 5;}
        }
        return 0;
    }
}
