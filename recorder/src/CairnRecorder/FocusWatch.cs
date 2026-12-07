using Godot;

namespace CairnRecorder;

/// <summary>
/// Tells the recording session when the game window gains or loses focus (spgn-spec E12: time with the window
/// unfocused is not counted as thinking). Listens to the root window's own focus signals, which Godot raises from the
/// operating system's focus events. A headless game has no window focus events, so nothing is reported there.
/// </summary>
internal static class FocusWatch
{
    private static Window? _root;
    private static Action<bool>? _listener;
    private static readonly Action FocusIn = () => _listener?.Invoke(true);
    private static readonly Action FocusOut = () => _listener?.Invoke(false);

    public static void Start(Action<bool> listener)
    {
        try
        {
            Stop(null);
            if (Engine.GetMainLoop() is not SceneTree tree || tree.Root is not { } root) return;
            _listener = listener;
            _root = root;
            root.FocusEntered += FocusIn;
            root.FocusExited += FocusOut;
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not watch the window focus (unfocused time is counted as play time): {ex.Message}");
        }
    }

    /// <summary>Stops reporting; with a listener given, only if it is still the one listening.</summary>
    public static void Stop(Action<bool>? listener)
    {
        if (listener != null && !ReferenceEquals(listener, _listener)) return;
        _listener = null;
        var root = _root;
        _root = null;
        if (root == null) return;
        try
        {
            if (GodotObject.IsInstanceValid(root))
            {
                root.FocusEntered -= FocusIn;
                root.FocusExited -= FocusOut;
            }
        }
        catch { /* the window is going away */ }
    }
}
