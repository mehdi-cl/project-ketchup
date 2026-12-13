using System.Collections.Generic;
using Godot;
using Ketchup.Art;
using Ketchup.Horde;
using Ketchup.World;

namespace Ketchup.Gameplay;

/// <summary>
/// Soldat de l'escouade : déplacement A* multi-étages + MoveAndSlide, visée fluide (curseur si sélectionné, sinon menace
/// la plus proche), tir automatique haute cadence avec détection via le Spatial Hash de la horde, chargeurs / rechargement,
/// recul, lampe torche à cône (PointLight2D avec ombres) et flash de tir. Change d'étage aux escaliers.
/// </summary>
public partial class Soldier : CharacterBody2D
{
    [Export] public int Index;
    [Export] public string SoldierName = "Soldat";
    [Export] public float MoveSpeed = 64f;
    /// <summary>Caractéristiques d'une arme.</summary>
    public readonly struct WeaponStats
    {
        public readonly string Name;
        public readonly int MagSize, StartReserve;
        public readonly float Interval, Damage, Range, Noise, Reload, Spread, Heat, Shake;
        public WeaponStats(string name, int mag, int reserve, float interval, float dmg, float range, float noise, float reload, float spread, float heat, float shake)
        {
            Name = name; MagSize = mag; StartReserve = reserve; Interval = interval; Damage = dmg; Range = range;
            Noise = noise; Reload = reload; Spread = spread; Heat = heat; Shake = shake;
        }
    }

    /// <summary>0 : fusil d'assaut (bruyant : ameute la horde à 340 px). 1 : pistolet silencieux (45 px).</summary>
    public static readonly WeaponStats[] Weapons =
    {
        new("Fusil d'assaut", 30, 120, 0.085f, 34f, 235f, 340f, 2.2f, 1.2f, 0.8f, 0.35f),
        new("Pistolet silencieux", 15, 75, 0.24f, 42f, 190f, 45f, 1.5f, 1.6f, 1.6f, 0.12f),
    };

    public float Hp = 100f, MaxHp = 100f;
    /// <summary>Arme en main (index dans <see cref="Weapons"/>).</summary>
    public int Weapon { get; private set; }
    public WeaponStats Gun => Weapons[Weapon];
    private readonly int[] _mags = { 30, 15 }, _reserves = { 120, 75 };
    public int Mag { get => _mags[Weapon]; set => _mags[Weapon] = value; }
    public int Reserve { get => _reserves[Weapon]; set => _reserves[Weapon] = value; }
    public int MagSize => Gun.MagSize;
    public float Range => Gun.Range;
    public float ReloadTime => Gun.Reload;
    public int Level { get; private set; }
    public bool Selected;
    /// <summary>Soldat piloté directement (ZQSD + souris).</summary>
    public bool IsPlayer;
    /// <summary>Équipier : suit le joueur en formation tant qu'aucun ordre ne l'a envoyé ailleurs.</summary>
    public bool FollowPlayer = true;
    public bool Alive => Hp > 0f;
    public bool Reloading => _reloadT > 0f;
    public float ReloadProgress => Reloading ? 1f - _reloadT / ReloadTime : 1f;
    public float AimAngle { get; private set; } = Mathf.Pi / 2;
    public Vector2 AimDir => Vector2.FromAngle(AimAngle);
    public bool IsMoving => _pathIdx < _path.Count;
    public Vector2 MoveTarget { get; private set; }

    // Fourni par Main
    public HordeManager Horde;
    public FxLayer Fx;
    public SquadController Squad;
    public CameraController Cam;
    public DecalLayer[] Decals;
    public LevelLayer[] Levels;
    public SoldierPathfinder Pathfinder;

