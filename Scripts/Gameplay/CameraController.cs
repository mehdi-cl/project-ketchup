using Godot;

namespace Ketchup.Gameplay;

/// <summary>
/// Caméra 2D centrée sur le soldat piloté, décalée vers le curseur (on voit plus loin là où l'on vise),
/// zoom molette, secousses de tir. FreeLook (option de test --cam) la fige.
/// </summary>
public partial class CameraController : Camera2D
{
    [Export] public float MinZoom = 0.6f;
    [Export] public float MaxZoom = 3.5f;
    /// <summary>Part du décalage souris/centre d'écran appliquée à la caméra.</summary>
    [Export] public float LookAhead = 0.3f;
    [Export] public float FollowSharpness = 8f;

    public SquadController Squad;
    public BuildManager Build;
    public bool FreeLook;

    private float _shake;
    /// <summary>Zoom de départ : le décor et les personnages sont assez grands pour être lus sans plisser les yeux.</summary>
    public const float DefaultZoom = 2f;
    private float _targetZoom = DefaultZoom;

    public override void _Ready() => Zoom = new Vector2(_targetZoom, _targetZoom * GameConst.Tilt);

    public void SetBounds(int w, int h)
    {
        LimitLeft = -32; LimitTop = -48;
        LimitRight = w * 16 + 32; LimitBottom = h * 16 + 32;
    }

    public void Shake(float amount) => _shake = Mathf.Min(_shake + amount, 4f);

    public void SetZoom(float z) { _targetZoom = Mathf.Clamp(z, MinZoom, MaxZoom); Zoom = new Vector2(_targetZoom, _targetZoom * GameConst.Tilt); }

    public void SnapToLeader()
    {
        if (Squad?.Leader != null) Position = Squad.Leader.GlobalPosition + new Vector2(0, -8);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        float z = Mathf.Lerp(Zoom.X, _targetZoom, 1f - Mathf.Exp(-12f * dt));
        Zoom = new Vector2(z, z * GameConst.Tilt); // vue inclinée : la profondeur du sol est tassée, pas la largeur

        var leader = Squad?.Leader;
        if (!FreeLook && leader != null)
        {
            var vs = GetViewportRect().Size;
            var mouseOff = (GetViewport().GetMousePosition() - vs / 2f) / Zoom;
            var target = leader.GlobalPosition + new Vector2(0, -8) + mouseOff * LookAhead;
            Position = Position.Lerp(target, 1f - Mathf.Exp(-FollowSharpness * dt));
        }

        var half = GetViewportRect().Size / (2f * Zoom);
        Position = new Vector2(
            Mathf.Clamp(Position.X, LimitLeft + half.X, Mathf.Max(LimitLeft + half.X, LimitRight - half.X)),
            Mathf.Clamp(Position.Y, LimitTop + half.Y, Mathf.Max(LimitTop + half.Y, LimitBottom - half.Y)));

        _shake = Mathf.Max(0, _shake - dt * 10f);
        Offset = _shake > 0 ? new Vector2((GD.Randf() - 0.5f) * _shake, (GD.Randf() - 0.5f) * _shake) : Vector2.Zero;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventMouseButton mb || !mb.Pressed || (Build != null && Build.Active)) return;
        if (mb.ButtonIndex == MouseButton.WheelUp) _targetZoom = Mathf.Min(MaxZoom, _targetZoom * 1.15f);
        else if (mb.ButtonIndex == MouseButton.WheelDown) _targetZoom = Mathf.Max(MinZoom, _targetZoom / 1.15f);
    }
}
