using Godot;

namespace StonerBone.Game.Animation;

/// <summary>Shared path and easing helpers, so every flight arcs the same way.</summary>
public static class Curves
{
    /// <summary>Quadratic Bezier from a to b pulled toward the control point c.</summary>
    public static Vector2 Bezier(Vector2 a, Vector2 c, Vector2 b, float t)
    {
        var u = 1 - t;
        return u * u * a + 2 * u * t * c + t * t * b;
    }

    /// <summary>A control point above the midpoint, lifted in proportion to the distance, so the card visibly arcs.</summary>
    public static Vector2 ArcControl(Vector2 a, Vector2 b, float lift = 0.35f, float min = 120f) =>
        (a + b) / 2 + new Vector2(0, -Mathf.Max(min, a.DistanceTo(b) * lift));

    /// <summary>The same curve Tween's Sine InOut uses, for per-frame updates.</summary>
    public static float SineInOut(float t) => -(Mathf.Cos(Mathf.Pi * t) - 1) / 2;

    /// <summary>The curve Tween's Sine In uses: slow start, full speed at the end.</summary>
    public static float SineIn(float t) => 1f - Mathf.Cos(t * Mathf.Pi / 2);
}
