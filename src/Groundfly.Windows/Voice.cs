using System.Windows;
namespace Groundfly.Windows;
public partial class MainWindow
{
    void CancelVoice() { }
    void ToggleVoice(object sender, RoutedEventArgs e) => Log("当前为本地文字版");
}
