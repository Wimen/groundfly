namespace Groundfly.Windows;

// Resolved locally before preview. Neither a model nor a user-supplied
// string can define an executable, working directory or argument list.
internal interface IAppLaunch
{
    string Name { get; }
    bool CanPreview { get; }
    bool Matches(nint hwnd);
    bool IsCurrent(CancellationToken ct);
    void Open();
}
