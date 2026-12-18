using Groundfly.Core;
using Groundfly.Windows;

internal static class DesktopVoiceReadinessTests
{
    internal static void Run()
    {
        foreach (var phase in new[] { VoicePhase.Starting,VoicePhase.Hearing,VoicePhase.Listening,VoicePhase.Interrupted })
        {
            string? State(bool samples,bool current) => DesktopBar.ListeningStatus(phase,samples,current);
            if (State(false,false)=="正在听" || State(true,false)=="正在听" ||
                State(false,true)=="正在听" || State(true,true)!="正在听")
                throw new InvalidOperationException($"Voice readiness without both media signals ({phase})");
        }
        if (DesktopBar.ListeningStatus(VoicePhase.Hearing,true,false)!="听到了，正在获取画面" ||
            DesktopBar.ListeningStatus(VoicePhase.Listening,true,false)!="正在获取画面")
            throw new InvalidOperationException("Early speech and a new screen need distinct feedback");
        foreach (var phase in new[] { VoicePhase.Thinking,VoicePhase.Reviewing,VoicePhase.RestartRequired })
            if (DesktopBar.ListeningStatus(phase,true,true)!=null)
                throw new InvalidOperationException($"A late media callback could replace {phase}");
        Console.WriteLine("PASS / voice readiness requires microphone samples and a published view of the current revision");
    }
}