    private Sprite2D _body;
    private PointLight2D _flash, _muzzle;
    private readonly List<Vector3I> _path = new();
    private int _pathIdx;
    private float _fireCd, _reloadT, _heat, _scanT, _noiseT, _muzzleT, _hurtT, _animT, _lootT, _stairT;
    private int _target = -1;
    private float _desiredAim;
    private float _followT;
    private Vector3I _followGoal = new(int.MinValue, 0, 0);

    private static CityGrid G => CityGrid.Current;

    /// <summary>Position logique sur la grille. Les calques d'étage sont décalés à l'écran selon leur altitude (voir Main) :
    /// la position « globale » du moteur ne vaut donc que pour l'étage regardé ; tout le jeu raisonne avec celle-ci.</summary>
    public new Vector2 GlobalPosition { get => Position; set => Position = value; }

    public override void _Ready()
    {
        _desiredAim = AimAngle;
        CollisionLayer = GameConst.PhysSoldier;
        MotionMode = MotionModeEnum.Floating;

        _body = GetNode<Sprite2D>("Body");
        _body.Texture = CharacterArt.SoldierAtlas;
        _body.Hframes = CharacterArt.SoldierCols;
        _body.Vframes = CharacterArt.SoldierRows;
        _body.Centered = false;
        _body.Scale = new Vector2(1, GameConst.Up);
        _body.Offset = new Vector2(-CharacterArt.CellW / 2f, -CharacterArt.FeetY);

        _flash = GetNode<PointLight2D>("Flashlight");
        _flash.Texture = CharacterArt.FlashlightTex;
        _flash.TextureScale = Range / 256f;
        _flash.Color = new Color(1f, 0.94f, 0.8f);
        _flash.Energy = 1.25f;
        _flash.ShadowEnabled = true;
        _flash.ShadowFilter = Light2D.ShadowFilterEnum.Pcf5;
        _flash.ShadowFilterSmooth = 1.2f;
        _flash.ShadowColor = new Color(0, 0, 0, 1);

        _muzzle = GetNode<PointLight2D>("MuzzleFlash");
        _muzzle.Texture = CharacterArt.RadialTex;
        _muzzle.TextureScale = 0.75f;
        _muzzle.Color = new Color(1f, 0.72f, 0.35f);
        _muzzle.Energy = 0f;
        _muzzle.ShadowEnabled = true;
        _muzzle.ShadowFilter = Light2D.ShadowFilterEnum.Pcf5;
        _muzzle.Enabled = false;
        ApplyLevelMasks();
    }

    /// <summary>Masques de collision/lumière de l'étage courant. La lampe éclaire aussi les étages inférieurs (vue par les fenêtres),
    /// mais seuls les occluders de l'étage du soldat projettent des ombres.</summary>
    private void ApplyLevelMasks()
    {
        CollisionMask = GameConst.PhysLevel(Level);
        int own = GameConst.LightLayer(Level);
        int below = own | GameConst.LightLayer(0); // son étage, et la rue vue par les fenêtres
        LightMask = own;
        if (_body != null) _body.LightMask = own;
        foreach (var l in new[] { _flash, _muzzle })
        {
            if (l == null) continue;
            l.RangeItemCullMask = below;
            l.ShadowItemCullMask = own;
        }
    }

    public void SetLevel(int level)
    {
        if (level == Level && GetParent() == Levels?[level].Entities) return;
        Level = level;
        if (Levels != null)
        {
            var parent = Levels[level].Entities;
            if (GetParent() != parent) Reparent(parent, false);
        }
        ApplyLevelMasks();
    }

    // ------------------------------------------------------------ ordres

    public void MoveTo(Vector2I cell, int level)
    {
        _followGoal = new Vector3I(cell.X, cell.Y, level);
        _path.Clear();
        _pathIdx = 0;
        var from = GameConst.ToCell(GlobalPosition);
        Pathfinder.FindPath(new Vector3I(from.X, from.Y, Level), new Vector3I(cell.X, cell.Y, level), _path);
        if (_path.Count > 0 && _path[0] == new Vector3I(from.X, from.Y, Level)) _pathIdx = 1;
        MoveTarget = GameConst.CellCenter(cell);
    }

