using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Groundfly.Windows;
using Groundfly.Core;

internal sealed class CheckConnection
{
    internal static int Run()
    {
        try
        {
            Func<string,string?> env=Environment.GetEnvironmentVariable;
            if (env("GITHUB_REF")!="refs/heads/test/check-transport" || env("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
                env("RUNNER_ENVIRONMENT")!="github-hosted" || env("GROUNDFLY_RTC_WINDOW_LIVE")!="1" || env("GITHUB_RUN_ATTEMPT")!="1") return 3;
            string key=env("DASHSCOPE_API_KEY")??"";
            var opt=DashScopeOptions.FromConsole(env("DASHSCOPE_BASE_URL")??"");
            Environment.SetEnvironmentVariable("DASHSCOPE_API_KEY",null);
            Environment.SetEnvironmentVariable("DASHSCOPE_BASE_URL",null);
            var existing=new CloudProfile(key,opt,playback:true);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup+=async (_,_)=>{
                int result=1;
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var dialog=new ConnectionDialog(new ConnectionDefaults(existing,_=>null));
                    var exercise=dialog.Dispatcher.InvokeAsync(async ()=>{
                        var clock=Stopwatch.StartNew();
                        void Log(string s) => Console.WriteLine($"check {clock.ElapsedMilliseconds} ms {s}");
                        try
                        {
                            if(dialog.Credentials.IsVisible || !dialog.TestConnection.IsVisible || dialog.Key.Password.Length>0 || dialog.ConnectionStatus.IsVisible) return;
                            dialog.TestConnection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(!dialog.ConnectionStatus.IsVisible || !Equals(dialog.TestConnection.Content,"取消测试")) return;
                            Log("started");
                            while (Equals(dialog.TestConnection.Content,"取消测试") && clock.Elapsed.TotalSeconds<48)
                                await Task.Delay(100);
                            bool ok=dialog.ConnectionStatus.Text=="连接正常，模型可用。";
                            bool noop=CloudProfile.Override==null && !ProfileStore.IsSaved && !VoiceGrant.Exists;
                            Log($"real-model={ok} verified-no-save={noop} timeout={dialog.ConnectionStatus.Text.Contains("超时")} protocol={dialog.ConnectionStatus.Text.Contains("有效")} network={dialog.ConnectionStatus.Text.Contains("网络")}");
                            dialog.EditCredentials.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            dialog.Base.Text="";
                            if (ok && noop && !dialog.ConnectionStatus.IsVisible) {
                                Log("PASS settings, model inference, edit invalidation and no capture grant");
                                result=0;
                            }
                        }
                        finally {dialog.Close();}
                    },DispatcherPriority.ApplicationIdle);
                    dialog.ShowDialog();
                    await exercise.Task.Unwrap();
                }
                catch(Exception error){Console.WriteLine("UI failed "+error.GetType().Name);}
                finally{app.Shutdown(result);}
            };
            return app.Run();
        }
        catch(Exception error){Console.WriteLine("Setup failed "+error.GetType().Name);return 1;}
    }
}
