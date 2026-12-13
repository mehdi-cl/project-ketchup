using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Segment de mur, porte, fenêtre, grillage ou barricade occupant une cellule.
/// Possède des PV et 3 états visuels (intact / endommagé / détruit), un <see cref="LightOccluder2D"/>
/// activé selon l'état, et notifie la <see cref="CityGrid"/> (collision, A*, Flow Field, minimap) à chaque changement.
/// Nœud = Sprite2D enfant du conteneur Y-Sort ; origine au bas de la cellule.
/// </summary>
public partial class DestructibleStructure : Sprite2D
{
    public StructKind Kind;
    public WallMat Mat;
    public StructVariant Variant;
    public StructState State;
    public Vector2I Cell;
    public int Level;
    public bool Exterior;
    public bool IsOpen;
    public float Hp, MaxHp;
    public float PlankHp;
    public const float PlankMaxHp = 260f;

    public bool Boarded => PlankHp > 0f;

    private LightOccluder2D[] _occ = new LightOccluder2D[2];
    private Sprite2D _planks;
    private int _orient; // 0 = mur E-O (face visible), 1 = mur N-S
    private float _shake;

    private static OccluderPolygon2D _full, _partial;
    private static readonly OccluderPolygon2D[][] _thin = new OccluderPolygon2D[32][];

    /// <summary>Forme de cloison fine (masque N=1 E=2 S=4 O=8) ou -1 pour un bloc plein (barricades).</summary>
    public int ShapeMask { get; private set; } = -1;