    public void Stop() { _path.Clear(); _pathIdx = 0; }

    public void StartReload()
    {
        if (!Alive || Reloading || Reserve <= 0 || Mag >= MagSize) return;
        _reloadT = ReloadTime;
        Fx?.FloatText(GlobalPosition + new Vector2(0, -34), "Rechargement", new Color(1f, 0.85f, 0.4f));
    }

    public void TakeDamage(float dmg)
    {
        if (!Alive) return;
        Hp -= dmg;
        _hurtT = 0.15f;
        if (GD.Randf() < 0.5f) Decals?[Level].Blood(GlobalPosition + new Vector2(GD.Randf() * 8 - 4, GD.Randf() * 6 - 3));
        Cam?.Shake(1.5f);
        if (Hp <= 0f) Die();
    }

    public void Heal(float amount) { if (Alive) Hp = Mathf.Min(MaxHp, Hp + amount); }

    private void Die()
    {
        Hp = 0;
        Selected = false;
        _path.Clear();
        _flash.Enabled = false;
        _muzzle.Enabled = false;
        _body.Frame = 2 * CharacterArt.SoldierCols + 5;
        _body.FlipH = false;
        CollisionLayer = 0;
        Decals?[Level].Blood(GlobalPosition, true);
        Fx?.FloatText(GlobalPosition + new Vector2(0, -34), $"{SoldierName} est tombé", new Color(1f, 0.3f, 0.3f));
    }

    // ------------------------------------------------------------ boucle

    public override void _PhysicsProcess(double delta)
    {
        if (!Alive || Horde == null) return;
        float dt = (float)delta;
        _fireCd -= dt; _scanT -= dt; _noiseT -= dt; _hurtT -= dt; _lootT -= dt;
        _heat = Mathf.Max(0f, _heat - dt * Mathf.DegToRad(12f));

        if (Ride != null)
        {
            // Dans la cabine en marche : on peut viser et tirer, pas se déplacer. La hauteur est donnée par la cabine.
            if (IsPlayer) { UpdatePlayerAim(dt); UpdatePlayerCombat(dt); } else { UpdateAim(dt); UpdateCombat(dt); }
            Velocity = Vector2.Zero;
            UpdateVisual(dt);
            return;
        }
        if (IsPlayer)
        {
            UpdatePlayerAim(dt);
            UpdatePlayerCombat(dt);
            UpdatePlayerMovement();
        }
        else
        {
            UpdateAim(dt);
            UpdateCombat(dt);
            UpdateFollow(dt);
            UpdateMovement(dt);
        }
        UpdateStairs();
        UpdateVisual(dt);
        if (_lootT <= 0) { _lootT = 0.2f; PickLoot(); }
    }

    private void UpdateAim(float dt)
    {
        var p = GlobalPosition;
            int t = Horde.IsValid(_target) ? _target : (_scanT <= 0 ? Horde.FindTarget(p, AimDir, Range, -1f, true, Level) : -1);
            if (t >= 0) _desiredAim = (Horde.ZombiePos(t) - p).Angle();
            else if (IsMoving && Velocity.LengthSquared() > 4f) _desiredAim = Velocity.Angle();
        AimAngle = Mathf.RotateToward(AimAngle, _desiredAim, dt * 7.5f);
        _flash.Rotation = AimAngle;
    }

    /// <summary>Avance le rechargement ; vrai tant qu'il est en cours.</summary>
    private bool TickReload(float dt)
    {
        if (!Reloading) return false;
        _reloadT -= dt;
        if (_reloadT <= 0)
        {
            int take = Mathf.Min(MagSize - Mag, Reserve);
            Mag += take; Reserve -= take;
        }
        return true;
    }

