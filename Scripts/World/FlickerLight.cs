using Godot;

namespace Ketchup.World;

/// <summary>
/// Éclairage fixe animé. Mode : 0 fixe, 1 néon fatigué (coupures brèves), 2 feu (vacillement + léger tremblement),
/// 3 gyrophare (alterne <see cref="Color"/> et <see cref="Color2"/> en double éclat), 4 enseigne au néon (respire, grésille par
/// moments), 5 tube à l'agonie (éteint le plus souvent, rallumages en rafale), 6 lueur de télévision (paliers aléatoires).
/// </summary>
public partial class FlickerLight : PointLight2D
{
    [Export] public bool Flicker;
    [Export] public byte Mode;
    [Export] public float BaseEnergy = 1f;
    [Export] public Color Color2 = Colors.Blue;

    private float _t, _next;
    private bool _off;
    private int _burst;
    private float _level = 1f;
    private Color _color1;
    private Vector2 _home;

    public override void _Ready()
    {
        if (Mode == 0 && Flicker) Mode = 1;
        SetProcess(Mode != 0);
        _t = GD.Randf() * 10f;
        _color1 = Color;
        _home = Position;
    }

    public override void _Process(double delta)
    {
        _t += (float)delta;
        switch (Mode)
        {
            case 1:
                if (_t >= _next)
                {
                    _off = !_off && GD.Randf() < 0.55f;
                    _next = _t + (_off ? (float)GD.RandRange(0.03, 0.12) : (float)GD.RandRange(0.2, 2.5));
                }
                Energy = _off ? BaseEnergy * 0.08f : BaseEnergy * (0.92f + 0.08f * Mathf.Sin(_t * 31f));
                break;
            case 2:
            {
                float n = 0.78f + 0.12f * Mathf.Sin(_t * 13.1f) + 0.07f * Mathf.Sin(_t * 23.7f + 1.3f) + 0.06f * (GD.Randf() - 0.5f);
                Energy = BaseEnergy * n;
                Position = _home + new Vector2(Mathf.Sin(_t * 7.3f), Mathf.Sin(_t * 9.1f + 2f)) * 1.2f;
                break;
            }
            case 4:
                if (_t >= _next)
                {
                    _off = !_off && GD.Randf() < 0.3f;
                    _next = _t + (_off ? (float)GD.RandRange(0.04, 0.1) : (float)GD.RandRange(0.6, 5.0));
                }
                Energy = BaseEnergy * (_off ? 0.25f : 0.88f + 0.12f * Mathf.Sin(_t * 2.1f) + 0.03f * Mathf.Sin(_t * 47f));
                break;
            case 5:
                if (_t >= _next)
                {
                    // Longues extinctions, puis une rafale d'éclats avant de retomber.
                    if (_burst > 0) { _burst--; _off = !_off; _next = _t + (float)GD.RandRange(0.03, 0.14); }
                    else { _off = true; _burst = GD.RandRange(3, 9); _next = _t + (float)GD.RandRange(0.8, 4.5); }
                }
                Energy = _off ? BaseEnergy * 0.03f : BaseEnergy * (0.7f + 0.3f * GD.Randf());
                break;
            case 6:
                if (_t >= _next)
                {
                    _level = 0.45f + 0.55f * GD.Randf();
                    _next = _t + (float)GD.RandRange(0.08, 0.9);
                }
                Energy = Mathf.Lerp(Energy, BaseEnergy * _level, 0.35f);
                break;
            case 3:
            {
                // Deux éclats rapides par couleur, 0,8 s par cycle complet.
                float c = Mathf.PosMod(_t, 0.8f);
                bool first = c < 0.4f;
                float local = c % 0.4f;
                bool on = local < 0.07f || (local > 0.13f && local < 0.2f);
                Color = first ? _color1 : Color2;
                Energy = on ? BaseEnergy * 1.25f : BaseEnergy * 0.18f;
                break;
            }
        }
    }
}
