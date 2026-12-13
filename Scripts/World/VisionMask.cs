using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.World;

/// <summary>
/// Masque de vision : à l'intérieur des bâtiments, on ne voit que ce qu'un soldat de l'étage regardé a en ligne de vue.
/// Murs et portes fermées arrêtent le regard, les fenêtres et les portes ouvertes le laissent passer. Le reste — pièces
/// voisines, couloirs derrière une cloison, paliers qui défilent autour d'une cabine d'ascenseur fermée — est noirci.
/// La rue n'est jamais masquée, ni les immeubles encore couverts par leur façade.
/// </summary>
public sealed class VisionMask
{
    /// <summary>Portée du regard, en cellules.</summary>
    public const int Range = 26;
    /// <summary>Hauteur de dessin, relative au calque de l'étage : au-dessus de tout son contenu, sous une cabine en marche.</summary>
    public const int Z = 16;

    private readonly CityGrid _g;
    private readonly LevelLayer[] _levels;
    private readonly Sprite2D _spr;
    private readonly Image _img;
    private readonly ImageTexture _tex;
    private readonly byte[] _data;
    private readonly int[] _seen, _keep;
    private readonly float[] _alpha;
    private int _stamp, _view = -1;
    private float _t;
    private bool _first = true;

    public VisionMask(CityGrid grid, LevelLayer[] levels)
    {
        _g = grid; _levels = levels;
        int n = grid.W * grid.H;
        _seen = new int[n]; _keep = new int[n]; _alpha = new float[n];
        _data = new byte[n * 4];
        _img = Image.CreateFromData(grid.W, grid.H, false, Image.Format.Rgba8, _data);
        _tex = ImageTexture.CreateFromImage(_img);
        _spr = new Sprite2D
        {
            Name = "VisionMask", Texture = _tex, Centered = false, Scale = new Vector2(GameConst.Tile, GameConst.Tile),
            TextureFilter = CanvasItem.TextureFilterEnum.Linear, ZIndex = Z,
            Material = new CanvasItemMaterial { LightMode = CanvasItemMaterial.LightModeEnum.Unshaded },
        };
    }

    private bool Opaque(int x, int y, int l)
    {
        int i2 = y * _g.W + x;
        if (l > 0 && _g.Live != null)
        {
            int id = _g.BuildingId[i2];
            if (id >= 0 && !_g.Live[id * _g.L + l]) return true; // étage pas encore chargé : rien à voir
        }
        var st = _g.Structs[_g.Idx(x, y, l)];
        return st != null && st.BlocksLight;
    }

    /// <summary>Regard porté d'une cellule vers une autre : on marque tout ce qu'il traverse, jusqu'au premier obstacle compris.</summary>
    private void Ray(int x0, int y0, int x1, int y1, int l)
    {
        int dx = Math.Abs(x1 - x0), dy = Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx - dy;
        int x = x0, y = y0;
        while (x != x1 || y != y1)
        {
            int e2 = 2 * err, nx = x, ny = y;
            if (e2 > -dy) { err -= dy; nx += sx; }
            if (e2 < dx) { err += dx; ny += sy; }
            if (!_g.In(nx, ny)) return;
            // On ne se glisse pas en diagonale entre deux murs qui se touchent par le coin.
            if (nx != x && ny != y && Opaque(nx, y, l) && Opaque(x, ny, l)) return;
            x = nx; y = ny;
            _seen[y * _g.W + x] = _stamp;
            if (Opaque(x, y, l)) return;
        }
    }

    /// <param name="open">Au rez-de-chaussée : l'immeuble est-il vu en coupe (façade retirée) ? Sinon sa façade le cache déjà.</param>
    public void Update(float dt, int view, IReadOnlyList<Vector3I> eyes, Func<int, bool> open, bool enabled)
    {
        _t -= dt;
        if (view != _view)
        {
            _view = view; _t = 0; _first = true;
            var root = _levels[view].Root;
            if (_spr.GetParent() == null) root.AddChild(_spr); else if (_spr.GetParent() != root) _spr.Reparent(root, false);
        }
        bool any = false;
        foreach (var e in eyes) if (e.Z == view) { any = true; break; }
        _spr.Visible = enabled && any;   // étage regardé sans soldat (PgPréc / PgSuiv) : vue libre
        if (!_spr.Visible) { _first = true; return; }
        if (_t > 0) return;
        _t = 0.08f;
        _stamp++;
        int W = _g.W, H = _g.H;
        foreach (var e in eyes)
        {
            if (e.Z != view || !_g.In(e.X, e.Y)) continue;
            _seen[e.Y * W + e.X] = _stamp;
            for (int k = -Range; k <= Range; k++)
            {
                Ray(e.X, e.Y, e.X + k, e.Y - Range, view); Ray(e.X, e.Y, e.X + k, e.Y + Range, view);
                Ray(e.X, e.Y, e.X - Range, e.Y + k, view); Ray(e.X, e.Y, e.X + Range, e.Y + k, view);
            }
        }
        // Ce qui est debout dans une cellule visible (mur, porte, fenêtre) dépasse sur les cellules au nord : on les garde.
        int tall = Mathf.CeilToInt(GameConst.WallH(view) * GameConst.Up / GameConst.Tile);
        int x0 = W, x1 = -1, y0 = H, y1 = -1;
        foreach (var e in eyes)
        {
            if (e.Z != view || e.X < 0) continue;
            x0 = Math.Min(x0, e.X - Range - 1); x1 = Math.Max(x1, e.X + Range + 1);
            y0 = Math.Min(y0, e.Y - Range - 1); y1 = Math.Max(y1, e.Y + Range + 1);
        }
        x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0); x1 = Math.Min(x1, W - 1); y1 = Math.Min(y1, H - 1);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int i = y * W + x;
                var st = _g.Structs[_g.Idx(x, y, view)];
                if (st == null) continue;
                if (_seen[i] != _stamp)
                {
                    // Un mur dont on voit le pied d'une cellule voisine est vu lui aussi (les rayons en manquent quelques-uns).
                    bool near = false;
                    for (int d = 0; d < 4 && !near; d++)
                    {
                        int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        near = _g.In(nx, ny) && _seen[ny * W + nx] == _stamp && !Opaque(nx, ny, view);
                    }
                    if (!near) continue;
                    _keep[i] = _stamp;
                }
                for (int k = 1; k <= tall && y - k >= 0; k++) _keep[(y - k) * W + x] = _stamp;
            }

        float step = _first ? 1f : 0.34f;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                float target = 0f;
                if (_seen[i] != _stamp && _keep[i] != _stamp && _g.Floor[_g.Idx(x, y, view)])
                {
                    int id = _g.BuildingId[i];
                    if (id >= 0 && (view != 0 || open(id))) target = 1f;
                }
                float a = _alpha[i];
                if (a == target) continue;
                a = Mathf.MoveToward(a, target, step);
                _alpha[i] = a;
                _data[i * 4 + 3] = (byte)(a * 255f);
            }
        _first = false;
        _img.SetData(W, H, false, Image.Format.Rgba8, _data);
        _tex.Update(_img);
    }
}