    private void UpdateCombat(float dt)
    {
        if (TickReload(dt)) return;
        if (Mag <= 0) { StartReload(); return; }
        if (_scanT <= 0)
        {
            _scanT = 0.07f;
            // Discipline de tir : un équipier ne tire que si le joueur a ouvert le feu (feu à volonté quelques secondes)
            // ou en légitime défense contre un zombie trop proche.
            int close = Horde.FindTarget(GlobalPosition, AimDir, CloseRange, -1f, true, Level);
            if (close >= 0) _target = close;
            else if (Squad != null && Squad.WeaponsFree) _target = Horde.FindTarget(GlobalPosition, AimDir, Range, Mathf.Cos(Mathf.DegToRad(20f)), true, Level);
            else _target = -1;
        }
        if (_target >= 0 && _fireCd <= 0 && Horde.IsValid(_target))
        {
            // On ne tire que lorsque l'arme est à peu près alignée sur la cible.
            var to = Horde.ZombiePos(_target) - GlobalPosition;
            if (Mathf.Abs(Mathf.AngleDifference(AimAngle, to.Angle())) < Mathf.DegToRad(12f)) Fire();
        }
    }

    /// <summary>Distance de légitime défense : en deçà, un équipier tire même sans ordre.</summary>
    public const float CloseRange = 170f;

    /// <summary>Change d'arme (fusil / pistolet silencieux) ; court délai avant de pouvoir tirer.</summary>
    public void SetWeapon(int w)
    {
        if (w == Weapon || w < 0 || w >= Weapons.Length) return;
        Weapon = w;
        _reloadT = 0f;
        _fireCd = 0.35f;
        _target = -1;
        if (_flash != null) _flash.TextureScale = Range / 256f;
        if (IsPlayer) Fx?.FloatText(GlobalPosition + new Vector2(0, -34), Gun.Name, new Color(0.85f, 0.9f, 1f));
    }

    private void Fire()
    {
        var gun = Gun;
        _fireCd = gun.Interval;
        Mag--;
        float spread = Mathf.DegToRad(gun.Spread) + _heat;
        float ang = AimAngle + (GD.Randf() * 2f - 1f) * spread;
        _heat = Mathf.Min(_heat + Mathf.DegToRad(gun.Heat), Mathf.DegToRad(7f)); // recul
        var dir = Vector2.FromAngle(ang);
        var from = GlobalPosition + dir * 6f;
        bool hit = Horde.Raycast(from, dir, Range + 20f, Level, out int idx, out float dist, out _);
        var end = from + dir * dist;
        if (hit) Horde.DamageZombie(idx, gun.Damage * (GD.Randf() < 0.12f ? 3f : 1f), dir); // 12 % : tir à la tête
        else Fx?.Spark(end + new Vector2(0, -12));
        bool silenced = Weapon == 1;
        if (!silenced)
        {
            Fx?.Tracer(from + new Vector2(0, -16) + dir * 4f, end + new Vector2(0, -12));
            Fx?.MuzzleFlash(from + new Vector2(0, -16) + dir * 5f, ang);
        }
        _muzzleT = 0.05f;
        _muzzle.Enabled = true;
        _muzzle.Energy = silenced ? 0.5f : 2.4f;
        _muzzle.Position = new Vector2(0, -2) + dir * 10f;
        if (IsPlayer) { Cam?.Shake(gun.Shake); Squad?.NotifyPlayerShot(); }
        // Bruit : le fusil ameute la horde de loin, le silencieux seulement les zombies tout proches.
        if (silenced) Horde.MakeNoise(GlobalPosition, gun.Noise, Level);
        else if (_noiseT <= 0) { _noiseT = 0.3f; Horde.MakeNoise(GlobalPosition, gun.Noise, Level); }
        if (Mag == 0) StartReload();
    }

    // ------------------------------------------------------------ soldat piloté (ZQSD + souris)

