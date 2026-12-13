using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Génère un quartier urbain dévasté, organique et non quadrillé, à partir d'un <see cref="Seed"/> :
/// avenues sinueuses (Bézier cubiques), rues secondaires et impasses, ruelles en décroché, place publique,
/// trottoirs à largeur variable (bruit 1D), îlots irréguliers remplis de bâtiments en L/U/T/décrochés
/// (via <see cref="BuildingGenerator"/> et <see cref="RoomModule"/>), parkings, arrière-cours clôturées, épaves,
/// puis instancie le tout (TileMapLayer, DestructibleStructure + LightOccluder2D, props, lumières).
/// </summary>
public partial class OrganicCityGenerator : Node
{
    [Export] public int Seed = 1337;
    [Export] public int MapWidth = 224;
    [Export] public int MapHeight = 160;
    [Export] public int MaxWorkingLamps = 140;
    [Export] public int SecondaryStreets = 11;
    [Export] public int Alleys = 9;

    // zones de travail
    private const byte ZLot = 0, ZRoad = 1, ZSide = 2, ZAlley = 3, ZPlaza = 4, ZBuild = 5, ZYard = 6, ZPark = 7;

    private sealed class Road
    {
        public readonly List<Vector2> Pts = new();
        public readonly List<Vector2> Dir = new();
        public readonly List<float> Arc = new();
        public readonly List<float> Side = new();
        public float Half;
        public bool Main, Alley;
        public bool[] Mask;
        public float Length => Arc.Count > 0 ? Arc[^1] : 0;
    }

    private CityPlan P;
    private Rng _rng;
    private byte[] _zone;
    private List<Road> _roads;
    private int W, H;

    // ================================================================== génération (données)

    public CityPlan Generate()
    {
        W = MapWidth; H = MapHeight;
        P = new CityPlan(W, H, Seed);
        _rng = new Rng(Seed);
        _zone = new byte[W * H];
        _roads = new List<Road>();

        MainAvenues();
        SecondaryRoads();
        RasterizeRoads();
        MakePlaza(); // les ruelles naissent du découpage des îlots (PlaceBuildings)
        PlaceBuildings();
        FillLeftovers();
        PaintStreets();
        StreetFurniture();
        PlaceCars();
        OpenDoorways();
        ChooseSpawns();
        AmbientLights();
        return P;
    }

    /// <summary>
    /// Chaque entrée principale doit rejoindre la rue à pied. Depuis le pas de porte on cherche le trottoir le plus
    /// proche (bennes, gravats et grillages ignorés), puis on retire ce qui barre ce chemin : aucune tour n'est murée
    /// derrière une ruelle encombrée ou une cour grillagée.
    /// </summary>
    private void OpenDoorways()
    {
        var dirs = new[] { new Vector2I(0, -1), new Vector2I(1, 0), new Vector2I(0, 1), new Vector2I(-1, 0) };
        foreach (var b in P.Buildings)
        {
            foreach (var d0 in dirs)
            {
                var start = b.MainDoor + d0;
                if (!In(start.X, start.Y) || P.BuildingId[I(start.X, start.Y)] >= 0) continue;
                var parent = new Dictionary<int, int> { [I(start.X, start.Y)] = -1 };
                var q = new Queue<int>();
                q.Enqueue(I(start.X, start.Y));
                int found = -1;
                while (q.Count > 0 && parent.Count < 4000)
                {
                    int k = q.Dequeue();
                    byte z = _zone[k];
                    if ((z == ZRoad || z == ZSide) && P.PropBlock[k] == 0 && !P.Structs[k].Has) { found = k; break; }
                    int kx = k % W, ky = k / W;
                    foreach (var d in dirs)
                    {
                        int nx = kx + d.X, ny = ky + d.Y;
                        if (!In(nx, ny)) continue;
                        int n = I(nx, ny);
                        if (P.BuildingId[n] >= 0 || parent.ContainsKey(n)) continue;
                        var st = P.Structs[n];
                        if (st.Has && st.Kind != StructKind.Fence) continue;
                        parent[n] = k;
                        q.Enqueue(n);
                    }
                }
                for (int k = found; k >= 0; k = parent[k])
                {
                    int kx = k % W, ky = k / W;
                    if (P.Structs[k].Has) P.Structs[k] = default; // grillage en travers : une brèche
                    if (P.PropBlock[k] == 0) continue;
                    P.Props.RemoveAll(p =>
                    {
                        if (p.Level != 0) return false;
                        var def = PropCatalog.Get(p.Id);
                        if (kx < p.Cell.X || kx >= p.Cell.X + def.Fw || ky < p.Cell.Y || ky >= p.Cell.Y + def.Fh) return false;
                        for (int j = 0; j < def.Fh; j++) for (int i = 0; i < def.Fw; i++) P.PropBlock[I(p.Cell.X + i, p.Cell.Y + j)] = 0;
                        return true;
                    });
                }
                break;
            }
        }
    }

    private int I(int x, int y) => y * W + x;
    private bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;

    // ------------------------------------------------------------------ routes

    private static Vector2 Bez(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
    {
        float u = 1 - t;
        return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
    }

    private Road MakeBezierRoad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float half, bool main, float sideMin, float sideMax)
    {
        var r = new Road { Half = half, Main = main };
        float approx = a.DistanceTo(b) + b.DistanceTo(c) + c.DistanceTo(d);
        int n = Math.Max(16, (int)(approx * 3));
        Vector2 prev = Bez(a, b, c, d, 0);
        float arc = 0;
        int noiseSeed = _rng.Next(100000);
        for (int i = 0; i <= n; i++)
        {
            var p = Bez(a, b, c, d, i / (float)n);
            arc += p.DistanceTo(prev);
            r.Pts.Add(p);
            r.Arc.Add(arc);
            r.Side.Add(sideMin + Rng.Noise1D(arc / 9f, noiseSeed) * (sideMax - sideMin));
            prev = p;
        }
        FinishDirs(r);
        return r;
    }

    private Road MakePolylineRoad(List<Vector2> pts, float half)
    {
        var r = new Road { Half = half, Alley = true };
        float arc = 0;
        for (int s = 0; s < pts.Count - 1; s++)
        {
            var a = pts[s]; var b = pts[s + 1];
            int n = Math.Max(2, (int)(a.DistanceTo(b) * 3));
            for (int i = 0; i < n; i++)
            {
                var p = a.Lerp(b, i / (float)n);
                if (r.Pts.Count > 0) arc += p.DistanceTo(r.Pts[^1]);
                r.Pts.Add(p); r.Arc.Add(arc); r.Side.Add(0);
            }
        }
        r.Pts.Add(pts[^1]); r.Arc.Add(arc + pts[^1].DistanceTo(r.Pts[^2])); r.Side.Add(0);
        FinishDirs(r);
        return r;
    }

    private static void FinishDirs(Road r)
    {
        for (int i = 0; i < r.Pts.Count; i++)
        {
            var a = r.Pts[Math.Max(0, i - 2)]; var b = r.Pts[Math.Min(r.Pts.Count - 1, i + 2)];
            var d = b - a;
            r.Dir.Add(d.LengthSquared() > 0 ? d.Normalized() : Vector2.Right);
        }
    }

