using Godot;

namespace CairnPlayback;

/// <summary>
/// A still of the screen as it was, shown over everything while a step back loads (a copy written back, a room
/// loaded in place), so the half-built screen of the load isn't seen; taken off a few frames after the new state is
/// up. It lives on the scene tree's root, so it stays while a load replaces the current scene.
/// </summary>
internal static class ScreenCover
{
    private static CanvasLayer? _layer;

    public static void Show()
    {
        if (_layer != null) return;
        try
        {
            if (DisplayServer.GetName() == "headless") return;
            var tree = (SceneTree)Engine.GetMainLoop();
            var image = tree.Root.GetTexture()?.GetImage();
            if (image == null) return;
            var rect = new TextureRect
            {
                Texture = ImageTexture.CreateFromImage(image),
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = Control.MouseFilterEnum.Stop,
            };
            rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _layer = new CanvasLayer { Layer = 128 };
            _layer.AddChild(rect);
            tree.Root.AddChild(_layer);
            // Never left up: a step back that fails on the way takes it off after 30 s at most.
            var mine = _layer;
            tree.CreateTimer(30, processAlways: true, processInPhysics: false, ignoreTimeScale: true).Timeout += () =>
            {
                if (_layer != mine) return;
                _layer = null;
                mine.QueueFree();
            };
        }
        catch (Exception ex) { ModEntry.LogError("step back: no screen cover: " + ex.Message); _layer = null; }
    }

    /// <summary>Takes the cover off after <paramref name="frames"/> frames.</summary>
    public static async Task HideAsync(int frames = 6)
    {
        if (_layer is not { } layer) return;
        _layer = null;
        var tree = (SceneTree)Engine.GetMainLoop();
        for (int i = 0; i < frames; i++) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        layer.QueueFree();
    }
}