    private void UpdatePlayerAim(float dt)
    {
        var p = GlobalPosition + new Vector2(0, -8);
        var m = Squad.WorldMouse;
        if (m.DistanceTo(p) > 4f) _desiredAim = (m - p).Angle();
        AimAngle = Mathf.RotateToward(AimAngle, _desiredAim, dt * 22f);
        _flash.Rotation = AimAngle;
    }

    private void UpdatePlayerCombat(float dt)
    {
        if (TickReload(dt)) return;
        if (!Squad.FireHeld || _fireCd > 0) return;
        if (Mag > 0) Fire();
        else { _fireCd = 0.3f; StartReload(); }
    }

    private void UpdatePlayerMovement()
    {
        var dir = Vector2.Zero;
        // Touches physiques : ZQSD sur AZERTY = WASD sur QWERTY.
        if (Input.IsPhysicalKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) dir.Y -= 1;
        if (Input.IsPhysicalKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) dir.Y += 1;
        if (Input.IsPhysicalKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) dir.X -= 1;
        if (Input.IsPhysicalKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) dir.X += 1;
        if (dir != Vector2.Zero) { _path.Clear(); _pathIdx = 0; }
        float speed = Reloading ? MoveSpeed * 0.8f : MoveSpeed;
        if (StairLift != 0) speed *= 0.65f; // on ne court pas dans un escalier
        Velocity = dir == Vector2.Zero ? Vector2.Zero : dir.Normalized() * speed;
        MoveAndSlide();
    }

    /// <summary>Hauteur gagnée sur la volée en cours, en pixels, par rapport au plancher de son étage (négative quand il
    /// est encore sous le palier d'arrivée). Sert à dessiner le soldat à sa vraie hauteur et à faire suivre la vue.</summary>
    public float StairLift { get; set; }

    /// <summary>Cabine d'ascenseur en marche qui transporte ce soldat (null sinon).</summary>
    public LiftCar Ride;

    /// <summary>
    /// Escalier gravi à pied : la position le long de la volée donne la hauteur. À mi-volée le soldat passe à l'étage
    /// voisin (même endroit du plan) ; la hauteur dessinée, elle, reste continue.
    /// </summary>
    private void UpdateStairs()
    {
        var c = GameConst.ToCell(GlobalPosition);
        if (!G.In(c.X, c.Y, Level)) { StairLift = 0; return; }
        byte f = G.Flight[G.Idx(c.X, c.Y, Level)];
        if (f == 0) { StairLift = Mathf.MoveToward(StairLift, 0, 3f); return; }
        // Étendue de la volée (2 cellules) ou de la rampe (davantage) : les cellules contiguës de même code, du nord au sud.
        // Les rampes peuvent aussi courir d'est en ouest (codes 5 à 8).
        bool horiz = f >= 5;
        int sx = horiz ? 1 : 0, sy = horiz ? 0 : 1, lo = 0, hi = 0;
        while (hi - lo < 16 && G.In(c.X + sx * (lo - 1), c.Y + sy * (lo - 1), Level) && G.Flight[G.Idx(c.X + sx * (lo - 1), c.Y + sy * (lo - 1), Level)] == f) lo--;
        while (hi - lo < 16 && G.In(c.X + sx * (hi + 1), c.Y + sy * (hi + 1), Level) && G.Flight[G.Idx(c.X + sx * (hi + 1), c.Y + sy * (hi + 1), Level)] == f) hi++;
        float pos = horiz ? GlobalPosition.X - (c.X + lo) * GameConst.Tile : GlobalPosition.Y - (c.Y + lo) * GameConst.Tile;
        float s = Mathf.Clamp(pos / ((hi - lo + 1f) * GameConst.Tile), 0f, 1f);
        float t = f is 1 or 3 or 6 or 8 ? 1f - s : s;          // 0 au pied de la volée, 1 en haut
        bool up = f is 1 or 2 or 5 or 6;
        int above = GameConst.Above(Level), below = GameConst.Below(Level);
        if ((up ? above : below) < 0) { StairLift = 0; return; }
        float storey = up ? GameConst.Elev(above) - GameConst.Elev(Level) : GameConst.Elev(Level) - GameConst.Elev(below);
        if (up && t > 0.56f) { SetLevel(above); up = false; Announce(); }
        else if (!up && t < 0.44f) { SetLevel(below); up = true; Announce(); }
        StairLift = up ? t * storey : -(1f - t) * storey;
    }