    /// <summary>Tronçon rectiligne (plan en damier à la new-yorkaise), posé comme une Bézier dégénérée.</summary>
    private Road Straight(Vector2 a, Vector2 d, float half, bool main, float sideMin, float sideMax)
        => MakeBezierRoad(a, a.Lerp(d, 1 / 3f), a.Lerp(d, 2 / 3f), d, half, main, sideMin, sideMax);

    private float _crossY;

    /// <summary>Grandes avenues : une transversale est-ouest, trois avenues nord-sud très larges, et une diagonale qui coupe le damier.</summary>
    private void MainAvenues()
    {
        _crossY = H * _rng.Range(0.40f, 0.52f);
        _roads.Add(Straight(new Vector2(-6, _crossY), new Vector2(W + 6, _crossY), 3.9f, true, 2.0f, 2.6f));

        float step = W / 3f;
        float xc = step * 1.5f + _rng.Signed() * 5f;
        _roads.Add(Straight(new Vector2(xc, -6), new Vector2(xc, H + 6), 4.1f, true, 2.0f, 2.6f));

        // Diagonale (elle crée les îlots en pointe et la place centrale).
        _roads.Add(MakeBezierRoad(new Vector2(W * _rng.Range(0.05f, 0.18f), H + 6), new Vector2(W * 0.35f, H * _rng.Range(0.62f, 0.8f)),
            new Vector2(W * 0.7f, H * _rng.Range(0.3f, 0.5f)), new Vector2(W + 6, H * _rng.Range(0.12f, 0.3f)), 2.9f, true, 1.6f, 2.2f));

        foreach (float k in new[] { 0.5f, 2.5f })
        {
            float x = step * k + _rng.Signed() * 5f;
            _roads.Add(Straight(new Vector2(x, -6), new Vector2(x, H + 6), 3.6f, true, 1.8f, 2.4f));
        }
    }

    /// <summary>Rues transversales est-ouest, d'un bord à l'autre de la carte : elles découpent des îlots à la taille d'une ou deux tours.</summary>
    private void SecondaryRoads()
    {
        int n = Math.Max(3, SecondaryStreets / 2);
        for (int k = 0; k < n; k++)
        {
            float y = H * (k + 0.5f) / n + _rng.Signed() * 3f;
            if (Math.Abs(y - _crossY) < 22f) continue; // trop près de la grande transversale
            _roads.Add(Straight(new Vector2(-6, y), new Vector2(W + 6, y), _rng.Range(2.0f, 2.3f), false, 1.4f, 1.9f));
        }
    }

