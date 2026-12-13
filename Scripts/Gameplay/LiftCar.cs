using System.Collections.Generic;
using Godot;
using Ketchup.Art;
using Ketchup.World;

namespace Ketchup.Gameplay;

/// <summary>
/// Cabine d'ascenseur en service. Elle n'existe que tant qu'un soldat l'occupe : à l'arrêt, elle se confond avec le décor
/// de la gaine (mêmes sprites). Quand on appuie sur E / A, les vantaux se ferment, la cabine monte ou descend à vitesse
/// progressive avec ses passagers — les étages défilent autour d'elle — puis les portes se rouvrent à l'arrivée.
/// Plusieurs appuis choisissent un étage plus lointain ; on peut changer d'avis en route.
/// </summary>
public partial class LiftCar : Node2D
{
    public static readonly List<LiftCar> Active = new();
    public static LevelLayer[] Levels;
    public static IReadOnlyList<Soldier> Soldiers;
    public static FxLayer Fx;
    private static readonly Dictionary<int, BuildingInfo> ById = new();

    public static void Setup(IEnumerable<BuildingInfo> buildings, LevelLayer[] levels, IReadOnlyList<Soldier> soldiers, FxLayer fx)
    {
        Active.Clear(); ById.Clear();
        foreach (var b in buildings) ById[b.Id] = b;
        Levels = levels; Soldiers = soldiers; Fx = fx;
    }

    private enum Phase { Idle, Closing, Moving, Opening }
    private const int B = GameConst.Basement;

    /// <summary>Vitesse de croisière, en pixels d'altitude par seconde : un étage courant (28 px) en une seconde environ.</summary>
    public const float CruiseSpeed = 27f;

    private BuildingInfo _b;
    private Phase _phase;
    private int _level, _target;
    private float _h, _v, _door, _idleT;
    private bool _sealed;
    private readonly List<Soldier> _riders = new();
    private Node2D _box;
    private Sprite2D _floor, _back, _digits, _dl, _dr;
    private PointLight2D _lamp;
    private Rect2 _doorReg;

    public BuildingInfo Building => _b;
    public int Level => _level;
    public int Target => _target;
    public bool Moving => _phase == Phase.Moving;
    public bool Busy => _phase != Phase.Idle;
    /// <summary>Vitesse courante, en pixels d'altitude par seconde (signée).</summary>
    public float Speed => _v;

    // ------------------------------------------------------------ accès

    /// <summary>Le bâtiment dont la cabine couvre cette cellule (null ailleurs).</summary>
    public static BuildingInfo CabinAt(Vector2I c)
    {
        var g = CityGrid.Current;
        if (g == null || !g.In(c.X, c.Y)) return null;
        int id = g.BuildingId[g.Idx(c.X, c.Y, 0)];
        if (id < 0 || !ById.TryGetValue(id, out var b) || b.Cabin.X < 0) return null;
        return c.X >= b.Cabin.X && c.X <= b.Cabin.X + 1 && c.Y >= b.Cabin.Y && c.Y <= b.Cabin.Y + 1 ? b : null;
    }

    public static LiftCar Of(BuildingInfo b) => Active.Find(c => c._b == b);

    private static int Count(BuildingInfo b) => b.Floors + (b.Basement ? 1 : 0);
    private static int StopIndex(BuildingInfo b, int level) => level == B ? 0 : level + (b.Basement ? 1 : 0);
    private static int StopLevel(BuildingInfo b, int i) => b.Basement ? (i == 0 ? B : i - 1) : i;

    /// <summary>La cabine où se tient ce soldat, prête à recevoir un ordre (créée au besoin) ; null si elle est occupée ailleurs.</summary>
    private static LiftCar Board(Soldier s)
    {
        var b = CabinAt(GameConst.ToCell(s.GlobalPosition));
        if (b == null) return null;
        var car = Of(b);
        if (car != null) return car._riders.Contains(s) || (car._level == s.Level && !car.Moving) ? car : null;
        car = new LiftCar { _b = b, _level = s.Level, _target = s.Level, _h = GameConst.Elev(s.Level) };
        car.Build();
        Levels[s.Level].Entities.AddChild(car);
        Active.Add(car);
        return car;
    }

    /// <summary>Bouton de la cabine : un étage de plus (ou de moins) que la destination en cours.</summary>
    public static bool Press(Soldier s, int delta)
    {
        var car = Board(s);
        if (car == null) return false;
        int i = Mathf.Clamp(StopIndex(car._b, car._target) + delta, 0, Count(car._b) - 1);
        return car.SetTarget(StopLevel(car._b, i));
    }

    /// <summary>Destination directe (équipiers qui suivent un trajet calculé).</summary>
    public static bool Go(Soldier s, int level)
    {
        var car = Board(s);
        if (car == null) return false;
        if (level != B && (level < 0 || level >= car._b.Floors) || level == B && !car._b.Basement) return false;
        return car._target == level && car.Busy || car.SetTarget(level);
    }

