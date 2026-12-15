using System.Windows;
using System.Windows.Controls;

namespace Groundfly.Windows;

// A standalone, unsaved organizer. No network, calendar integration or test API.
// The changing quantities make it possible to detect a stale or memorized list.
public partial class DayWindow : Window
{
    public DayWindow()
    {
        InitializeComponent();
        NewRecipe();
    }

    void NewRecipe()
    {
        var flour = Random.Shared.Next(81, 118);
        var cocoa = Random.Shared.Next(21, 33);
        var butter = Random.Shared.Next(65, 81);
        Recipe.Text = $"打散鸡蛋 2 枚，加入黄油 {butter} 克，拌入低筋面粉 {flour} 克和可可粉 {cocoa} 克。搅匀后烘烤。";
    }

    void Reschedule(object sender, RoutedEventArgs e)
    {
        bool tomorrow = Move.IsChecked == true;
        Grid.SetColumn(Meeting, tomorrow ? 2 : 0);
        DayLabel.Text = tomorrow ? "明天  ·  线上" : "今天  ·  线上";
    }

    void UpdateCount(object sender, TextChangedEventArgs e)
    {
        var items = List.Text.Split(['、', ',', '，', '；', ';', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Count.Text = items.Length == 0 ? "" : $"已列出 {items.Length} 项";
    }

    void Reset(object sender, RoutedEventArgs e)
    {
        Move.IsChecked = false;
        List.Clear();
        NewRecipe();
    }
}
