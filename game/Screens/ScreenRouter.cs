using Godot;

namespace StonerBone.Game.Screens;

/// <summary>Holds at most one screen at a time. Swapping frees the old one.</summary>
public partial class ScreenRouter : Control
{
    public Control? Current { get; private set; }

    public ScreenRouter()
    {
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Show(Control screen)
    {
        Clear();
        Current = screen;
        AddChild(screen);
        screen.AnchorLeft = 0; screen.AnchorTop = 0; screen.AnchorRight = 1; screen.AnchorBottom = 1;
        screen.OffsetLeft = 0; screen.OffsetTop = 0; screen.OffsetRight = 0; screen.OffsetBottom = 0;
    }

    public void Clear()
    {
        if (Current == null) return;
        var old = Current;
        Current = null;
        RemoveChild(old);
        old.QueueFree();
    }
}