    /// <summary>Aide à l'écran pour un soldat dans une cabine (null hors cabine).</summary>
    public static string Hint(Soldier s)
    {
        var b = CabinAt(GameConst.ToCell(s.GlobalPosition));
        if (b == null) return null;
        var car = Of(b);
        if (car != null && car.Busy && (car._riders.Contains(s) || car._level == s.Level))
            return car._phase == Phase.Opening ? GameConst.LevelName(car._level)
                : $"Ascenseur > {GameConst.LevelName(car._target)}   (E / A : changer)";
        int i = StopIndex(b, s.Level);
        bool up = i < Count(b) - 1, down = i > 0;
        return up && down ? "Ascenseur   E : monter   A : descendre" : up ? "Ascenseur   E : monter" : down ? "Ascenseur   A : descendre" : "";
    }

    /// <summary>Portes palières tenues fermées : la cabine est en route.</summary>
    public static bool HoldsDoor(Vector2I cell)
    {
        foreach (var car in Active)
            if (car._sealed && cell.Y == car._b.Cabin.Y + 2 && cell.X >= car._b.Cabin.X && cell.X <= car._b.Cabin.X + 1) return true;
        return false;
    }

    private bool SetTarget(int level)
    {
        switch (_phase)
        {
            case Phase.Idle:
            case Phase.Opening:
                if (level == _level) return false;
                _target = level; _phase = Phase.Closing;
                return true;
            case Phase.Closing:
                _target = level;
                if (level == _level) _phase = Phase.Opening;   // on a changé d'avis : les portes se rouvrent
                return true;
            default:
                _target = level;
                return true;
        }
    }

    // ------------------------------------------------------------ nœuds

    private static CanvasItemMaterial _unshaded;
    private static readonly Dictionary<int, ImageTexture> DigitTex = new();
    // Chiffres 3 x 5 (bits de gauche à droite, de haut en bas), puis « P » pour le parking.
    private static readonly ushort[] Font = { 0x7B6F, 0x2C97, 0x73E7, 0x73CF, 0x5BC9, 0x79CF, 0x79EF, 0x7249, 0x7BEF, 0x7BCF, 0x7BE4 };