    private void Stamp(Vector2 p, float radius, Action<int, int> fn)
    {
        int x0 = (int)MathF.Floor(p.X - radius), x1 = (int)MathF.Ceiling(p.X + radius);
        int y0 = (int)MathF.Floor(p.Y - radius), y1 = (int)MathF.Ceiling(p.Y + radius);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (!In(x, y)) continue;
                float dx = x + 0.5f - p.X, dy = y + 0.5f - p.Y;
                if (dx * dx + dy * dy <= radius * radius) fn(x, y);
            }
    }

    private void RasterizeRoads()
    {
        // 1) trottoirs (pour qu'ils épousent les courbes), 2) chaussée par-dessus.
        foreach (var r in _roads)
        {
            r.Mask = new bool[W * H];
            for (int i = 0; i < r.Pts.Count; i++)
                Stamp(r.Pts[i], r.Half + r.Side[i], (x, y) => { if (_zone[I(x, y)] == ZLot) _zone[I(x, y)] = ZSide; });
            if (!r.Main && IsDeadEnd(r)) Stamp(r.Pts[^1], r.Half + 4.2f, (x, y) => { if (_zone[I(x, y)] == ZLot) _zone[I(x, y)] = ZSide; });
        }
        foreach (var r in _roads)
        {
            for (int i = 0; i < r.Pts.Count; i++)
                Stamp(r.Pts[i], r.Half, (x, y) => { _zone[I(x, y)] = ZRoad; r.Mask[I(x, y)] = true; });
            if (!r.Main && IsDeadEnd(r)) // impasse : raquette de retournement
                Stamp(r.Pts[^1], r.Half + 1.8f, (x, y) => { _zone[I(x, y)] = ZRoad; r.Mask[I(x, y)] = true; });
            for (int k = 0; k < W * H; k++) if (r.Mask[k]) P.RoadCover[k]++;
        }
    }

    private bool IsDeadEnd(Road r)
    {
        var e = r.Pts[^1];
        return e.X > 4 && e.Y > 4 && e.X < W - 4 && e.Y < H - 4;
    }

    private void MakeAlleys()
    {
        int made = 0, tries = 0;
        while (made < Alleys && tries++ < 120)
        {
            var src = _roads[_rng.Next(_roads.Count)];
            if (src.Alley) continue;
            int i = _rng.Range(src.Pts.Count / 8, src.Pts.Count * 7 / 8);
            var d = src.Dir[i];
            // ruelle orthogonale à la grille, en décroché (dog-leg)
            Vector2 perp = Mathf.Abs(d.X) > Mathf.Abs(d.Y) ? new Vector2(0, _rng.Chance(0.5f) ? 1 : -1) : new Vector2(_rng.Chance(0.5f) ? 1 : -1, 0);
            Vector2 side = new(perp.Y, perp.X);
            var p0 = src.Pts[i] + perp * (src.Half + src.Side[i] + 0.5f);
            float a = _rng.Range(6, 13), b = _rng.Range(3, 8) * (_rng.Chance(0.5f) ? 1 : -1), c = _rng.Range(6, 14);
            var p1 = p0 + perp * a;
            var p2 = p1 + side * b;
            var p3 = p2 + perp * c;
            var pts = new List<Vector2> { p0, p1, p2, p3 };
            // On ne garde la ruelle que si elle traverse surtout des terrains libres.
            int free = 0, total = 0;
            for (int s = 0; s < 3; s++)
                for (float t = 0; t <= 1; t += 0.1f)
                {
                    var q = pts[s].Lerp(pts[s + 1], t);
                    if (!In((int)q.X, (int)q.Y)) continue;
                    total++;
                    if (_zone[I((int)q.X, (int)q.Y)] == ZLot) free++;
                }
            if (total == 0 || free < total * 0.6f) continue;
            var r = MakePolylineRoad(pts, 0.95f);
            r.Mask = new bool[W * H];
            foreach (var q in r.Pts)
                Stamp(q, r.Half, (x, y) => { if (_zone[I(x, y)] == ZLot) { _zone[I(x, y)] = ZAlley; r.Mask[I(x, y)] = true; } });
            _roads.Add(r);
            made++;
        }
    }

    private void MakePlaza()
    {
        // Place publique près du carrefour des deux premières avenues.
        int best = -1; float bd = float.MaxValue;
        var center = new Vector2(W / 2f, H / 2f);
        for (int k = 0; k < W * H; k++)
        {
            if (P.RoadCover[k] < 2) continue;
            float d = new Vector2(k % W, k / W).DistanceTo(center);
            if (d < bd) { bd = d; best = k; }
        }
        if (best < 0) return;
        var inter = new Vector2(best % W, best / W);
        var corner = new Vector2(_rng.Chance(0.5f) ? 1 : -1, _rng.Chance(0.5f) ? 1 : -1);
        var c = inter + corner * _rng.Range(9f, 11f);
        var plaza = new List<Vector2I>();
        for (int k = 0; k < 3; k++)
        {
            var p = c + new Vector2(_rng.Signed() * 3f, _rng.Signed() * 3f);
            Stamp(p, _rng.Range(4.2f, 6f), (x, y) =>
            {
                if (_zone[I(x, y)] == ZLot || _zone[I(x, y)] == ZSide) { _zone[I(x, y)] = ZPlaza; plaza.Add(new Vector2I(x, y)); }
            });
        }
        if (plaza.Count < 20) return;
        var cc = new Vector2I((int)c.X - 1, (int)c.Y - 1);
        TryProp("fountain", cc, ZPlaza);
        foreach (var cell in plaza.OrderBy(_ => _rng.Float()).Take(14))
        {
            if (_rng.Chance(0.25f)) TryProp("bench", cell, ZPlaza);
            else if (_rng.Chance(0.2f)) TryProp("planter", cell, ZPlaza);
        }
    }

    // ------------------------------------------------------------------ bâtiments

    private List<List<Vector2I>> Components(Func<int, bool> pred)
    {
        var seen = new bool[W * H];
        var comps = new List<List<Vector2I>>();
        var q = new Queue<int>();
        for (int k = 0; k < W * H; k++)
        {
            if (seen[k] || !pred(k)) continue;
            var comp = new List<Vector2I>();
            seen[k] = true; q.Enqueue(k);
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                int cx = c % W, cy = c / W;
                comp.Add(new Vector2I(cx, cy));
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (!In(nx, ny)) continue;
                    int n = I(nx, ny);
                    if (seen[n] || !pred(n)) continue;
                    seen[n] = true; q.Enqueue(n);
                }
            }
            comps.Add(comp);
        }
        return comps;
    }

    /// <summary>Emprise organique : rectangle, L, U, T, décrochés en escalier ou encoche, puis rotation.</summary>
    private bool[,] MakeShape(out int kind, (int w0, int w1, int h0, int h1) size)
    {
        int w = _rng.Range(size.w0, size.w1), h = _rng.Range(size.h0, size.h1);
        var m = new bool[w, h];
        for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) m[x, y] = true;
        kind = _rng.Next(6);
        switch (kind)
        {
            case 1: // L
            {
                int cw = _rng.Range(3, Math.Max(3, w - 7)), ch = _rng.Range(3, Math.Max(3, h - 7));
                for (int x = w - cw; x < w; x++) for (int y = 0; y < ch; y++) m[x, y] = false;
                break;
            }
            case 2: // U
            {
                if (w < 16) { w = 16; m = Resize(m, w, h); }
                int nw = _rng.Range(3, w - 13 + 3), nh = _rng.Range(3, Math.Max(3, h - 6));
                int nx = (w - nw) / 2;
                for (int x = nx; x < nx + nw; x++) for (int y = 0; y < nh; y++) m[x, y] = false;
                break;
            }
            case 3: // T
            {
                if (w < 15) { w = 15; m = Resize(m, w, h); }
                int bh = _rng.Range(6, Math.Max(6, h - 4)), sw = _rng.Range(7, w - 6);
                int sx = (w - sw) / 2;
                for (int x = 0; x < w; x++)
                    for (int y = bh; y < h; y++)
                        if (x < sx || x >= sx + sw) m[x, y] = false;
                break;
            }
            case 4: // décrochés en escalier
            {
                int steps = _rng.Range(2, 3), sz = _rng.Range(2, 3) * (w >= 22 ? 2 : 1);
                for (int s = 0; s < steps; s++)
                    for (int x = w - (steps - s) * sz; x < w; x++)
                        for (int y = 0; y < (s + 1) * sz; y++)
                            if (x < w && y < h) m[x, y] = false;
                break;
            }
            case 5: // encoche latérale (cour d'entrée)
            {
                int ew = _rng.Range(3, 5) + (w >= 22 ? 3 : 0), eh = w >= 22 ? 4 : 2;
                int ex = _rng.Range(3, Math.Max(3, w - ew - 3));
                for (int x = ex; x < ex + ew; x++) for (int y = h - eh; y < h; y++) m[x, y] = false;
                break;
            }
        }
        int rot = _rng.Next(4);
        for (int r = 0; r < rot; r++) m = Rotate(m);
        return m;
    }

    private static bool[,] Resize(bool[,] m, int w, int h)
    {
        var n = new bool[w, h];
        for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) n[x, y] = true;
        return n;
    }

    private static bool[,] Rotate(bool[,] m)
    {
        int w = m.GetLength(0), h = m.GetLength(1);
        var r = new bool[h, w];
        for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) r[h - 1 - y, x] = m[x, y];
        return r;
    }

    /// <summary>Gabarits d'emprise (largeur min/max, profondeur min/max en cellules), du plus grand au plus petit.</summary>
    private static readonly (int, int, int, int)[] ShapeSizes = { (20, 36, 16, 26), (13, 22, 11, 17), (12, 16, 10, 13) };

    private const int MinLot = 9;

    /// <summary>Découpe récursive d'un îlot en parcelles, avec une ruelle (1 ou 2 cellules) à chaque coupe.</summary>
    private void SplitLot(Rect2I r, List<Rect2I> o)
    {
        int maxW = _rng.Range(20, 30), maxH = _rng.Range(15, 22);
        bool sx = r.Size.X > maxW, sy = r.Size.Y > maxH;
        if (!sx && !sy) { o.Add(r); return; }
        bool vert = sx && (!sy || r.Size.X * maxH >= r.Size.Y * maxW);
        int gap = _rng.Chance(0.65f) ? 1 : 2;
        int len = vert ? r.Size.X : r.Size.Y;
        if (len < MinLot * 2 + gap) { o.Add(r); return; }
        int cut = Math.Clamp((int)(len * _rng.Range(0.38f, 0.62f)), MinLot, len - gap - MinLot);
        if (vert)
        {
            SplitLot(new Rect2I(r.Position.X, r.Position.Y, cut, r.Size.Y), o);
            SplitLot(new Rect2I(r.Position.X + cut + gap, r.Position.Y, r.Size.X - cut - gap, r.Size.Y), o);
        }
        else
        {
            SplitLot(new Rect2I(r.Position.X, r.Position.Y, r.Size.X, cut), o);
            SplitLot(new Rect2I(r.Position.X, r.Position.Y + cut + gap, r.Size.X, r.Size.Y - cut - gap), o);
        }
    }

    private void PlaceBuildings()
    {
        var blocks = Components(k => _zone[k] == ZLot);
        var footprints = new List<List<Vector2I>>();

        // Terrain « en bord de rue » : à 3 cellules ou moins d'un trottoir. Les rues étant courbes ou en biais, une emprise
        // rectangulaire ne peut presque jamais s'y coller sur toute sa longueur ; on demande seulement d'en être proche.
        var near = new bool[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (_zone[I(x, y)] is not (ZSide or ZPlaza)) continue;
                for (int dy = -3; dy <= 3; dy++)
                    for (int dx = -3; dx <= 3; dx++)
                        if (In(x + dx, y + dy)) near[I(x + dx, y + dy)] = true;
            }
        // Îlots entièrement bâtis, à la new-yorkaise : chaque îlot est découpé en parcelles rectangulaires jointives,
        // séparées par des ruelles d'une ou deux cellules. Les tours se touchent presque, la rue devient un canyon.
        foreach (var block in blocks.OrderByDescending(b => b.Count))
        {
            if (block.Count < 70) continue;
            int bx0 = block.Min(c => c.X), by0 = block.Min(c => c.Y), bx1 = block.Max(c => c.X), by1 = block.Max(c => c.Y);
            bx0 = Math.Max(bx0, 1); by0 = Math.Max(by0, 1); bx1 = Math.Min(bx1, W - 2); by1 = Math.Min(by1, H - 2);
            var lots = new List<Rect2I>();
            SplitLot(new Rect2I(bx0, by0, bx1 - bx0 + 1, by1 - by0 + 1), lots);
            foreach (var lot in lots)
            {
                // Îlot biseauté (diagonale, place) : on rogne le côté le plus entamé jusqu'à tenir entièrement dans le terrain.
                int x0 = lot.Position.X, y0 = lot.Position.Y, x1 = lot.End.X - 1, y1 = lot.End.Y - 1;
                bool Bad(int x, int y) => _zone[I(x, y)] != ZLot;
                while (x1 - x0 >= MinLot - 1 && y1 - y0 >= MinLot - 1)
                {
                    int l = 0, r = 0, u = 0, d = 0;
                    for (int y = y0; y <= y1; y++) { if (Bad(x0, y)) l++; if (Bad(x1, y)) r++; }
                    for (int x = x0; x <= x1; x++) { if (Bad(x, y0)) u++; if (Bad(x, y1)) d++; }
                    int m = Math.Max(Math.Max(l, r), Math.Max(u, d));
                    if (m == 0)
                    {
                        bool inner = false; // trou au milieu (rare) : on rogne par le côté le plus court
                        for (int y = y0 + 1; y < y1 && !inner; y++) for (int x = x0 + 1; x < x1; x++) if (Bad(x, y)) { inner = true; break; }
                        if (!inner) break;
                        if (x1 - x0 > y1 - y0) x1--; else y1--;
                        continue;
                    }
                    if (m == l) x0++; else if (m == r) x1--; else if (m == u) y0++; else y1--;
                }
                int w = x1 - x0 + 1, h = y1 - y0 + 1;
                if (w < MinLot || h < MinLot) continue;
                // Une emprise sur deux n'est pas un rectangle : plan en L (grand angle rentrant), en U (courette au milieu
                // d'un côté) ou en T (deux angles rentrants du même côté). Le vide laissé devient cour ou ruelle.
                int shape = 0, nw = 0, nh = 0, corner = _rng.Next(4);
                if (w >= 14 && h >= 14)
                {
                    float pick = _rng.Float();
                    shape = pick < 0.48f ? 0 : pick < 0.72f ? 1 : pick < 0.86f ? 2 : 3;
                }
                bool flip = (corner & 1) != 0, turn = shape >= 2 && (corner & 2) != 0; // U/T : côté haut/bas, ou gauche/droite
                int sw = turn ? h : w, sh = turn ? w : h;
                switch (shape)
                {
                    case 1: nw = _rng.Range(4, Math.Max(4, w * 2 / 5)); nh = _rng.Range(4, Math.Max(4, h * 2 / 5)); break;
                    case 2: nw = _rng.Range(4, Math.Max(4, sw - 10)); nh = _rng.Range(3, Math.Max(3, Math.Min(sh / 2, sh - 8))); break;
                    case 3: nw = _rng.Range(3, Math.Max(3, sw / 4)); nh = _rng.Range(3, Math.Max(3, sh / 3)); break;
                }
                if (shape == 2) nw = Math.Min(nw, sw / 2);
                var cells = new List<Vector2I>();
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        bool cut = false;
                        if (shape == 1)
                        {
                            bool nx = (corner & 1) == 0 ? x < x0 + nw : x > x1 - nw, ny = (corner & 2) == 0 ? y < y0 + nh : y > y1 - nh;
                            cut = nx && ny;
                        }
                        else if (shape >= 2)
                        {
                            int a = turn ? y - y0 : x - x0, d = turn ? x - x0 : y - y0; // a : le long du côté, d : profondeur
                            if (flip) d = sh - 1 - d;
                            cut = d < nh && (shape == 2 ? a >= (sw - nw) / 2 && a < (sw - nw) / 2 + nw : a < nw || a >= sw - nw);
                        }
                        if (!cut) cells.Add(new Vector2I(x, y));
                    }
                foreach (var c in cells) _zone[I(c.X, c.Y)] = ZBuild;
                footprints.Add(cells);
            }
        }
        // Ce qui reste entre les parcelles : ruelles et arrière-cours pavées, jonchées de débris.
        foreach (var comp in Components(k => _zone[k] == ZLot))
        {
            if (comp.Count >= 220) continue; // vrai terrain vague : parking ou friche (FillLeftovers)
            foreach (var c in comp) _zone[I(c.X, c.Y)] = ZAlley;
            foreach (var c in comp) if (_rng.Chance(0.07f)) TryProp("debris", c, ZAlley);
        }

        // Attribution des types : les plus grands deviennent hôpital, commissariat, tour de bureaux.
        var order = footprints.Select((f, i) => (f, i)).OrderByDescending(t => t.f.Count).ToList();
        var types = new BuildingType[footprints.Count];
        // Un second gratte-ciel si une quatrième grande emprise existe.
        var specials = new[] { BuildingType.Hospital, BuildingType.Police, BuildingType.Office, BuildingType.Office };
        for (int k = 0; k < order.Count; k++)
        {
            int area = order[k].f.Count;
            BuildingType t;
            if (k < specials.Length && area >= (k < 3 ? 110 : 150)) t = specials[k];
            else if (area >= 240) t = _rng.Chance(0.5f) ? BuildingType.Warehouse : BuildingType.Apartment;
            else if (area < 115) t = _rng.Chance(0.55f) ? BuildingType.Shop : BuildingType.Apartment;
            else t = (BuildingType)_rng.Pick(new[] { (int)BuildingType.Apartment, (int)BuildingType.Shop, (int)BuildingType.Warehouse, (int)BuildingType.Apartment });
            types[order[k].i] = t;
        }
        var gen = new BuildingGenerator(P, _rng);
        // Une ville de tours : de 30 à 40 étages, tous visitables (les tours de bureaux culminent à 40).
        for (int k = 0; k < footprints.Count; k++)
            P.Buildings.Add(gen.Generate(k, types[k], footprints[k], BuildingGenerator.FloorsFor(types[k], footprints[k].Count, _rng)));
    }

    // ------------------------------------------------------------------ parkings / cours

    private void FillLeftovers()
    {
        var comps = Components(k => _zone[k] == ZLot);
        foreach (var comp in comps)
        {
            bool touchesStreet = comp.Any(c => Neighbors4(c).Any(n => In(n.X, n.Y) && (_zone[I(n.X, n.Y)] == ZSide)));
            if (comp.Count >= 24 && comp.Count <= 700 && touchesStreet && _rng.Chance(0.45f))
            {
                foreach (var c in comp) _zone[I(c.X, c.Y)] = ZPark;
                foreach (var c in comp)
                {
                    if (c.X % 3 == 0) P.SetGround(c.X, c.Y, GF.ParkLine, 0);
                    else P.SetGround(c.X, c.Y, GF.Asphalt, (int)(Rng.Hash(c.X, c.Y, Seed) % 4));
                }
                var set = new HashSet<Vector2I>(comp);
                foreach (var c in comp)
                {
                    if (c.X % 3 != 1 || c.Y % 3 != 0 || !_rng.Chance(0.35f)) continue;
                    if (!set.Contains(c + new Vector2I(1, 0)) || !set.Contains(c + new Vector2I(0, 1)) || !set.Contains(c + new Vector2I(1, 1))) continue;
                    var id = _rng.Pick(new[] { "car_sedan0", "car_sedan1", "car_sedan2", "car_taxi", "car_police" });
                    TryCar(id, new Vector2((c.X + 1) * 16, (c.Y + 1) * 16), (_rng.Chance(0.5f) ? 0 : Mathf.Pi) + (_rng.Chance(0.3f) ? (_rng.Chance(0.5f) ? 1 : -1) * Mathf.Tau / 16 : 0f)); // quelques-unes garées de travers
                }
                continue;
            }
            bool yard = comp.Count >= 10;
            GF f = _rng.Chance(0.6f) ? GF.Grass : GF.Dirt;
            foreach (var c in comp)
            {
                _zone[I(c.X, c.Y)] = ZYard;
                float n = Rng.Noise2D(c.X / 4f, c.Y / 4f, Seed + 5);
                P.SetGround(c.X, c.Y, n > 0.62f ? GF.Dirt : f, (int)(Rng.Hash(c.X, c.Y, Seed) % 4));
            }
            if (!yard) continue;
            // Grillage le long de la rue, avec des trous et un passage.
            var fence = comp.Where(c => Neighbors4(c).Any(n => In(n.X, n.Y) && (_zone[I(n.X, n.Y)] == ZSide || _zone[I(n.X, n.Y)] == ZRoad))).ToList();
            if (fence.Count < 3) continue;
            int gate = _rng.Next(fence.Count);
            for (int k = 0; k < fence.Count; k++)
            {
                if (k == gate || _rng.Chance(0.1f)) continue;
                var st = _rng.Chance(0.2f) ? StructState.Damaged : StructState.Intact;
                P.SetStruct(fence[k].X, fence[k].Y, StructKind.Fence, WallMat.Concrete, true, st);
            }
            foreach (var c in comp.OrderBy(_ => _rng.Float()).Take(comp.Count / 12))
                TryProp(_rng.Chance(0.5f) ? "trashbags" : "debris", c, ZYard);
        }
    }

    private static IEnumerable<Vector2I> Neighbors4(Vector2I c)
    {
        yield return c + Vector2I.Up; yield return c + Vector2I.Down; yield return c + Vector2I.Left; yield return c + Vector2I.Right;
    }

    // ------------------------------------------------------------------ peinture du sol

    private void PaintStreets()
    {
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int k = I(x, y);
                uint h = Rng.Hash(x, y, Seed);
                switch (_zone[k])
                {
                    case ZRoad:
                    {
                        float r = (h & 0xFFFF) / 65535f;
                        GF f = r < 0.13f ? GF.AsphaltCrack : r < 0.15f ? GF.Puddle : GF.Asphalt;
                        if (r > 0.992f && P.RoadCover[k] == 1) f = GF.Manhole;
                        bool curb = Neighbors4(new Vector2I(x, y)).Any(n => In(n.X, n.Y) && _zone[I(n.X, n.Y)] == ZSide);
                        if (curb && r > 0.96f) f = GF.Drain;
                        P.SetGround(x, y, f, (int)((h >> 16) % 4));
                        break;
                    }
                    case ZAlley: P.SetGround(x, y, GF.Alley, (int)(h % 4)); break;
                    case ZPlaza: P.SetGround(x, y, GF.Plaza, (int)(h % 4)); break;
                    case ZLot: P.SetGround(x, y, GF.Concrete, (int)(h % 4)); break;
                }
            }

        // Marquages au sol et passages piétons
        foreach (var r in _roads)
        {
            if (r.Alley) continue;
            int prevCov = -1;
            var transitions = new List<(float arc, bool entering)>();
            for (int i = 0; i < r.Pts.Count; i++)
            {
                var p = r.Pts[i];
                int cx = (int)p.X, cy = (int)p.Y;
                if (!In(cx, cy)) { prevCov = -1; continue; }
                int cov = P.RoadCover[I(cx, cy)];
                if (prevCov == 1 && cov >= 2) transitions.Add((r.Arc[i], true));
                if (prevCov >= 2 && cov == 1) transitions.Add((r.Arc[i], false));
                prevCov = cov;
                if (r.Main && cov == 1 && ((int)(r.Arc[i] / 2.2f)) % 2 == 0)
                {
                    var d = r.Dir[i];
                    P.SetGround(cx, cy, Mathf.Abs(d.X) >= Mathf.Abs(d.Y) ? GF.LineH : GF.LineV, (int)(Rng.Hash(cx, cy, Seed) % 4));
                }
            }
            foreach (var (arc, entering) in transitions)
            {
                float a0 = entering ? arc - 3.4f : arc + 1.2f, a1 = entering ? arc - 1.2f : arc + 3.4f;
                for (int i = 0; i < r.Pts.Count; i++)
                {
                    if (r.Arc[i] < a0 || r.Arc[i] > a1) continue;
                    var d = r.Dir[i];
                    var perp = new Vector2(-d.Y, d.X);
                    GF f = Mathf.Abs(d.X) >= Mathf.Abs(d.Y) ? GF.CrossRoadV : GF.CrossRoadH;
                    for (float t = -r.Half; t <= r.Half; t += 0.5f)
                    {
                        var q = r.Pts[i] + perp * t;
                        int qx = (int)q.X, qy = (int)q.Y;
                        if (!In(qx, qy) || _zone[I(qx, qy)] != ZRoad || P.RoadCover[I(qx, qy)] != 1) continue;
                        P.SetGround(qx, qy, f, (int)(Rng.Hash(qx, qy, Seed) % 4));
                    }
                }
            }
        }

        // Trottoirs avec bordures auto-tilées (masque des côtés donnant sur la chaussée)
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (_zone[I(x, y)] != ZSide) continue;
                int m = 0;
                if (RoadLike(x, y - 1)) m |= 1;
                if (RoadLike(x + 1, y)) m |= 2;
                if (RoadLike(x, y + 1)) m |= 4;
                if (RoadLike(x - 1, y)) m |= 8;
                P.SetGround(x, y, GF.Sidewalk, m);
            }
    }

    private bool RoadLike(int x, int y) => In(x, y) && (_zone[I(x, y)] == ZRoad || _zone[I(x, y)] == ZPark);

    // ------------------------------------------------------------------ mobilier urbain

    private bool TryProp(string id, Vector2I at, byte zone, bool anyZone = false)
    {
        var def = PropCatalog.Get(id);
        for (int j = 0; j < def.Fh; j++)
            for (int i = 0; i < def.Fw; i++)
            {
                int x = at.X + i, y = at.Y + j;
                if (!In(x, y)) return false;
                int k = I(x, y);
                if (P.Reserved[k] || P.Structs[k].Has || (!anyZone && _zone[k] != zone)) return false;
            }
        for (int j = 0; j < def.Fh; j++)
            for (int i = 0; i < def.Fw; i++)
            {
                int k = I(at.X + i, at.Y + j);
                P.Reserved[k] = true;
                if (def.Blocks) P.PropBlock[k] = 1;
            }
        P.Props.Add(new PropSpec { Id = id, Cell = at, Jitter = def.Blocks ? new Vector2(_rng.Range(-1, 1), 0) : Vector2.Zero, FlipH = _rng.Chance(0.3f) });
        return true;
    }

    private void StreetFurniture()
    {
        int working = 0;
        foreach (var r in _roads)
        {
            if (r.Alley) continue;
            int sideSign = 1;
            for (float s = 4; s < r.Length; s += _rng.Range(7f, 9f)) // un lampadaire tous les 12 m environ, en quinconce
            {
                int i = r.Arc.FindIndex(a => a >= s);
                if (i < 0) break;
                var d = r.Dir[i];
                var perp = new Vector2(-d.Y, d.X) * sideSign;
                sideSign = -sideSign;
                var q = r.Pts[i] + perp * (r.Half + 1.0f);
                var cell = new Vector2I((int)q.X, (int)q.Y);
                if (!In(cell.X, cell.Y) || _zone[I(cell.X, cell.Y)] != ZSide) continue;
                bool on = working < MaxWorkingLamps && _rng.Chance(0.72f);
                if (!TryProp(on ? "lamp" : "lamp_broken", cell, ZSide)) continue;
                if (on)
                {
                    working++;
                    P.Lights.Add(new LightSpec
                    {
                        Pos = new Vector2(cell.X * 16 + 13, cell.Y * 16 + 10), // au sol, sous la tête de la lampe
                        // Sodium orangé ; un sur cinq grésille, quelques-uns agonisent.
                        Color = new Color(1f, 0.70f, 0.38f), Energy = 2.3f, Radius = 150f, Shadow = true,
                        Anim = (byte)(_rng.Chance(0.2f) ? 1 : _rng.Chance(0.08f) ? 5 : 0),
                    });
                }
            }
        }
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                byte z = _zone[I(x, y)];
                var c = new Vector2I(x, y);
                float r = _rng.Float();
                if (z == ZSide)
                {
                    if (r < 0.006f) TryProp("hydrant", c, ZSide);
                    else if (r < 0.014f) TryProp("trashcan", c, ZSide);
                    else if (r < 0.026f) TryProp("trashbags", c, ZSide);
                    else if (r < 0.03f) TryProp("debris", c, ZSide);
                }
                else if (z == ZAlley)
                {
                    bool nearWall = Neighbors4(c).Any(n => In(n.X, n.Y) && _zone[I(n.X, n.Y)] == ZBuild);
                    if (nearWall && r < 0.12f) TryProp("dumpster", c, ZAlley);
                    else if (r < 0.1f) TryProp(_rng.Chance(0.5f) ? "trashbags" : "debris", c, ZAlley);
                }
                else if (z == ZRoad && P.RoadCover[I(x, y)] == 1)
                {
                    if (r < 0.0025f) TryProp("barrier", c, ZRoad);
                    else if (r < 0.005f) TryProp("cone", c, ZRoad);
                    else if (r < 0.0065f) TryProp("stretcher", c, ZRoad);
                }
                if ((z == ZRoad || z == ZSide) && r > 0.993f) P.BloodPools.Add((new Vector2(x * 16 + 8, y * 16 + 8), 1));
            }
    }

    // ------------------------------------------------------------------ épaves

    private bool TryCar(string id, Vector2 pos, float rot)
    {
        rot = CarArt.DirAngle(CarArt.DirIndex(rot)); // l'emprise doit correspondre au sprite pré-rendu
        var size = PropCatalog.CarSize(id);
        var cells = new HashSet<Vector2I>();
        var basis = Transform2D.Identity.Rotated(rot);
        for (float u = -size.X / 2f + 2; u <= size.X / 2f - 2; u += 3f)
            for (float v = -size.Y / 2f + 2; v <= size.Y / 2f - 2; v += 3f)
            {
                var wp = pos + basis.BasisXform(new Vector2(u, v));
                cells.Add(GameConst.ToCell(wp));
            }
        foreach (var c in cells)
        {
            if (!In(c.X, c.Y)) return false;
            int k = I(c.X, c.Y);
            byte z = _zone[k];
            if (P.Reserved[k] || P.Structs[k].Has || (z != ZRoad && z != ZPark && z != ZSide)) return false;
        }
        foreach (var c in cells) { int k = I(c.X, c.Y); P.Reserved[k] = true; P.PropBlock[k] = 1; }
        P.Cars.Add(new CarSpec { Id = id, Pos = pos, Rot = rot });
        return true;
    }

    private void PlaceCars()
    {
        string[] pool = { "car_police", "car_police", "car_taxi", "car_taxi", "car_sedan0", "car_sedan1", "car_sedan2", "car_sedan2", "car_ambulance", "truck_flipped" };
        foreach (var r in _roads)
        {
            if (r.Alley) continue;
            int n = (int)(r.Length / (r.Main ? 16f : 22f));
            for (int k = 0; k < n; k++)
            {
                int i = _rng.Range(2, r.Pts.Count - 3);
                var p = r.Pts[i];
                if (!In((int)p.X, (int)p.Y) || P.RoadCover[I((int)p.X, (int)p.Y)] != 1) continue;
                var d = r.Dir[i];
                var perp = new Vector2(-d.Y, d.X);
                bool lane = _rng.Chance(0.5f);
                var pos = (p + perp * r.Half * (lane ? 0.45f : -0.45f)) * 16f;
                float rot = Mathf.Atan2(d.Y, d.X) + Mathf.Pi / 2 + (lane ? Mathf.Pi : 0);
                float roll = _rng.Float();
                if (roll < 0.35f) rot += _rng.Signed() * 0.12f;                                   // garée / arrêtée dans l'axe
                else if (roll < 0.7f) rot += (_rng.Chance(0.5f) ? 1 : -1) * _rng.Range(1, 3) * (Mathf.Tau / 16); // de biais (22° / 45°)
                else if (roll < 0.82f) rot += Mathf.Pi / 2 * (_rng.Chance(0.5f) ? 1 : -1);        // en travers de la voie
                else rot = _rng.Float() * Mathf.Tau;                                                // accident : orientation libre
                TryCar(_rng.Pick(pool), pos, rot);
            }
        }
    }

    // ------------------------------------------------------------------ apparition

    /// <summary>
    /// Sources de lumière d'ambiance : gyrophares des voitures de police / ambulances, épaves en feu,
    /// enseignes néon devant les commerces, fenêtres éclairées de l'intérieur, feux de poubelle dans les ruelles.
    /// </summary>
    private void AmbientLights()
    {
        // ---------- véhicules
        int sirens = 0, fires = 0;
        foreach (var car in P.Cars)
        {
            if ((car.Id == "car_police" || car.Id == "car_ambulance") && sirens < 6 && _rng.Chance(0.75f))
            {
                sirens++;
                bool police = car.Id == "car_police";
                P.Lights.Add(new LightSpec
                {
                    Pos = car.Pos, Anim = 3, Energy = 1.1f, Radius = 85f, Shadow = true,
                    Color = police ? new Color(1f, 0.12f, 0.1f) : new Color(1f, 0.2f, 0.15f),
                    Color2 = police ? new Color(0.15f, 0.3f, 1f) : new Color(0.9f, 0.9f, 1f),
                });
            }
            else if (fires < 5 && _rng.Chance(car.Id == "truck_flipped" ? 0.6f : 0.22f))
            {
                fires++;
                P.Fires.Add((car.Pos + new Vector2(0, -12), 1f)); // flammes sur le capot / la caisse
                P.Lights.Add(new LightSpec
                {
                    Pos = car.Pos, Anim = 2, Energy = 1.35f, Radius = 130f, Shadow = true,
                    Color = new Color(1f, 0.5f, 0.18f),
                });
            }
        }

        // ---------- enseignes néon devant les entrées
        Color[] neon = { new(1f, 0.2f, 0.65f), new(0.2f, 0.9f, 1f), new(0.4f, 1f, 0.35f), new(1f, 0.55f, 0.1f) };
        foreach (var b in P.Buildings)
        {
            float chance = b.Type is BuildingType.Shop ? 0.9f : b.Type is BuildingType.Hospital or BuildingType.Police ? 0.7f : 0.35f;
            if (!_rng.Chance(chance)) continue;
            var d = b.MainDoor;
            foreach (var dir in new[] { Vector2I.Down, Vector2I.Up, Vector2I.Left, Vector2I.Right })
            {
                var o = d + dir;
                if (!In(o.X, o.Y) || P.BuildingId[P.Idx(o.X, o.Y)] >= 0) continue;
                var col = b.Type == BuildingType.Hospital ? new Color(0.3f, 1f, 0.45f)
                        : b.Type == BuildingType.Police ? new Color(0.35f, 0.55f, 1f)
                        : neon[_rng.Next(neon.Length)];
                P.Lights.Add(new LightSpec
                {
                    Pos = GameConst.CellCenter(d) + new Vector2(dir.X, dir.Y) * 14f,
                    Color = col, Energy = 1.0f, Radius = 75f, Shadow = true, Anim = (byte)(_rng.Chance(0.3f) ? 1 : 0),
                });
                break;
            }
        }

        // ---------- fenêtres éclairées de l'intérieur (la lumière déborde sur la rue)
        int lit = 0;
        for (int l = 0; l < P.L && lit < 28; l++)
            for (int y = 1; y < H - 1 && lit < 28; y++)
                for (int x = 1; x < W - 1 && lit < 28; x++)
                {
                    var s = P.Structs[P.Idx(x, y, l)];
                    if (!s.Has || s.Kind != StructKind.Window || !s.Exterior || s.State == StructState.Destroyed || !_rng.Chance(0.14f)) continue;
                    foreach (var dir in new[] { Vector2I.Down, Vector2I.Up, Vector2I.Left, Vector2I.Right })
                    {
                        int k = P.Idx(x + dir.X, y + dir.Y, l);
                        if (P.BuildingId[k] < 0 || !P.Floor[k] || P.Structs[k].Has) continue;
                        bool warm = _rng.Chance(0.6f);
                        P.Lights.Add(new LightSpec
                        {
                            Pos = GameConst.CellCenter(x + dir.X, y + dir.Y) + new Vector2(dir.X, dir.Y) * 6f,
                            Level = l,
                            Color = warm ? new Color(1f, 0.78f, 0.5f) : new Color(0.7f, 0.85f, 1f),
                            Energy = 0.9f, Radius = 80f, Shadow = true, Anim = (byte)(warm ? 0 : (_rng.Chance(0.4f) ? 1 : 0)),
                        });
                        lit++;
                        break;
                    }
                }

        // ---------- feux de poubelle (ruelles, places, terrains vagues)
        int trash = 0;
        for (int tries = 0; tries < 4000 && trash < 5; tries++)
        {
            int x = _rng.Range(2, W - 3), y = _rng.Range(2, H - 3);
            byte z = _zone[I(x, y)];
            if (z is not (ZAlley or ZPlaza or ZLot or ZYard) || !P.FreeOutdoor(x, y) || P.PropBlock[P.Idx(x, y)] != 0) continue;
            trash++;
            var pos = GameConst.CellCenter(x, y);
            P.Fires.Add((pos, 0.6f));
            P.Lights.Add(new LightSpec { Pos = pos, Anim = 2, Energy = 1.15f, Radius = 95f, Shadow = true, Color = new Color(1f, 0.55f, 0.2f) });
        }
    }

    private void ChooseSpawns()
    {
        var center = new Vector2(W / 2f, H / 2f);
        foreach (var b in P.Buildings.Where(b => b.Type is BuildingType.Shop or BuildingType.Apartment or BuildingType.Warehouse)
                                     .OrderBy(b => new Vector2(b.MainDoor.X, b.MainDoor.Y).DistanceTo(center)))
        {
            var room = b.Rooms.FirstOrDefault(r => r.IsEntrance) ?? b.Rooms.OrderByDescending(r => r.Cells.Count).FirstOrDefault();
            if (room == null) continue;
            var free = room.Cells.Where(c => P.PropBlock[I(c.X, c.Y)] == 0 && !P.Structs[I(c.X, c.Y)].Has)
                                 .OrderBy(c => c.DistanceSquaredTo(b.MainDoor)).Take(4).ToList();
            if (free.Count < 4) continue;
            P.SquadCells.AddRange(free);
            break;
        }
        if (P.SquadCells.Count < 4)
        {
            P.SquadCells.Clear();
            for (int k = 0; k < W * H && P.SquadCells.Count < 4; k++)
            {
                var c = new Vector2I(k % W, k / W);
                if (_zone[k] == ZSide && !P.Reserved[k] && c.DistanceTo(new Vector2I(W / 2, H / 2)) < 20) P.SquadCells.Add(c);
            }
        }
        var squad = P.SquadCells.Count > 0 ? (Vector2)P.SquadCells[0] : center;
        var cands = new List<Vector2>();
        foreach (var r in _roads.Where(r => r.Main))
            foreach (var p in r.Pts)
            {
                if (!In((int)p.X, (int)p.Y)) continue;
                float d = p.DistanceTo(squad);
                if (d > 16 && d < 30 && P.RoadCover[I((int)p.X, (int)p.Y)] == 1 && !P.Reserved[I((int)p.X, (int)p.Y)]) cands.Add(p);
            }
        P.FlarePos = (cands.Count > 0 ? cands[_rng.Next(cands.Count)] : squad + new Vector2(20, 0)) * 16f;
    }

    // ================================================================== instanciation (nœuds Godot)

    /// <summary>Construit la scène (un <see cref="LevelLayer"/> par étage) à partir du plan et renvoie la grille de jeu.</summary>
    /// <summary>Charge les étages dans la scène à la demande (créé par <see cref="Instantiate"/>).</summary>
    public LevelStreamer Streamer { get; private set; }

    /// <summary>
    /// Crée la grille d'exécution et la scène du rez-de-chaussée. Les étages existent tout de suite pour la simulation
    /// (structures, coûts, escaliers : la horde et les chemins y fonctionnent), mais leurs nœuds ne rejoignent la scène
    /// que lorsqu'on les regarde ou qu'un soldat y entre : 60 tours de 35 étages ne se créent pas d'un coup.
    /// </summary>
    public CityGrid Instantiate(CityPlan plan, LevelLayer[] levels)
    {
        var grid = new CityGrid(plan.W, plan.H, plan.L);
        Array.Copy(plan.Fam, grid.GroundFam, plan.Fam.Length);
        Array.Copy(plan.Var, grid.GroundVar, plan.Var.Length);
        Array.Copy(plan.Floor, grid.Floor, plan.Floor.Length);
        Array.Copy(plan.BuildingId, grid.BuildingId, plan.BuildingId.Length);
        Array.Copy(plan.PropBlock, grid.PropBlock, plan.PropBlock.Length);
        Array.Copy(plan.StairUp, grid.StairUp, plan.StairUp.Length);
        Array.Copy(plan.Flight, grid.Flight, plan.Flight.Length);
        grid.BaseLink = plan.BaseLink;
        for (int y = 0; y < plan.H; y++)
            for (int x = 0; x < plan.W; x++)
            {
                int k = plan.Idx(x, y, 0);
                levels[0].Ground.SetCell(new Vector2I(x, y), GroundTiles.GroundSourceId, GroundTiles.Coords(plan.Fam[k], plan.Var[k]));
            }

        // Structures de tous les étages (objets seuls, hors scène) : la simulation lit leur état partout.
        for (int l = 0; l < plan.L; l++)
            for (int y = 0; y < plan.H; y++)
                for (int x = 0; x < plan.W; x++)
                {
                    int k = plan.Idx(x, y, l);
                    var s = plan.Structs[k];
                    if (!s.Has) continue;
                    var ds = DestructibleStructure.Create(new Vector2I(x, y), l, s.Kind, s.Mat, s.Variant, s.Exterior);
                    ds.State = s.State;
                    if (s.State == StructState.Damaged) ds.Hp = ds.MaxHp * 0.45f;
                    if (s.State == StructState.Destroyed) ds.Hp = 0;
                    if (s.Boarded) ds.PlankHp = DestructibleStructure.PlankMaxHp * 0.7f;
                    grid.Structs[k] = ds;
                    if (s.Kind == StructKind.Door) grid.Doors.Add(ds);
                }
        grid.Live = new bool[Math.Max(1, plan.Buildings.Count) * plan.L];
        // Rez-de-chaussée : dans la scène (l'auto-tiling lit les voisins dans _Ready). Étages : forme seule.
        foreach (var ds in grid.Structs)
        {
            if (ds == null) continue;
            if (ds.Level == 0) levels[0].Entities.AddChild(ds); else ds.InitShape();
        }

        var loot = new Dictionary<int, LootItem>();
        for (int i = 0; i < plan.Props.Count; i++)
        {
            var p = plan.Props[i];
            var def = PropCatalog.Get(p.Id);
            LootItem item = null;
            if (def.Loot != LootType.None)
            {
                item = new LootItem { Cell = p.Cell, Level = p.Level, Type = def.Loot };
                grid.Loot.Add(item);
                loot[i] = item;
            }
            if (p.Level == 0) AddProp(p, levels, item);
        }

        foreach (var c in plan.Cars) if (c.Level == 0) AddCar(c, levels); // celles des parkings arrivent avec leur sous-sol

        foreach (var (pos, size) in plan.Fires) levels[0].Entities.AddChild(FireFx.Create(pos, size, 0));

        foreach (var l in plan.Lights) if (l.Level == 0) AddLight(l, grid, levels);

        var cols = new TileMapLayer[plan.L];
        for (int l = 0; l < plan.L; l++) cols[l] = levels[l].Collision;
        grid.BuildNavigation(cols);
        Streamer = new LevelStreamer(plan, grid, levels, loot);
        return grid;
    }

    public static void AddCar(CarSpec c, LevelLayer[] levels)
    {
        levels[c.Level].Entities.AddChild(new Sprite2D
        {
            Texture = SpriteAtlas.Texture,
            RegionEnabled = true,
            RegionRect = SpriteAtlas.Region(CarArt.Key(c.Id, CarArt.DirIndex(c.Rot))),
            Offset = CarArt.Offset(c.Id, CarArt.DirIndex(c.Rot)),
            Position = c.Pos,
            Scale = new Vector2(1, GameConst.Up),
            LightMask = GameConst.LightLayer(c.Level),
        });
    }

    private static CanvasItemMaterial _glowMat;

    public static Sprite2D AddProp(PropSpec p, LevelLayer[] levels, LootItem item)
    {
        var def = PropCatalog.Get(p.Id);
        var lv = levels[p.Level];
        var spr = new Sprite2D
        {
            Texture = SpriteAtlas.Texture,
            RegionEnabled = true,
            RegionRect = SpriteAtlas.Region("p_" + p.Id),
            Centered = false,
            FlipH = p.FlipH,
            Offset = new Vector2(0, -def.SpriteH),
            Position = new Vector2(p.Cell.X * 16, (p.Cell.Y + def.Fh) * 16) + p.Jitter,
            LightMask = GameConst.LightLayer(p.Level),
        };
        if (def.StairRise > 0)
        {
            // Volée en volume : triée au nord de son emprise (devant le mur du fond, derrière qui la gravit).
            spr.Position = new Vector2(p.Cell.X * 16, p.Cell.Y * 16 + 0.5f);
            spr.Offset = new Vector2(0, -def.StairRise);
        }
        if (!def.FloorLevel) spr.Scale = new Vector2(1, GameConst.Up);
        if (def.Glow)
        {
            // Enseigne : elle émet sa propre lumière (hors éclairage de scène) et déborde du blanc, d'où le halo.
            spr.Material = _glowMat ??= new CanvasItemMaterial { LightMode = CanvasItemMaterial.LightModeEnum.Unshaded };
            spr.Modulate = new Color(1.7f, 1.7f, 1.7f);
        }
        (def.FloorLevel ? lv.FloorDecor : lv.Entities).AddChild(spr);
        if (item != null) item.Sprite = spr;
        return spr;
    }

    public static PointLight2D AddLight(LightSpec l, CityGrid grid, LevelLayer[] levels)
    {
        // Une lampe posée dans l'épaisseur d'une cloison serait « dans » son occluder : tout serait dans l'ombre sauf
        // deux cônes le long du mur. On la décale de quelques pixels vers le côté libre.
        var lp = l.Pos;
        if (l.Shadow && grid.BulletSolidAt(lp.X, lp.Y, l.Level))
            foreach (var off in new[] { new Vector2(6, 0), new Vector2(-6, 0), new Vector2(0, 6), new Vector2(0, -6), new Vector2(6, 6), new Vector2(-6, 6) })
                if (!grid.BulletSolidAt(lp.X + off.X, lp.Y + off.Y, l.Level)) { lp += off; break; }
        var light = new FlickerLight
        {
            Position = lp,
            Texture = CharacterArt.RadialTex,
            TextureScale = l.Radius / 128f,
            Color = l.Color,
            Energy = l.Energy,
            BaseEnergy = l.Energy,
            Flicker = l.Flicker,
            Mode = l.Anim != 0 ? l.Anim : (byte)(l.Flicker ? 1 : 0),
            Color2 = l.Color2,
            ShadowEnabled = l.Shadow,
            ShadowFilter = Light2D.ShadowFilterEnum.Pcf5,
            ShadowFilterSmooth = 1.5f,
            ShadowColor = new Color(0, 0, 0, 1),
            RangeItemCullMask = GameConst.LightLayer(l.Level),
            ShadowItemCullMask = GameConst.LightLayer(l.Level),
        };
        levels[l.Level].Lights.AddChild(light);
        return light;
    }
}