    private void Announce()
    {
        if (IsPlayer) Fx?.FloatText(GlobalPosition + new Vector2(0, -34), GameConst.LevelName(Level), new Color(0.8f, 0.9f, 1f));
    }

    /// <summary>Monte (ou descend) si le soldat se tient sur un escalier d'appoint (une seule case, sans volée).</summary>
    public bool UseStairs(bool up)
    {
        var c = GameConst.ToCell(GlobalPosition);
        if (G.Flight[G.Idx(c.X, c.Y, Level)] != 0) return false;
        if (LiftCar.CabinAt(c) != null) { _path.Clear(); _pathIdx = 0; return LiftCar.Press(this, up ? 1 : -1); } // ascenseur : un vrai trajet
        int target = up ? GameConst.Above(Level) : GameConst.Below(Level);
        bool ok = up ? G.HasStairUp(c.X, c.Y, Level) : G.HasStairDown(c.X, c.Y, Level);
        if (!ok || target < 0) return false;
        _path.Clear(); _pathIdx = 0;
        SetLevel(target);
        Fx?.FloatText(GlobalPosition + new Vector2(0, -34), GameConst.LevelName(target), new Color(0.8f, 0.9f, 1f));
        return true;
    }

    /// <summary>Texte d'aide contextuel quand le soldat est sur un escalier ("" sinon).</summary>
    public string StairHint()
    {
        var c = GameConst.ToCell(GlobalPosition);
        if (G.Flight[G.Idx(c.X, c.Y, Level)] != 0) return "";
        var lift = LiftCar.Hint(this);
        if (lift != null) return lift;
        bool up = G.HasStairUp(c.X, c.Y, Level), down = G.HasStairDown(c.X, c.Y, Level);
        if (up && down) return "E : monter   A : descendre";
        if (up) return "E : monter";
        if (down) return "A : descendre";
        return "";
    }

    // ------------------------------------------------------------ équipier : suivre le joueur

    private void UpdateFollow(float dt)
    {
        var pl = Squad?.Player;
        if (!FollowPlayer || pl == null || pl == this || !pl.Alive) return;
        _followT -= dt;
        if (_followT > 0) return;
        _followT = 0.3f;
        var goal = Squad.FollowCell(this);
        var here = GameConst.ToCell(GlobalPosition);
        if (goal.Z == Level && goal.X == here.X && goal.Y == here.Y) { _followGoal = goal; return; }
        // Pas de recalcul pour un glissement d'une case pendant le trajet (le joueur bouge en continu).
        if (IsMoving && goal.Z == _followGoal.Z && Mathf.Abs(goal.X - _followGoal.X) <= 1 && Mathf.Abs(goal.Y - _followGoal.Y) <= 1) return;
        _followGoal = goal;
        MoveTo(new Vector2I(goal.X, goal.Y), goal.Z);
    }