    /// <summary>
    /// Occulteurs d'une cloison (lignes de 1 px dans l'axe du mur) :
    ///  - partie debout (mur E-O) : ligne remontée de WallHeight, au sommet de la face, pour que la face sud éclairée
    ///    depuis la rue ne soit pas dans sa propre ombre ;
    ///  - partie à plat (mur N-S) : ligne sur l'empreinte, reliée à la ligne haute aux jonctions.
    /// </summary>
    private static OccluderPolygon2D[] ThinOccluders(int mask, int level)
    {
        int slot = mask + (level == 0 ? 16 : 0);
        if (_thin[slot] != null) return _thin[slot];
        float a = 7.5f, b = 8.5f, wh = GameConst.WallH(level);
        bool n = (mask & 1) != 0, e = (mask & 2) != 0, s = (mask & 4) != 0, w = (mask & 8) != 0;
        var rects = new System.Collections.Generic.List<Rect2>();
        if (StructureArt.StandsUp(mask))
        {
            rects.Add(new Rect2(w ? 0 : a, a - wh, (e ? 16 : b) - (w ? 0 : a), 1));
            if (s) rects.Add(new Rect2(a, a - wh, 1, 16 - (a - wh)));
        }
        else rects.Add(new Rect2(a, n ? 0 : a, 1, (s ? 16 : b) - (n ? 0 : a)));
        var res = new OccluderPolygon2D[rects.Count];
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            float x0 = r.Position.X - 8, y0 = r.Position.Y - 16, x1 = r.End.X - 8, y1 = r.End.Y - 16;
            res[i] = new OccluderPolygon2D
            {
                Polygon = new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) },
                CullMode = OccluderPolygon2D.CullModeEnum.Disabled,
            };
        }
        return _thin[slot] = res;
    }

    private static CityGrid G => CityGrid.Current;

    public static DestructibleStructure Create(Vector2I cell, int level, StructKind kind, WallMat mat, StructVariant variant, bool exterior)
    {
        var s = new DestructibleStructure
        {
            Kind = kind, Mat = mat, Variant = variant, Cell = cell, Level = level, Exterior = exterior,
            LightMask = GameConst.LightLayer(level),
            Texture = SpriteAtlas.Texture,
            RegionEnabled = true,
            Centered = false,
            Offset = new Vector2(-8, -16 - GameConst.WallH(level)),
            Position = new Vector2(cell.X * GameConst.Tile + 8, (cell.Y + 1) * GameConst.Tile),
            Scale = new Vector2(1, GameConst.Up),
        };
        s.MaxHp = s.Hp = BaseHp(kind, mat, variant, exterior);
        s.Name = $"{kind}_{cell.X}_{cell.Y}_L{level}";
        return s;
    }

    public static float BaseHp(StructKind k, WallMat m, StructVariant v, bool ext) => k switch
    {
        StructKind.Wall => m switch { WallMat.Brick => ext ? 1300 : 700, WallMat.Concrete => 1600, WallMat.Office => 900, _ => 600 },
        StructKind.Door => v == StructVariant.ExitDoor ? 450 : 320,
        StructKind.Window => 50,
        StructKind.Fence => 90,
        StructKind.Bars => 1e9f,
        StructKind.WoodBarricade => 520,
        StructKind.Sandbags => 950,
        StructKind.BarbedWire => 200,
        _ => 100,
    };

    public override void _Ready()
    {
        _full ??= new OccluderPolygon2D
        {
            Polygon = new[] { new Vector2(-8, -16), new Vector2(8, -16), new Vector2(8, 0), new Vector2(-8, 0) },
            CullMode = OccluderPolygon2D.CullModeEnum.Disabled,
        };
        _partial ??= new OccluderPolygon2D
        {
            Polygon = new[] { new Vector2(-8, -11), new Vector2(1, -11), new Vector2(1, -5), new Vector2(-8, -5) },
            CullMode = OccluderPolygon2D.CullModeEnum.Disabled,
        };
        RefreshVisual();
    }

    public override void _Process(double delta)
    {
        // Petit tremblement quand la structure encaisse des coups (désactivé au repos).
        if (_shake <= 0f) { SetProcess(false); Offset = new Vector2(-8, _offY); return; }
        _shake -= (float)delta;
        Offset = new Vector2(-8 + (GD.Randf() - 0.5f) * 1.6f, _offY);
    }

    // ------------------------------------------------------------ propriétés de passage

    public bool BlocksZombies => State != StructState.Destroyed && !(Kind == StructKind.Door && IsOpen && !Boarded);

    public bool BlocksSoldiers
    {
        get
        {
            if (State == StructState.Destroyed) return Kind == StructKind.Bars;
            if (Kind == StructKind.Door) return !IsOpen || Boarded;
            return true;
        }
    }

    public bool BlocksBullets
    {
        get
        {
            if (State == StructState.Destroyed) return false;
            return Kind switch
            {
                StructKind.Wall => true,
                StructKind.Door => !IsOpen || Boarded,
                StructKind.Window => Boarded,
                StructKind.WoodBarricade => true,
                _ => false,
            };
        }
    }

    public bool BlocksLight
    {
        get
        {
            if (Boarded) return true;
            if (State == StructState.Destroyed) return false;
            return Kind switch
            {
                StructKind.Wall => true,
                StructKind.Door => !IsOpen,
                StructKind.Window => false, // le verre laisse passer la lumière : lampes et torches éclairent à travers les fenêtres
                StructKind.WoodBarricade => true,
                _ => false,                  // sacs de sable, barbelés, grillages, barreaux
            };
        }
    }

    /// <summary>Coût d'entrée pour le Flow Field des zombies (multiplié par 10/14 par pas).</summary>
    public byte ZombieCost
    {
        get
        {
            if (State == StructState.Destroyed) return Kind == StructKind.Window ? (byte)3 : (byte)2;
            int plank = Boarded ? 12 : 0;
            int c = Kind switch
            {
                StructKind.Wall => Exterior ? (State == StructState.Damaged ? 28 : 45) : (State == StructState.Damaged ? 18 : 30),
                StructKind.Door => IsOpen && !Boarded ? 1 : 9,
                StructKind.Window => 8,
                StructKind.Fence => 6,
                StructKind.Bars => 255,
                StructKind.WoodBarricade => 26,
                StructKind.Sandbags => 38,
                StructKind.BarbedWire => 14,
                _ => 10,
            };
            return (byte)Mathf.Min(254, c + plank);
        }
    }

    // ------------------------------------------------------------ actions

    /// <summary>Inflige des dégâts ; les planches clouées encaissent en premier. Retourne vrai si l'état a changé.</summary>
    public bool ApplyDamage(float amount)
    {
        if (Kind == StructKind.Bars || State == StructState.Destroyed && !Boarded) return false;
        _shake = 0.15f;
        SetProcess(true);
        if (Boarded)
        {
            float before = PlankHp;
            PlankHp -= amount;
            bool crossed = before > PlankMaxHp * 0.5f && PlankHp <= PlankMaxHp * 0.5f;
            if (PlankHp <= 0f) { PlankHp = 0f; Changed(); return true; }
            if (crossed) RefreshVisual();
            return false;
        }
        Hp -= amount;
        var newState = Hp <= 0 ? StructState.Destroyed : Hp <= MaxHp * 0.5f ? StructState.Damaged : StructState.Intact;
        if (newState == State) return false;
        State = newState;
        if (State == StructState.Destroyed) { Hp = 0; IsOpen = false; }
        Changed();
        return true;
    }

    public void SetOpen(bool open)
    {
        if (Kind != StructKind.Door || State == StructState.Destroyed || Boarded || IsOpen == open) return;
        IsOpen = open;
        Changed(structuralForNeighbours: false);
    }

    /// <summary>Cloue des planches (fenêtre ou porte fermée non détruite).</summary>
    public bool CanBoard => (Kind == StructKind.Window || Kind == StructKind.Door) && !Boarded &&
                            !(Kind == StructKind.Door && State == StructState.Destroyed);

    public void AddPlanks()
    {
        if (!CanBoard) return;
        IsOpen = false;
        PlankHp = PlankMaxHp;
        Changed();
    }

    private void Changed(bool structuralForNeighbours = true)
    {
        RefreshVisual();
        G.NotifyCellChanged(Cell.X, Cell.Y, Level);
        if (structuralForNeighbours)
            foreach (var d in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
                G.StructAt(Cell.X + d.X, Cell.Y + d.Y, Level)?.RefreshVisual();
    }

    // ------------------------------------------------------------ visuel

    /// <summary>Calcule la forme de la cloison sans rien créer de visuel : suffit à la simulation (horde, tirs, chemins)
    /// tant que l'étage n'est pas chargé dans la scène.</summary>
    public void InitShape()
    {
        var g = G;
        int x = Cell.X, y = Cell.Y, l = Level;
        bool wn = g.IsWallLike(x, y - 1, l), we = g.IsWallLike(x + 1, y, l), ws = g.IsWallLike(x, y + 1, l), ww = g.IsWallLike(x - 1, y, l);
        _orient = (we || ww) ? 0 : (wn || ws) ? 1 : 0;
        ShapeMask = Kind switch
        {
            StructKind.Wall => IsDiag ? -1 : (wn ? 1 : 0) | (we ? 2 : 0) | (ws ? 4 : 0) | (ww ? 8 : 0), // diagonale : cellule pleine
            StructKind.Door or StructKind.Window => _orient == 0 ? 10 : 5,
            StructKind.Fence or StructKind.Bars => g.IsFenceLike(x + 1, y, l) || g.IsFenceLike(x - 1, y, l) ? 10 : 5,
            _ => -1,
        };
    }

    public void RefreshVisual()
    {
        var g = G;
        int x = Cell.X, y = Cell.Y, l = Level;
        bool wn = g.IsWallLike(x, y - 1, l), we = g.IsWallLike(x + 1, y, l), ws = g.IsWallLike(x, y + 1, l), ww = g.IsWallLike(x - 1, y, l);
        _orient = (we || ww) ? 0 : (wn || ws) ? 1 : 0;
        string key;
        switch (Kind)
        {
            case StructKind.Wall:
            {
                int mask = (wn ? 1 : 0) | (we ? 2 : 0) | (ws ? 4 : 0) | (ww ? 8 : 0);
                key = IsDiag
                    ? (State == StructState.Destroyed ? StructureArt.WallKey(Mat, 0, State) : StructureArt.DiagKey(Mat, Variant == StructVariant.DiagUp, State))
                    : Variant == StructVariant.Elevator && State == StructState.Intact && !ws
                    ? StructureArt.ElevatorKey(Mat)
                    : StructureArt.WallKey(Mat, mask, State);
                break;
            }
            case StructKind.Door:
            {
                int st = State == StructState.Destroyed ? 3 : IsOpen ? 2 : State == StructState.Damaged ? 1 : 0;
                bool IsDoor(int dx, int dy) => g.StructAt(x + dx, y + dy, l)?.Kind == StructKind.Door;
                int pair = _orient == 0 ? (IsDoor(-1, 0) ? 1 : 0) | (IsDoor(1, 0) ? 2 : 0) : (IsDoor(0, -1) ? 1 : 0) | (IsDoor(0, 1) ? 2 : 0);
                key = Variant == StructVariant.Elevator ? StructureArt.ElevDoorKey(_orient, st, pair) : StructureArt.DoorKey(Mat, _orient, st, Variant == StructVariant.ExitDoor, pair);
                break;
            }
            case StructKind.Window:
                key = StructureArt.WindowKey(Mat, _orient, State, Variant == StructVariant.Shopfront);
                break;
            case StructKind.Fence:
            {
                bool fe = g.IsFenceLike(x + 1, y, l) || g.IsFenceLike(x - 1, y, l);
                key = StructureArt.FenceKey(fe ? 0 : 1, State);
                break;
            }
            case StructKind.Bars:
            {
                bool be = g.IsFenceLike(x + 1, y, l) || g.IsFenceLike(x - 1, y, l);
                key = StructureArt.BarsKey(be ? 0 : 1);
                break;
            }
            default:
                key = StructureArt.BarricadeKey(Kind, State);
                break;
        }
        RegionRect = SpriteAtlas.Region(StructureArt.Prefix(Level) + key);

        int fenceMask = g.IsFenceLike(x + 1, y, l) || g.IsFenceLike(x - 1, y, l) ? 10 : 5;
        ShapeMask = Kind switch
        {
            StructKind.Wall => IsDiag ? -1 : (wn ? 1 : 0) | (we ? 2 : 0) | (ws ? 4 : 0) | (ww ? 8 : 0), // diagonale : cellule pleine
            StructKind.Door or StructKind.Window => _orient == 0 ? 10 : 5,
            StructKind.Fence or StructKind.Bars => fenceMask,
            _ => -1,
        };

        // Planches clouées
        if (Boarded)
        {
            if (_planks == null)
            {
                _planks = new Sprite2D { LightMask = GameConst.LightLayer(Level), Texture = SpriteAtlas.Texture, RegionEnabled = true, Centered = false, Offset = new Vector2(-8, -16 - GameConst.WallH(Level)) };
                AddChild(_planks);
            }
            _planks.RegionRect = SpriteAtlas.Region(StructureArt.Prefix(Level) + StructureArt.PlanksKey(_orient, PlankHp > PlankMaxHp * 0.5f ? 0 : 1));
            _planks.Visible = true;
        }
        else if (_planks != null) _planks.Visible = false;

        _region = RegionRect;
        ApplyCut();
        RefreshOccluder();
        g.UpdateCollision(x, y, l);
    }

    // ------------------------------------------------------------ mur en coupe

    /// <summary>Hauteur (px) du muret qui reste d'un mur rabattu.</summary>
    public const int StubHeight = 7;
    private bool _cut;
    private Rect2 _region;
    private float _offY;
    private Sprite2D _cap;

    /// <summary>Rabat le mur en muret (vue en coupe) ou le relève. Sans effet sur un mur à plat ou détruit.</summary>
    public void SetCut(bool cut)
    {
        if (_cut == cut) return;
        _cut = cut;
        ApplyCut();
    }

    /// <summary>Mur en diagonale (traverse la cellule d'un coin à l'autre).</summary>
    public bool IsDiag => Kind == StructKind.Wall && Variant is StructVariant.DiagUp or StructVariant.DiagDown;

    private void ApplyCut()
    {
        int wh = GameConst.WallH(Level);
        // Une diagonale ne se rabat pas proprement en muret : elle s'efface presque entièrement.
        SelfModulate = _cut && IsDiag && State != StructState.Destroyed ? new Color(1, 1, 1, 0.22f) : Colors.White;
        bool can = _cut && ShapeMask >= 0 && StructureArt.StandsUp(ShapeMask) && State != StructState.Destroyed
                   && Kind is StructKind.Wall or StructKind.Door or StructKind.Window;
        if (!can)
        {
            RegionRect = _region;
            _offY = -16 - wh;
            Offset = new Vector2(-8, _offY);
            if (_cap != null) _cap.Visible = false;
            if (_planks != null) _planks.Visible = Boarded;
            return;
        }
        // On ne garde que le bas de la face (le muret) et l'empreinte ; le chapeau du mur est reposé dessus.
        int skip = wh - StubHeight + 10;
        RegionRect = new Rect2(_region.Position + new Vector2(0, skip), new Vector2(_region.Size.X, _region.Size.Y - skip));
        _offY = -16 - wh + skip;
        Offset = new Vector2(-8, _offY);
        if (_cap == null)
        {
            _cap = new Sprite2D { LightMask = GameConst.LightLayer(Level), Texture = SpriteAtlas.Texture, RegionEnabled = true, Centered = false };
            AddChild(_cap);
        }
        _cap.RegionRect = new Rect2(_region.Position, new Vector2(_region.Size.X, 10));
        _cap.Offset = new Vector2(-8, _offY - 10);
        _cap.Visible = true;
        if (_planks != null) _planks.Visible = false;
    }

    private void RefreshOccluder()
    {
        OccluderPolygon2D[] polys = null;
        if (BlocksLight)
        {
            // Barricade en bois abîmée ou planches à moitié arrachées sur une ouverture : la lumière filtre.
            bool openingBehind = State == StructState.Destroyed || (Kind == StructKind.Door && IsOpen);
            bool partial = (Kind == StructKind.WoodBarricade && State == StructState.Damaged) ||
                           (Boarded && PlankHp <= PlankMaxHp * 0.5f && openingBehind);
            if (ShapeMask >= 0) polys = partial ? new[] { ThinOccluders(0, Level)[0] } : ThinOccluders(ShapeMask, Level);
            else polys = new[] { partial ? _partial : _full };
        }
        for (int i = 0; i < _occ.Length; i++)
        {
            var poly = polys != null && i < polys.Length ? polys[i] : null;
            if (poly == null) { if (_occ[i] != null) _occ[i].Visible = false; continue; }
            if (_occ[i] == null)
            {
                _occ[i] = new LightOccluder2D { OccluderLightMask = GameConst.LightLayer(Level), Scale = new Vector2(1, GameConst.Tilt) }; // l'ombre reste au sol
                AddChild(_occ[i]);
            }
            _occ[i].Occluder = poly;
            _occ[i].Visible = true;
        }
    }
}
