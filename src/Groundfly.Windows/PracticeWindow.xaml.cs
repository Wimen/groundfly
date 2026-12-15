using System.Windows;

namespace Groundfly.Windows;

// Isolated practice document. No networking, storage, API credentials or automation hooks.
public partial class PracticeWindow : Window
{
    public PracticeWindow() => InitializeComponent();

    void Preview(object sender, RoutedEventArgs e)
    {
        TitleLine.Text = string.IsNullOrWhiteSpace(Subject.Text) ? "待填写主题" : Subject.Text;
        Details.Visibility = Plan.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void Reset(object sender, RoutedEventArgs e)
    {
        Subject.Clear();
        Plan.IsChecked = false;
        Preview(sender, e);
    }
}