    private void UpdateMovement(float dt)
    {
        Vector2 vel = Vector2.Zero;
        if (_pathIdx < _path.Count)
        {
            var wp3 = _path[_pathIdx];
            var wp = GameConst.CellCenter(wp3.X, wp3.Y);
            var to = wp - GlobalPosition;
            // Volée d'escalier : on marche simplement vers le point suivant, le changement d'étage se fait en chemin.
            bool flight = G.Flight[G.Idx(wp3.X, wp3.Y, wp3.Z)] != 0;
            if (wp3.Z != Level && !flight)
            {
                // Escalier : on se place sur la marche, petite pause, puis changement d'étage.
                if (to.Length() > 2f) vel = to.Normalized() * MoveSpeed * 0.7f;
                else if (LiftCar.CabinAt(new Vector2I(wp3.X, wp3.Y)) != null)
                {
                    // Ascenseur : on demande l'étage où le trajet quitte la cabine, puis on se laisse porter.
                    int j = _pathIdx;
                    while (j + 1 < _path.Count && _path[j + 1].X == wp3.X && _path[j + 1].Y == wp3.Y) j++;
                    if (_path[j].Z == Level) _pathIdx = j + 1; else LiftCar.Go(this, _path[j].Z);
                }
                else
                {
                    _stairT += dt;
                    if (_stairT > 0.45f) { _stairT = 0; SetLevel(wp3.Z); _pathIdx++; }
                }
            }
            else
            {
                bool last = _pathIdx == _path.Count - 1;
                if (to.Length() < (last ? 2f : 5f)) _pathIdx++;
                else vel = to.Normalized() * MoveSpeed * (StairLift != 0 ? 0.65f : 1f);
            }
            if (_pathIdx >= _path.Count) _path.Clear();
        }
        if (Squad != null) // légère séparation entre équipiers du même étage
            foreach (var o in Squad.Soldiers)
            {
                if (o == this || !o.Alive || o.Level != Level) continue;
                var d = GlobalPosition - o.GlobalPosition;
                float l = d.Length();
                if (l < 9f && l > 0.01f) vel += d / l * (9f - l) * 6f;
            }
        Velocity = vel;
        MoveAndSlide();
    }

    private void UpdateVisual(float dt)
    {
        _animT += dt;
        int oct = Mathf.PosMod(Mathf.RoundToInt(AimAngle / (Mathf.Pi / 4)), 8);
        // octants : 0 E, 1 SE, 2 S, 3 SO, 4 O, 5 NO, 6 N, 7 NE  -> lignes atlas : 0 S, 1 SE, 2 E, 3 NE, 4 N
        int row = oct switch { 0 => 2, 1 => 1, 2 => 0, 3 => 1, 4 => 2, 5 => 3, 6 => 4, _ => 3 };
        bool moving = Velocity.LengthSquared() > 25f;
        _body.Frame = (row + Weapon * 5) * CharacterArt.SoldierCols + (moving ? 1 + ((int)(_animT * 9f) & 3) : 0);
        _body.FlipH = oct is 3 or 4 or 5;
        _body.Position = new Vector2(0, -Mathf.Round(StairLift) * GameConst.Up);
        _body.Modulate = _hurtT > 0 ? new Color(1f, 0.45f, 0.45f) : Colors.White;
        if (_muzzleT > 0)
        {
            _muzzleT -= dt;
            if (_muzzleT <= 0) { _muzzle.Enabled = false; _muzzle.Energy = 0; }
        }
    }

    private void PickLoot()
    {
        foreach (var l in G.Loot)
        {
            if (l.Taken || l.Level != Level) continue;
            var c = GameConst.CellCenter(l.Cell);
            if (c.DistanceSquaredTo(GlobalPosition) > 15f * 15f) continue;
            l.Taken = true;
            l.Sprite?.QueueFree();
            switch (l.Type)
            {
                case LootType.Ammo:
                    Reserve += 90;
                    Fx?.FloatText(c + new Vector2(0, -20), "+90 munitions", new Color(1f, 0.85f, 0.3f));
                    break;
                case LootType.Materials:
                    if (Squad != null) Squad.Materials += 12;
                    Fx?.FloatText(c + new Vector2(0, -20), "+12 matériaux", new Color(0.8f, 0.6f, 0.35f));
                    break;
                case LootType.Medkit:
                    Heal(60f);
                    Fx?.FloatText(c + new Vector2(0, -20), "+60 PV", new Color(0.5f, 1f, 0.5f));
                    break;
            }
        }
    }
}