    private static ImageTexture Digits(int level)
    {
        if (DigitTex.TryGetValue(level, out var t)) return t;
        var img = Image.CreateEmpty(7, 5, false, Image.Format.Rgba8);
        void Glyph(int g, int x0)
        {
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 3; x++)
                    if ((Font[g] >> (14 - (y * 3 + x)) & 1) != 0) img.SetPixel(x0 + x, y, new Color(0.88f, 0.5f, 0.1f));
        }
        if (level == B) Glyph(10, 2);
        else if (level < 10) Glyph(level, 2);
        else { Glyph(level / 10, 0); Glyph(level % 10, 4); }
        return DigitTex[level] = ImageTexture.CreateFromImage(img);
    }

    private Sprite2D Spr(string prop, bool standing)
    {
        var s = new Sprite2D { Texture = SpriteAtlas.Texture, RegionEnabled = true, RegionRect = SpriteAtlas.Region("p_" + prop), Centered = false };
        if (standing) { s.Offset = new Vector2(0, -s.RegionRect.Size.Y); s.Scale = new Vector2(1, GameConst.Up); }
        return s;
    }

    private void Build()
    {
        // Trié juste devant la paroi du fond de la gaine, derrière quiconque se tient dans la cabine.
        Position = new Vector2(_b.Cabin.X * 16, _b.Cabin.Y * 16 + 1.5f);
        _box = new Node2D { Position = new Vector2(0, -1.5f) };
        AddChild(_box);
        _floor = Spr("lift_floor", false);
        _box.AddChild(_floor);
        _back = Spr("lift_back", true);
        _back.Position = new Vector2(0, 1);
        _box.AddChild(_back);
        _digits = new Sprite2D
        {
            Centered = false, Position = new Vector2(23, -20),
            Material = _unshaded ??= new CanvasItemMaterial { LightMode = CanvasItemMaterial.LightModeEnum.Unshaded },
        };
        _back.AddChild(_digits);
        _doorReg = SpriteAtlas.Region("p_lift_door");
        _dl = Spr("lift_door", true); _dr = Spr("lift_door", true);
        _dr.FlipH = true;
        foreach (var d in new[] { _dl, _dr }) { d.ZIndex = 4; d.Position = new Vector2(0, 32); d.Visible = false; _box.AddChild(d); }
        _lamp = new PointLight2D
        {
            Texture = CharacterArt.RadialTex, TextureScale = 110f / 128f, Color = new Color(1f, 0.9f, 0.72f), Energy = 1.35f,
            Position = new Vector2(16, 4), Enabled = false,
        };
        _box.AddChild(_lamp);
        ApplyLevel();
    }

    private void ApplyLevel()
    {
        int mask = GameConst.LightLayer(_level);
        foreach (var s in new[] { _floor, _back, _dl, _dr }) s.LightMask = mask;
        _lamp.RangeItemCullMask = mask;
        _digits.Texture = Digits(_level);
    }

    private bool Inside(Soldier s)
    {
        var c = GameConst.ToCell(s.GlobalPosition);
        return c.X >= _b.Cabin.X && c.X <= _b.Cabin.X + 1 && c.Y >= _b.Cabin.Y && c.Y <= _b.Cabin.Y + 1;
    }

    private bool Occupied()
    {
        foreach (var s in Soldiers) if (s.Alive && s.Level == _level && Inside(s)) return true;
        return false;
    }

    /// <summary>Quelqu'un dans l'embrasure : les portes ne se ferment pas sur lui.</summary>
    private bool Doorway()
    {
        foreach (var s in Soldiers)
        {
            if (!s.Alive || s.Level != _level) continue;
            var p = s.GlobalPosition;
            if (p.X > _b.Cabin.X * 16 - 2 && p.X < _b.Cabin.X * 16 + 34 && p.Y > _b.Cabin.Y * 16 + 27 && p.Y < _b.Cabin.Y * 16 + 52) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ trajet

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        switch (_phase)
        {
            case Phase.Idle:
                _idleT = Occupied() ? 0f : _idleT + dt;
                if (_idleT > 0.6f) { Active.Remove(this); QueueFree(); return; }
                break;
            case Phase.Closing:
                _door = Doorway() ? Mathf.MoveToward(_door, 0.25f, dt * 3f) : Mathf.MoveToward(_door, 1f, dt / 0.8f);
                if (_door >= 1f) Depart();
                break;
            case Phase.Moving:
                Travel(dt);
                break;
            case Phase.Opening:
                _door = Mathf.MoveToward(_door, 0f, dt / 0.6f);
                if (_door <= 0f) { _phase = Phase.Idle; _idleT = 0f; }
                break;
        }
        int w = Mathf.RoundToInt(16f * _door);
        _dl.Visible = _dr.Visible = w > 0;
        if (w > 0)
        {
            // Chaque vantail sort de sa joue : on n'en voit que la partie déjà engagée dans la baie.
            var reg = new Rect2(_doorReg.Position.X + 16 - w, _doorReg.Position.Y, w, _doorReg.Size.Y);
            _dl.RegionRect = reg; _dr.RegionRect = reg;
            _dl.Position = new Vector2(0, 32); _dr.Position = new Vector2(32 - w, 32);
        }
    }

    private void Depart()
    {
        _riders.Clear();
        foreach (var s in Soldiers) if (s.Alive && s.Level == _level && Inside(s)) _riders.Add(s);
        if (_riders.Count == 0) { _phase = Phase.Opening; return; }
        _sealed = true; _v = 0f; _phase = Phase.Moving;
        // En route, la cabine et ses passagers passent devant tout le reste de l'étage : ce sont les paliers qui défilent.
        _box.ZIndex = 18; _lamp.Enabled = true;
        foreach (var s in _riders) { s.Ride = this; s.ZIndex = 20; }
    }

    private void Travel(float dt)
    {
        float goal = GameConst.Elev(_target), dist = Mathf.Abs(goal - _h), dir = Mathf.Sign(goal - _h);
        // Accélération douce, palier de vitesse, freinage anticipé : v² = 2·a·d à l'approche.
        float want = dir * Mathf.Clamp(Mathf.Sqrt(36f * dist), 4f, CruiseSpeed);
        _v = Mathf.MoveToward(_v, want, 26f * dt);
        _h += _v * dt;
        bool arrived = dist < 0.01f || ((goal - _h) * dir <= 0f && Mathf.Abs(_v) < 12f);
        if (arrived) _h = goal;

        int best = _level; float bd = float.MaxValue;
        for (int i = 0; i < Count(_b); i++)
        {
            int l = StopLevel(_b, i);
            float d = Mathf.Abs(GameConst.Elev(l) - _h);
            if (d < bd) { bd = d; best = l; }
        }
        if (best != _level)
        {
            _level = best;
            Reparent(Levels[_level].Entities, false);
            ApplyLevel();
            foreach (var s in _riders) s.SetLevel(_level);
        }
        float lift = _h - GameConst.Elev(_level);
        _box.Position = new Vector2(0, -1.5f - Mathf.Round(lift) * GameConst.Up);
        foreach (var s in _riders) s.StairLift = lift;
        if (!arrived) return;

        _v = 0f; _sealed = false; _phase = Phase.Opening;
        _box.ZIndex = 0; _lamp.Enabled = false;
        foreach (var s in _riders) { s.Ride = null; s.ZIndex = 0; s.StairLift = 0f; }
        _riders.Clear();
        Fx?.FloatText(new Vector2(_b.Cabin.X * 16 + 16, _b.Cabin.Y * 16 - 22), GameConst.LevelName(_level), new Color(1f, 0.8f, 0.4f));
    }
}
