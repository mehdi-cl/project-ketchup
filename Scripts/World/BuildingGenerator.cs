using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>
/// Transforme une emprise irrégulière (L, U, T, décrochés...) en bâtiment complet sur un ou plusieurs étages :
/// murs extérieurs, découpe intérieure (couloir + partition récursive) propre à chaque étage, portes intérieures
/// formant un arbre couvrant (aucune pièce inaccessible), entrée principale côté trottoir, fenêtres, dégâts initiaux,
/// cage d'escalier alignée verticalement (jamais murée, toujours reliée), puis habillage par <see cref="RoomModule"/>.
/// </summary>
public sealed class BuildingGenerator
{
    // codes locaux
    private const byte Out = 0, ExtWall = 1, Floor = 2, IntWall = 3, IntDoor = 4, Win = 5, ExtDoor = 6, Stair = 7,
        DiagUp = 8, DiagDn = 9, IDiagUp = 10, IDiagDn = 11; // murs en diagonale (extérieurs / intérieurs)

    private readonly CityPlan P;
    private Rng _rng;

    private int _x0, _y0, _w, _h, _lvl;
    private bool[] _foot;
    private byte[] _code;
    private bool[] _corr, _keep, _shopFront, _exitDoor;
    private int[] _room;
    private Vector2I _stairL = new(-1, -1); // cellule locale de l'escalier d'appoint (bâtiment trop étroit pour une cage)
    // Cage d'escalier : cadre de murs de _cw x 6 cellules en (_cx, _cy), identique à tous les étages.
    // Colonnes : mur, volée A, mur, volée B, mur [, gaine d'ascenseur x2, mur]. Rangées : mur, palier nord, volées x2, palier sud, mur.
    private int _cx = -1, _cy, _cw;
    private bool[] _coreMask;
    private readonly List<int> _elev = new();
    private bool HasCore => _cx >= 0;
    private const int B = GameConst.Basement;
    private int Wd = 4;                                    // largeur de la rampe en cellules (4, ou 3 faute de place)
    private int RampLen = 12;                              // rampe douce : un niveau descendu sur douze cellules (9 ou 6 faute de place)
    private bool _base;                                    // parking en sous-sol
    private int _rx = -1, _ry, _rox, _roy;                 // rampe : origine en travers, rang de la façade, direction de la rue
    private bool[] _rampMask;
    private bool Even => _lvl != B && _lvl % 2 == 0;
    private bool Masked(int li) => _coreMask[li] || (_rampMask[li] && (_lvl == 0 || _lvl == B));
    private bool _cabin;                                   // ascenseur en service : cabine réelle dans la gaine
    private readonly List<(int li, byte code)> _chamfer = new(); // pans coupés de l'emprise
    private readonly List<int> _chamferFloor = new();

    public BuildingGenerator(CityPlan plan, Rng rng) { P = plan; _rng = rng; }

    private int L(int lx, int ly) => ly * _w + lx;
    private byte C(int lx, int ly) => (uint)lx < (uint)_w && (uint)ly < (uint)_h ? _code[L(lx, ly)] : Out;
    private int WI(int lx, int ly) => P.Idx(lx + _x0, ly + _y0, _lvl);
    private static bool WallLike(byte c) => c is ExtWall or Win or ExtDoor;

    public static int FloorsFor(BuildingType t, int area, Rng rng) => t switch
    {
        BuildingType.Office => CityPlan.MaxFloors, // les plus hautes tours
        BuildingType.Hospital => rng.Range(32, 36),
        BuildingType.Police => rng.Range(30, 33),
        BuildingType.Apartment => area >= 240 ? rng.Range(34, 40) : rng.Range(30, 38),
        BuildingType.Warehouse => rng.Range(30, 33),
        _ => rng.Range(30, 37), // boutique au rez-de-chaussée, logements au-dessus
    };

    public BuildingInfo Generate(int id, BuildingType type, List<Vector2I> cells, int floors)
    {
        floors = Math.Clamp(floors, 1, CityPlan.MaxFloors);
        var info = new BuildingInfo { Id = id, Type = type, Cells = cells, Floors = floors };
        _x0 = cells.Min(c => c.X) - 1; _y0 = cells.Min(c => c.Y) - 1;
        _w = cells.Max(c => c.X) - _x0 + 2; _h = cells.Max(c => c.Y) - _y0 + 2;
        int n = _w * _h;
        _foot = new bool[n];
        foreach (var c in cells) _foot[L(c.X - _x0, c.Y - _y0)] = true;
        _keep = new bool[n];
        ChamferFootprint(cells);
        _stairL = new Vector2I(-1, -1);
        _cx = -1;
        _coreMask = new bool[n];
        _rampMask = new bool[n];
        _base = false; _rx = -1;
        var mainRng = _rng;
        var used = new HashSet<string>();
        Vector2I mainDoor = new(_w / 2, _h / 2);

        for (int pass = 0; pass <= floors; pass++)
        {
            int lvl = pass < floors ? pass : B; // dernier passage : le sous-sol
            if (lvl == B && !_base) break;
            _lvl = lvl;
            _code = new byte[n];
            _corr = new bool[n];
            _room = new int[n];
            _shopFront = new bool[n];
            _exitDoor = new bool[n];
            for (int i = 0; i < n; i++) if (_foot[i]) _code[i] = Floor;
            for (int ly = 0; ly < _h; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    if (_code[L(lx, ly)] != Floor) continue;
                    bool edge = false;
                    for (int dy = -1; dy <= 1 && !edge; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            if (C(lx + dx, ly + dy) == Out) { edge = true; break; }
                    if (edge) _code[L(lx, ly)] = ExtWall;
                }
            foreach (var (li, code) in _chamfer) _code[li] = code;
            foreach (int li in _chamferFloor) _code[li] = Floor;

            // Le plan d'étage se tire sur une graine propre au bâtiment : mêmes cloisons d'un étage au suivant
            // (plateau type, renouvelé tous les 8 étages), au lieu d'un labyrinthe différent à chaque palier.
            _rng = new Rng(unchecked(P.Seed * 7919 + id * 131 + (lvl == 0 ? 0 : 1 + (lvl - 1) / 8)));
            if (lvl == 0 && floors > 1)
            {
                // Parking souterrain sous les grands immeubles : la cage y descend, une rampe y mène depuis la rue.
                // La rampe est exigeante (un pan de façade droit, de la profondeur) : on la place d'abord, la cage
                // s'installe ensuite autour. Si la cage n'y trouve plus sa place, on renonce à la rampe.
                bool want = type != BuildingType.Shop && cells.Count >= 150;
                ChooseCore();
                if (want && HasCore) ChooseRamp();
                if (want && HasCore && _rx < 0)
                {
                    // Aucune rampe ne tient autour de la cage : second essai, la rampe d'abord et la cage autour d'elle.
                    // On ne le garde que si la cage retrouve une place ; sinon on revient à la cage d'origine, sans rampe.
                    var clean = (byte[])_code.Clone();
                    var (scx, scy, scw, scab) = (_cx, _cy, _cw, _cabin);
                    var sMask = (bool[])_coreMask.Clone(); var sKeep = (bool[])_keep.Clone();
                    _cx = -1; Array.Clear(_coreMask); Array.Clear(_keep);
                    ChooseRamp();
                    if (_rx >= 0)
                    {
                        StampRamp();
                        for (int k = 1; k <= 2; k++)   // le pied de rampe (dégagé au sous-sol) reste hors de la cage
                            for (int a = -1; a <= Wd + 2; a++) { var (x, y) = RC(a, RampLen + k); if (C(x, y) == Floor) _code[L(x, y)] = Stair; }
                        ChooseCore();
                        _code = clean;
                    }
                    if (!HasCore)
                    {
                        _rx = -1; Array.Clear(_rampMask);
                        (_cx, _cy, _cw, _cabin) = (scx, scy, scw, scab);
                        _coreMask = sMask; _keep = sKeep;
                    }
                }
                _base = want && HasCore;
            }
            _elev.Clear();
            // La rampe d'abord : la porte du palier se choisit en voyant ses voiles, jamais contre eux.
            if (_rx >= 0 && (lvl == 0 || lvl == B)) StampRamp();
            if (HasCore) StampCore(floors);
            int roomCount;
            if (lvl == B) roomCount = FloodRooms(); // plateau libre : ni cloisons, ni fenêtres
            else
            {
                Partition(type);
                roomCount = FloodRooms();
                MergeTinyRooms(ref roomCount);
                if (HasCore && OpenCoreDoor()) roomCount = FloodRooms();
                InteriorDoors(roomCount);
                if (lvl == 0) { mainDoor = ExteriorDoors(type); ClearDoorFronts(); }
                Windows(type);
                if (lvl == 0 && floors > 1 && !HasCore) ChooseStairs();
                ChamferRooms();
                if (RepairFloor()) roomCount = FloodRooms();
            }
            _rng = mainRng;
            if (lvl == 0) NeonSigns(type);
            WriteStructures(id, type);
            var rooms = BuildRooms(info, mainDoor, roomCount);
            MarkStairs(info, floors);
            if (lvl == B) DecorateBasement(rooms); else Decorate(rooms, type, used, mainDoor);
            GroundUnderWalls();
        }
        info.Basement = _base;
        if (_rx >= 0) { var (tx, ty) = RC(1, 0); info.Ramp = new Vector2I(tx + _x0, ty + _y0); info.RampDir = new Vector2I(_rox, _roy); info.RampLen = RampLen; info.RampWidth = Wd; }
        info.MainDoor = new Vector2I(mainDoor.X + _x0, mainDoor.Y + _y0);
        if (_stairL.X >= 0) info.Stairs = new Vector2I(_stairL.X + _x0, _stairL.Y + _y0);
        if (HasCore) info.Stairs = new Vector2I(_cx + 1 + _x0, _cy + 2 + _y0);
        return info;
    }

    // ------------------------------------------------------------------ partition

    /// <summary>
    /// Pans coupés : un angle de l'emprise sur deux ou trois est tronqué à 45°. Les cellules de l'angle sont rendues à
    /// la rue, la diagonale porte un mur oblique — la tour n'est plus une boîte.
    /// </summary>
    private void ChamferFootprint(List<Vector2I> cells)
    {
        _chamfer.Clear(); _chamferFloor.Clear();
        bool Foot(int x, int y) => (uint)x < (uint)_w && (uint)y < (uint)_h && _foot[L(x, y)];
        int max = Math.Min(6, Math.Min(_w, _h) / 3);
        if (max < 3) return;
        foreach (var (sx, sy) in new[] { (1, 1), (-1, 1), (1, -1), (-1, -1) })
        {
            if (!_rng.Chance(0.45f)) continue;
            int n = _rng.Range(3, max);
            int cx = sx > 0 ? 1 : _w - 2, cy = sy > 0 ? 1 : _h - 2;
            bool full = true;
            for (int j = 0; j <= n + 2 && full; j++)
                for (int i = 0; i <= n + 2; i++)
                    if (!Foot(cx + i * sx, cy + j * sy)) { full = false; break; }
            if (!full) continue;
            byte code = sx * sy > 0 ? DiagUp : DiagDn;
            for (int j = 0; j <= n + 1; j++)
                for (int i = 0; i <= n + 1; i++)
                {
                    int x = cx + i * sx, y = cy + j * sy, s = i + j;
                    if (s < n)
                    {
                        _foot[L(x, y)] = false;
                        cells.Remove(new Vector2I(x + _x0, y + _y0));
                        P.SetGround(x + _x0, y + _y0, GF.Sidewalk, 0);
                    }
                    else if (s == n && i > 0 && j > 0) _chamfer.Add((L(x, y), code));
                    else if (s == n + 1 && i > 0 && j > 0) _chamferFloor.Add(L(x, y));
                }
        }
    }

    /// <summary>
    /// Angles de pièce en pan coupé : dans les grandes pièces, un coin sur trois est fermé par une cloison oblique.
    /// Jamais près d'une porte ou d'une fenêtre, jamais dans un couloir.
    /// </summary>
    /// <summary>Nombre de cellules de plancher joignables de proche en proche (portes et volées comprises) depuis la première.</summary>
    private int FloorReach()
    {
        int start = Array.IndexOf(_code, Floor);
        if (start < 0) return 0;
        var seen = new bool[_code.Length];
        var q = new Queue<int>();
        q.Enqueue(start); seen[start] = true;
        int count = 0;
        while (q.Count > 0)
        {
            int k = q.Dequeue();
            if (_code[k] == Floor) count++;
            foreach (var (dx, dy) in Dirs4)
            {
                int nx = k % _w + dx, ny = k / _w + dy;
                if (!(C(nx, ny) is Floor or IntDoor or ExtDoor or Stair) || seen[L(nx, ny)]) continue;
                seen[L(nx, ny)] = true; q.Enqueue(L(nx, ny));
            }
        }
        return count;
    }

    /// <summary>
    /// Dernier filet : cage, cloisons et pans coupés peuvent, combinés, enclaver un morceau d'étage (une cloison posée
    /// contre le mur de la cage, par exemple). Tant que le plancher n'est pas d'un seul tenant, on perce les cloisons
    /// par le plus court chemin entre le morceau principal et un morceau isolé. Vrai si quelque chose a été percé.
    /// </summary>
    private bool RepairFloor()
    {
        bool changed = false;
        bool Walk(byte c) => c is Floor or IntDoor or ExtDoor or Stair;
        for (int pass = 0; pass < 8; pass++)
        {
            var comp = new int[_code.Length];
            var sizes = new List<int>();
            var q = new Queue<int>();
            for (int i = 0; i < _code.Length; i++)
            {
                if (comp[i] != 0 || !Walk(_code[i])) continue;
                int id = sizes.Count + 1, n = 0;
                comp[i] = id; q.Enqueue(i);
                while (q.Count > 0)
                {
                    int k = q.Dequeue(); n++;
                    foreach (var (dx, dy) in Dirs4)
                    {
                        int nx = k % _w + dx, ny = k / _w + dy;
                        if (!Walk(C(nx, ny)) || comp[L(nx, ny)] != 0) continue;
                        comp[L(nx, ny)] = id; q.Enqueue(L(nx, ny));
                    }
                }
                sizes.Add(n);
            }
            if (sizes.Count <= 1) break;
            int main = sizes.IndexOf(sizes.Max()) + 1;
            // Parcours en largeur depuis le morceau principal, à travers les cloisons perçables, jusqu'à un autre morceau.
            var from = new int[_code.Length];
            Array.Fill(from, -2);
            for (int i = 0; i < _code.Length; i++) if (comp[i] == main) { from[i] = -1; q.Enqueue(i); }
            int hit = -1;
            while (q.Count > 0 && hit < 0)
            {
                int k = q.Dequeue();
                foreach (var (dx, dy) in Dirs4)
                {
                    int nx = k % _w + dx, ny = k / _w + dy;
                    byte c = C(nx, ny);
                    if (c == Out || from[L(nx, ny)] != -2) continue;
                    int j = L(nx, ny);
                    if (Walk(c)) { from[j] = k; hit = j; break; }
                    if (!(c is IntWall or IDiagUp or IDiagDn) || Masked(j)) continue;
                    from[j] = k; q.Enqueue(j);
                }
            }
            q.Clear();
            if (hit < 0) break;
            for (int k = from[hit]; k >= 0 && comp[k] != main; k = from[k]) { _code[k] = Floor; changed = true; }
        }
        return changed;
    }

    private void ChamferRooms()
    {
        int reach = FloorReach();
        var size = new Dictionary<int, int>();
        for (int i = 0; i < _room.Length; i++) if (_room[i] >= 0 && _code[i] == Floor) size[_room[i]] = size.GetValueOrDefault(_room[i]) + 1;
        bool Solid(int x, int y) => C(x, y) is IntWall or ExtWall;
        bool Free(int x, int y)
        {
            if (C(x, y) != Floor || _keep[L(x, y)] || _corr[L(x, y)] || InCore(x, y) || (x == _stairL.X && y == _stairL.Y)) return false;
            foreach (var (dx, dy) in Dirs4) if (C(x + dx, y + dy) is IntDoor or ExtDoor or Win) return false;
            return true;
        }
        for (int y = 2; y < _h - 2; y++)
            for (int x = 2; x < _w - 2; x++)
            {
                if (C(x, y) != Floor || _room[L(x, y)] < 0 || size.GetValueOrDefault(_room[L(x, y)]) < 28) continue;
                foreach (var (sx, sy) in new[] { (1, 1), (-1, 1), (1, -1), (-1, -1) })
                {
                    if (!Solid(x - sx, y) || !Solid(x, y - sy) || !Solid(x + sx, y - sy) || !Solid(x - sx, y + sy)) continue;
                    if (!Free(x, y) || !Free(x + sx, y) || !Free(x, y + sy) || C(x + sx, y + sy) != Floor) continue;
                    if (Rng.Hash01(x + _x0, y + _y0, P.Seed + 31) > 0.4f) continue; // même coin à tous les étages du plateau
                    byte code = sx * sy > 0 ? IDiagUp : IDiagDn;
                    _code[L(x, y)] = IntWall;
                    _code[L(x + sx, y)] = code;
                    _code[L(x, y + sy)] = code;
                    // Le pan coupé ne doit jamais boucher un passage : s'il isole un morceau de l'étage, on y renonce.
                    if (FloorReach() < reach - 3) { _code[L(x, y)] = Floor; _code[L(x + sx, y)] = Floor; _code[L(x, y + sy)] = Floor; continue; }
                    reach -= 3;
                    break;
                }
            }
    }

    private void Partition(BuildingType type)
    {
        (int maxArea, int maxDim) = type switch
        {
            BuildingType.Hospital => (30, 8),
            BuildingType.Police => (32, 8),
            BuildingType.Office => (56, 11),
            BuildingType.Shop => (48, 10),
            BuildingType.Apartment => (32, 7),
            _ => (140, 18),
        };
        // Rez-de-chaussée : halls d'accueil, plateaux de commerce — de grands volumes, deux à trois fois les pièces des étages.
        if (_lvl == 0) { maxArea = maxArea * 5 / 2; maxDim += 7; }
        else { maxArea = maxArea * 8 / 5; maxDim += 3; }
        int ix0 = 1, iy0 = 1, ix1 = _w - 2, iy1 = _h - 2;
        bool corridor = type is BuildingType.Hospital or BuildingType.Police or BuildingType.Office ||
                        (type == BuildingType.Apartment && _rng.Chance(0.5f));
        int w = ix1 - ix0 + 1, h = iy1 - iy0 + 1;
        if (corridor && Math.Max(w, h) >= 9 && Math.Min(w, h) >= 10)
        {
            if (w >= h)
            {
                int cy = iy0 + (h - 2) / 2 + _rng.Range(-1, 1);
                Line(true, cy - 1, ix0, ix1);
                Line(true, cy + 2, ix0, ix1);
                for (int x = ix0; x <= ix1; x++) { MarkCorr(x, cy); MarkCorr(x, cy + 1); }
                Split(ix0, iy0, ix1, cy - 2, 0, 0, maxArea, maxDim);
                Split(ix0, cy + 3, ix1, iy1, 0, 0, maxArea, maxDim);
            }
            else
            {
                int cx = ix0 + (w - 2) / 2 + _rng.Range(-1, 1);
                Line(false, cx - 1, iy0, iy1);
                Line(false, cx + 2, iy0, iy1);
                for (int y = iy0; y <= iy1; y++) { MarkCorr(cx, y); MarkCorr(cx + 1, y); }
                Split(ix0, iy0, cx - 2, iy1, 1, 0, maxArea, maxDim);
                Split(cx + 3, iy0, ix1, iy1, 1, 0, maxArea, maxDim);
            }
        }
        else Split(ix0, iy0, ix1, iy1, -1, 0, maxArea, maxDim);
    }

    private void MarkCorr(int lx, int ly) { if (C(lx, ly) == Floor) _corr[L(lx, ly)] = true; }

    /// <summary>Ligne de murs intérieurs (sur le sol seulement, jamais sur le couloir ni sur la cage d'escalier).</summary>
    private void Line(bool horizontal, int pos, int a0, int a1)
    {
        for (int a = a0; a <= a1; a++)
        {
            int lx = horizontal ? a : pos, ly = horizontal ? pos : a;
            if (C(lx, ly) == Floor && !_corr[L(lx, ly)] && !_keep[L(lx, ly)]) _code[L(lx, ly)] = IntWall;
        }
    }

    /// <summary>axisLock : -1 libre, 0 = murs verticaux seulement, 1 = murs horizontaux seulement.</summary>
    private void Split(int x0, int y0, int x1, int y1, int axisLock, int depth, int maxArea, int maxDim)
    {
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        if (w <= 0 || h <= 0 || depth > 9) return;
        int area = 0;
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) if (C(x, y) == Floor) area++;
        if (area <= maxArea && w <= maxDim && h <= maxDim) return;
        bool vertical = axisLock == 0 || (axisLock == -1 && (w > h || (w == h && _rng.Chance(0.5f))));
        int lo = (vertical ? x0 : y0) + 3, hi = (vertical ? x1 : y1) - 3;
        if (hi < lo)
        {
            if (axisLock != -1) return;
            vertical = !vertical;
            lo = (vertical ? x0 : y0) + 3; hi = (vertical ? x1 : y1) - 3;
            if (hi < lo) return;
        }
        int mid = (lo + hi) / 2, span = (hi - lo) / 3;
        int p = Math.Clamp(mid + _rng.Range(-span, span), lo, hi);
        if (vertical)
        {
            Line(false, p, y0, y1);
            Split(x0, y0, p - 1, y1, axisLock, depth + 1, maxArea, maxDim);
            Split(p + 1, y0, x1, y1, axisLock, depth + 1, maxArea, maxDim);
        }
        else
        {
            Line(true, p, x0, x1);
            Split(x0, y0, x1, p - 1, axisLock, depth + 1, maxArea, maxDim);
            Split(x0, p + 1, x1, y1, axisLock, depth + 1, maxArea, maxDim);
        }
    }

    private static readonly (int, int)[] Dirs4 = { (0, -1), (1, 0), (0, 1), (-1, 0) };

    private int FloodRooms()
    {
        Array.Fill(_room, -1);
        _corrRoomCache.Clear();
        int n = 0;
        var q = new Queue<int>();
        for (int i = 0; i < _code.Length; i++)
        {
            if (_code[i] != Floor || _room[i] >= 0) continue;
            _room[i] = n;
            q.Enqueue(i);
            while (q.Count > 0)
            {
                int k = q.Dequeue();
                int kx = k % _w, ky = k / _w;
                foreach (var (dx, dy) in Dirs4)
                {
                    int nx = kx + dx, ny = ky + dy;
                    if (C(nx, ny) != Floor) continue;
                    int j = L(nx, ny);
                    if (_room[j] >= 0) continue;
                    _room[j] = n;
                    q.Enqueue(j);
                }
            }
            n++;
        }
        return n;
    }

    private void MergeTinyRooms(ref int roomCount)
    {
        var size = new int[roomCount];
        for (int i = 0; i < _room.Length; i++) if (_room[i] >= 0) size[_room[i]]++;
        bool changed = false;
        for (int ly = 1; ly < _h - 1; ly++)
            for (int lx = 1; lx < _w - 1; lx++)
            {
                if (C(lx, ly) != IntWall || Masked(L(lx, ly))) continue;
                int a = -1, b = -1;
                if (C(lx - 1, ly) == Floor && C(lx + 1, ly) == Floor) { a = _room[L(lx - 1, ly)]; b = _room[L(lx + 1, ly)]; }
                else if (C(lx, ly - 1) == Floor && C(lx, ly + 1) == Floor) { a = _room[L(lx, ly - 1)]; b = _room[L(lx, ly + 1)]; }
                if (a < 0 || a == b) continue;
                if (size[a] < 4 || size[b] < 4) { _code[L(lx, ly)] = Floor; changed = true; }
            }
        if (changed) roomCount = FloodRooms();
    }

    // ------------------------------------------------------------------ portes

    private int[] _uf;
    private int Find(int a) { while (_uf[a] != a) { _uf[a] = _uf[_uf[a]]; a = _uf[a]; } return a; }

    private void InteriorDoors(int roomCount)
    {
        _uf = Enumerable.Range(0, roomCount).ToArray();
        var cands = new List<(int lx, int ly, int a, int b, bool corr)>();
        for (int ly = 1; ly < _h - 1; ly++)
            for (int lx = 1; lx < _w - 1; lx++)
            {
                if (C(lx, ly) != IntWall || Masked(L(lx, ly))) continue;
                int a = -1, b = -1;
                if (C(lx - 1, ly) == Floor && C(lx + 1, ly) == Floor && C(lx, ly - 1) != Floor && C(lx, ly + 1) != Floor)
                { a = _room[L(lx - 1, ly)]; b = _room[L(lx + 1, ly)]; }
                else if (C(lx, ly - 1) == Floor && C(lx, ly + 1) == Floor && C(lx - 1, ly) != Floor && C(lx + 1, ly) != Floor)
                { a = _room[L(lx, ly - 1)]; b = _room[L(lx, ly + 1)]; }
                if (a < 0 || b < 0 || a == b) continue;
                cands.Add((lx, ly, a, b, IsCorrRoom(a) || IsCorrRoom(b)));
            }
        _rng.Shuffle(cands);
        // Les portes donnant sur le couloir d'abord : toutes les pièces s'ouvrent sur la circulation.
        cands.Sort((p, q) => q.corr.CompareTo(p.corr));
        foreach (var cd in cands)
        {
            if (NearDoor(cd.lx, cd.ly)) continue;
            int ra = Find(cd.a), rb = Find(cd.b);
            if (ra != rb) { _uf[ra] = rb; _code[L(cd.lx, cd.ly)] = IntDoor; }
            else if (_rng.Chance(0.08f)) _code[L(cd.lx, cd.ly)] = IntDoor; // quelques boucles
        }
        // Filet de sécurité : relie les composantes encore isolées par n'importe quel mur mitoyen.
        foreach (var cd in cands)
        {
            int ra = Find(cd.a), rb = Find(cd.b);
            if (ra == rb) continue;
            _uf[ra] = rb;
            _code[L(cd.lx, cd.ly)] = IntDoor;
        }
    }

    private readonly Dictionary<int, bool> _corrRoomCache = new();
    private bool IsCorrRoom(int r)
    {
        if (_corrRoomCache.TryGetValue(r, out var v)) return v;
        int tot = 0, cor = 0;
        for (int i = 0; i < _room.Length; i++) if (_room[i] == r) { tot++; if (_corr[i]) cor++; }
        v = tot > 0 && cor * 2 > tot;
        _corrRoomCache[r] = v;
        return v;
    }

    private bool NearDoor(int lx, int ly)
    {
        foreach (var (dx, dy) in Dirs4) { var c = C(lx + dx, ly + dy); if (c == IntDoor || c == ExtDoor) return true; }
        return false;
    }

    /// <summary>(cellule locale, direction vers l'extérieur) des segments droits de façade.</summary>
    private List<(int lx, int ly, int ox, int oy)> FacadeCells()
    {
        var list = new List<(int, int, int, int)>();
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                if (C(lx, ly) != ExtWall) continue;
                foreach (var (dx, dy) in Dirs4)
                {
                    if (C(lx + dx, ly + dy) != Out || C(lx - dx, ly - dy) != Floor) continue;
                    if (!WallLike(C(lx + dy, ly + dx)) || !WallLike(C(lx - dy, ly - dx))) continue;
                    int wx = lx + _x0 + dx, wy = ly + _y0 + dy;
                    if (!P.In(wx, wy) || P.BuildingId[P.Idx(wx, wy)] >= 0) continue;
                    if (_lvl == 0 && P.Structs[P.Idx(wx, wy)].Has) continue;
                    list.Add((lx, ly, dx, dy));
                }
            }
        return list;
    }

    private bool StreetFacing(int lx, int ly, int dx, int dy)
    {
        int wx = lx + _x0 + dx, wy = ly + _y0 + dy;
        var f = P.FamAt(wx, wy);
        return f == GF.Sidewalk || f == GF.Plaza || P.IsRoad(wx, wy);
    }

    private bool ReachesStreet(int sx, int sy)
    {
        var seen = new HashSet<int>();
        var q = new Queue<Vector2I>();
        q.Enqueue(new Vector2I(sx, sy)); seen.Add(P.Idx(sx, sy));
        while (q.Count > 0 && seen.Count < 1500)
        {
            var c = q.Dequeue();
            if (P.IsRoad(c.X, c.Y) || P.FamAt(c.X, c.Y) == GF.Sidewalk) return true;
            foreach (var (dx, dy) in Dirs4)
            {
                int nx = c.X + dx, ny = c.Y + dy;
                if (!P.In(nx, ny)) continue;
                int i = P.Idx(nx, ny);
                if (P.BuildingId[i] >= 0 || P.Structs[i].Has || P.PropBlock[i] != 0 || !seen.Add(i)) continue;
                q.Enqueue(new Vector2I(nx, ny));
            }
        }
        return false;
    }

    private Vector2I ExteriorDoors(BuildingType type)
    {
        var facade = FacadeCells();
        // Pas de porte sur la bande de bord de carte : c'est un cul-de-sac.
        var inland = facade.Where(f => { int wx = f.lx + _x0 + f.ox * 2, wy = f.ly + _y0 + f.oy * 2; return wx >= 1 && wy >= 1 && wx < P.W - 1 && wy < P.H - 1; }).ToList();
        if (inland.Count > 0) facade = inland;
        var street = facade.Where(f => StreetFacing(f.lx, f.ly, f.ox, f.oy)).ToList();
        if (street.Count == 0)
        {
            // Aucune façade sur rue : la porte donne sur une ruelle, mais une ruelle qui débouche quelque part.
            var open = facade.Where(f => ReachesStreet(f.lx + _x0 + f.ox, f.ly + _y0 + f.oy)).ToList();
            if (open.Count > 0) facade = open;
        }
        var pool = street.Count > 0 ? street : facade;
        if (pool.Count == 0) return new Vector2I(_w / 2, _h / 2);
        float cx = (float)pool.Average(f => f.lx), cy = (float)pool.Average(f => f.ly);
        var main = pool.OrderBy(f => (f.lx - cx) * (f.lx - cx) + (f.ly - cy) * (f.ly - cy) + _rng.Float() * 4f).First();
        _code[L(main.lx, main.ly)] = ExtDoor;
        // Entrée principale à double battant : une vraie porte d'immeuble, pas une porte de placard.
        {
            int sx = main.oy != 0 ? 1 : 0, sy = main.ox != 0 ? 1 : 0;
            foreach (int s in new[] { 1, -1 })
            {
                var nb = pool.FirstOrDefault(f => f.lx == main.lx + sx * s && f.ly == main.ly + sy * s);
                if (nb != default) { _code[L(nb.lx, nb.ly)] = ExtDoor; break; }
            }
        }
        // Porte de service / issue de secours
        var back = facade.Where(f => Math.Abs(f.lx - main.lx) + Math.Abs(f.ly - main.ly) >= 6 && C(f.lx, f.ly) == ExtWall && !NearDoor(f.lx, f.ly)).ToList();
        if (back.Count > 0 && (_rng.Chance(0.65f) || type == BuildingType.Office))
        {
            var preferred = back.Where(f => _corr[L(f.lx - f.ox, f.ly - f.oy)]).ToList();
            var pick = preferred.Count > 0 ? preferred : back;
            var b = pick[_rng.Next(pick.Count)];
            _code[L(b.lx, b.ly)] = ExtDoor;
            if (type == BuildingType.Office || type == BuildingType.Hospital) _exitDoor[L(b.lx, b.ly)] = true;
        }
        return new Vector2I(main.lx, main.ly);
    }

    private void Windows(BuildingType type)
    {
        foreach (var f in FacadeCells())
        {
            if (C(f.lx, f.ly) != ExtWall || NearDoor(f.lx, f.ly)) continue;
            int k = f.lx + f.ly + _lvl;
            bool street = _lvl == 0 && StreetFacing(f.lx, f.ly, f.ox, f.oy);
            bool win = type switch
            {
                BuildingType.Office => k % 4 != 0,
                BuildingType.Shop => street || k % 3 == 0,
                BuildingType.Warehouse => k % 5 == 2,
                _ => k % 3 == 1,
            };
            if (!win) continue;
            _code[L(f.lx, f.ly)] = Win;
            if (type == BuildingType.Shop && street) _shopFront[L(f.lx, f.ly)] = true;
        }
    }

    // ------------------------------------------------------------------ cage d'escalier et d'ascenseur

    private bool IsFloor(int lx, int ly) => C(lx, ly) == Floor;

    /// <summary>Porte du palier (sud ou nord) : (porte, cellule juste derrière), ou null si aucun côté n'est libre.</summary>
    private (int dx, int dy, int bx, int by)? CoreDoor(int fx, int fy, int cw, bool south)
    {
        int row = south ? fy + 4 : fy + 1;
        var list = new List<(int, int, int, int)>();
        if (south) list.Add((fx + 2, fy + 5, fx + 2, fy + 6));
        list.Add((fx, row, fx - 1, row));
        if (cw == 5) list.Add((fx + 4, row, fx + 5, row));
        if (!south) list.Add((fx + 2, fy, fx + 2, fy - 1));
        if (south) { list.Add((fx + 1, fy + 5, fx + 1, fy + 6)); list.Add((fx + 3, fy + 5, fx + 3, fy + 6)); }
        foreach (var d in list)
            if (IsFloor(d.Item1, d.Item2) && IsFloor(d.Item3, d.Item4)) return d;
        return null;
    }

    /// <summary>Le pas de porte reste libre : on retire ce qui encombre les deux cellules devant chaque porte extérieure
    /// (gravats de ruelle déjà posés) et on les réserve pour que rien n'y soit ajouté ensuite.</summary>
    private void ClearDoorFronts()
    {
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                if (C(lx, ly) != ExtDoor) continue;
                foreach (var (dx, dy) in Dirs4)
                {
                    if (C(lx + dx, ly + dy) != Out) continue;
                    for (int k = 1; k <= 2; k++)
                    {
                        int wx = lx + _x0 + dx * k, wy = ly + _y0 + dy * k;
                        if (!P.In(wx, wy) || P.BuildingId[P.Idx(wx, wy)] >= 0) break;
                        int i = P.Idx(wx, wy);
                        if (P.PropBlock[i] != 0)
                        {
                            int n = P.Props.RemoveAll(p =>
                            {
                                if (p.Level != 0) return false;
                                var d = PropCatalog.Get(p.Id);
                                if (wx < p.Cell.X || wx >= p.Cell.X + d.Fw || wy < p.Cell.Y || wy >= p.Cell.Y + d.Fh) return false;
                                for (int j = 0; j < d.Fh; j++) for (int q = 0; q < d.Fw; q++) P.PropBlock[P.Idx(p.Cell.X + q, p.Cell.Y + j)] = 0;
                                return true;
                            });
                        }
                        P.Reserved[i] = true;
                    }
                }
            }
    }

    /// <summary>Hors de la cage, tout le plancher de l'étage reste d'un seul tenant : elle ne coupe jamais l'immeuble en deux.</summary>
    private bool CoreKeepsFloorWhole(int fx, int fy, int cw)
    {
        int total = 0, start = -1;
        for (int i = 0; i < _code.Length; i++)
        {
            if (_code[i] != Floor) continue;
            int x = i % _w, y = i / _w;
            if (x >= fx && x < fx + cw && y >= fy && y < fy + 6) continue;
            total++; start = i;
        }
        if (start < 0) return false;
        var seen = new bool[_code.Length];
        var q = new Queue<int>();
        q.Enqueue(start); seen[start] = true;
        int count = 0;
        while (q.Count > 0)
        {
            int k = q.Dequeue(); count++;
            int kx = k % _w, ky = k / _w;
            foreach (var (dx, dy) in Dirs4)
            {
                int nx = kx + dx, ny = ky + dy;
                if (C(nx, ny) != Floor || (nx >= fx && nx < fx + cw && ny >= fy && ny < fy + 6)) continue;
                int j = L(nx, ny);
                if (seen[j]) continue;
                seen[j] = true; q.Enqueue(j);
            }
        }
        return count == total;
    }

    private bool CoreFits(int fx, int fy, int cw)
    {
        for (int y = fy; y < fy + 6; y++)
            for (int x = fx; x < fx + cw; x++)
            {
                byte c = C(x, y);
                if (c != Floor && c != ExtWall) return false;
                bool inner = y > fy && y < fy + 5 && x > fx && x < fx + 4;
                if (inner && c != Floor) return false;
            }
        if (CoreDoor(fx, fy, cw, true) == null || CoreDoor(fx, fy, cw, false) == null) return false;
        if (cw == 8)
            for (int x = fx + 5; x <= fx + 6; x++)
                if (!IsFloor(x, fy + 5) || !IsFloor(x, fy + 6)) return false;
        return CoreKeepsFloorWhole(fx, fy, cw);
    }

    /// <summary>
    /// Place la cage : de préférence adossée à la façade nord et centrée, avec sa gaine d'ascenseur si la place le permet.
    /// Elle occupe la même emprise à tous les étages : c'est elle qui relie visiblement les niveaux.
    /// </summary>
    private void ChooseCore()
    {
        _cx = -1;
        foreach (int cw in new[] { 8, 5 })
        {
            float best = float.MinValue;
            for (int fy = 0; fy + 6 <= _h; fy++)
                for (int fx = 0; fx + cw <= _w; fx++)
                {
                    if (!CoreFits(fx, fy, cw)) continue;
                    float dx = fx + cw / 2f - _w / 2f, dy = fy + 3 - _h / 2f;
                    float score = -Math.Abs(dx) * 1.2f - Math.Abs(dy) * 0.3f + _rng.Float() * 2f;
                    if (C(fx + 1, fy) == ExtWall) score += 6f; // adossée à la façade
                    if (score > best) { best = score; _cx = fx; _cy = fy; _cw = cw; }
                }
            if (_cx >= 0) break;
        }
        if (_cx < 0) return;
        for (int y = _cy; y < _cy + 6; y++)
            for (int x = _cx; x < _cx + _cw; x++) _coreMask[L(x, y)] = true;
        foreach (bool south in new[] { true, false })
        {
            var d = CoreDoor(_cx, _cy, _cw, south).Value;
            _keep[L(d.bx, d.by)] = true;
        }
        if (_cw == 8) { _keep[L(_cx + 5, _cy + 6)] = true; _keep[L(_cx + 6, _cy + 6)] = true; }
        _cabin = _cw == 8 && _rng.Chance(0.8f); // un ascenseur sur cinq est en panne : portes closes, gaine murée
    }

    /// <summary>
    /// Écrit la cage à l'étage courant. Les volées alternent : aux étages pairs on monte par la volée A (vers le nord)
    /// depuis le palier sud, aux étages impairs par la volée B (vers le sud) depuis le palier nord — un escalier à
    /// retours, comme dans une vraie tour. Le palier inutilisé est muré.
    /// </summary>
    private void StampCore(int floors)
    {
        int fx = _cx, fy = _cy;
        bool even = Even; // le sous-sol compte comme un niveau impair : on en monte par la volée B
        var door = CoreDoor(fx, fy, _cw, even).Value; // avant d'écrire : mêmes tests qu'au choix de l'emplacement
        CoreDoorNow = door;
        for (int y = fy; y < fy + 6; y++)
            for (int x = fx; x < fx + _cw; x++)
                if (_code[L(x, y)] == Floor) _code[L(x, y)] = IntWall;
        int landing = even ? fy + 4 : fy + 1;
        for (int x = fx + 1; x <= fx + 3; x++) { _code[L(x, landing)] = Floor; _keep[L(x, landing)] = true; }
        int up = even ? fx + 1 : fx + 3, down = even ? fx + 3 : fx + 1;
        if (_lvl == B || _lvl < floors - 1) { _code[L(up, fy + 2)] = Stair; _code[L(up, fy + 3)] = Stair; }
        if (_lvl != B && (_lvl > 0 || _base)) { _code[L(down, fy + 2)] = Stair; _code[L(down, fy + 3)] = Stair; }
        _code[L(door.dx, door.dy)] = IntDoor;
        if (_cw == 8) { _elev.Add(L(fx + 5, fy + 5)); _elev.Add(L(fx + 6, fy + 5)); }
        if (_cabin)
        {
            // Gaine d'ascenseur en volume : une cabine de 2 x 2 où l'on entre, derrière ses portes palières.
            for (int y = fy + 3; y <= fy + 4; y++)
                for (int x = fx + 5; x <= fx + 6; x++) { _code[L(x, y)] = Floor; _keep[L(x, y)] = true; }
            _code[L(fx + 5, fy + 5)] = IntDoor; _code[L(fx + 6, fy + 5)] = IntDoor;
        }
    }

    /// <summary>
    /// La cellule sur laquelle s'ouvre la porte du palier peut se retrouver enclavée au croisement de deux cloisons.
    /// On perce alors devant elle jusqu'à déboucher dans une vraie pièce : la cage n'est jamais coupée de l'étage.
    /// </summary>
    private bool OpenCoreDoor()
    {
        var d = CoreDoorNow;
        int ox = d.bx - d.dx, oy = d.by - d.dy;
        int cx = d.bx, cy = d.by, px = d.dx, py = d.dy;
        bool changed = false;
        for (int step = 0; step < 6; step++)
        {
            int open = 0;
            foreach (var (dx, dy) in Dirs4)
            {
                int nx = cx + dx, ny = cy + dy;
                if ((nx == px && ny == py) || InCore(nx, ny)) continue;
                if (C(nx, ny) == Floor) open++;
            }
            if (open > 0) break;
            int tx = cx + ox, ty = cy + oy;
            if (C(tx, ty) != IntWall || InCore(tx, ty)) break;
            _code[L(tx, ty)] = Floor;
            changed = true;
            px = cx; py = cy; cx = tx; cy = ty;
        }
        return changed;
    }

    private (int dx, int dy, int bx, int by) CoreDoorNow;

    // ------------------------------------------------------------------ rampe de parking et sous-sol

    /// <summary>Cellule locale de la rampe : a = rang en travers (0 et 3 : voiles, 1 et 2 : voies), k = profondeur depuis
    /// la façade (0 : le seuil, négatif : dans la rue). (ox, oy) : direction de la rue.</summary>
    private static (int x, int y) RC(int ra, int rf, int ox, int oy, int a, int k) => oy != 0 ? (ra + a, rf - oy * k) : (rf - ox * k, ra + a);
    private (int x, int y) RC(int a, int k) => RC(_rx, _ry, _rox, _roy, a, k);

    private bool RampFits(int ra, int rf, int ox, int oy)
    {
        for (int a = -1; a <= Wd + 2; a++)
        {
            var (x, y) = RC(ra, rf, ox, oy, a, 0);
            if (C(x, y) != ExtWall || C(x + ox, y + oy) != Out) return false; // un pan de façade droit
        }
        for (int a = 1; a <= Wd; a++)
            for (int k = 1; k <= 2; k++)
            {
                var (x, y) = RC(ra, rf, ox, oy, a, -k);
                int wx = x + _x0, wy = y + _y0;
                if (!P.In(wx, wy)) return false;
                int i = P.Idx(wx, wy);
                if (P.BuildingId[i] >= 0 || P.Structs[i].Has) return false;
                if (k == 1 && !ReachesStreet(wx, wy)) return false;           // les voitures arrivent de la rue
            }
        for (int k = 1; k <= RampLen + 2; k++)
            for (int a = -1; a <= Wd + 2; a++)
            {
                var (x, y) = RC(ra, rf, ox, oy, a, k);
                byte cc = C(x, y);
                bool side = a < 0 || a > Wd + 1;                       // de part et d'autre : du plancher, ou le mur de l'immeuble
                if (cc != Floor && !(side && cc == ExtWall)) return false;
                if (_coreMask[L(x, y)] || (!side && _keep[L(x, y)])) return false;
            }
        return true;
    }

    /// <summary>
    /// Rampe de parking : une trémie de deux cellules de large qui s'ouvre sur la rue par une porte cochère dans la façade
    /// et descend en pente douce jusqu'au sous-sol, entre deux voiles de béton. Elle part de n'importe quelle façade :
    /// nord-sud ou est-ouest.
    /// </summary>
    private void ChooseRamp()
    {
        _rx = -1;
        foreach (var (len, wd) in new[] { (12, 4), (12, 3), (9, 4), (9, 3), (6, 4), (6, 3) })
        {
            RampLen = len; Wd = wd;
            float best = float.MinValue;
            foreach (var (ox, oy) in Dirs4)
                for (int rf = 1; rf < (oy != 0 ? _h : _w) - 1; rf++)
                    for (int ra = 1; ra + Wd + 3 <= (oy != 0 ? _w : _h); ra++)
                    {
                        if (!RampFits(ra, rf, ox, oy)) continue;
                        var (tx, ty) = RC(ra, rf, ox, oy, 1, 0);
                        float score = (oy < 0 ? 0f : 2f) + (StreetFacing(tx, ty, ox, oy) ? 2f : 0f) + _rng.Float() * 3f;
                        if (score > best) { best = score; _rx = ra; _ry = rf; _rox = ox; _roy = oy; }
                    }
            if (_rx >= 0) break;
        }
        if (_rx < 0) return;
        for (int k = 0; k <= RampLen + 1; k++)
            for (int a = 0; a <= Wd + 1; a++) { var (x, y) = RC(a, k); _rampMask[L(x, y)] = true; }
    }

    private void StampRamp()
    {
        bool b = _lvl == B;
        void Set(int a, int k, byte code) { var (x, y) = RC(a, k); _code[L(x, y)] = code; }
        if (!b) for (int a = 1; a <= Wd; a++) Set(a, 0, Stair);            // porte cochère : la façade s'ouvre
        for (int k = 1; k <= RampLen; k++)
        {
            // Rampe est-ouest vue de la rue : côté sud, un simple parapet (posé dans MarkRamp) — un voile cacherait la trémie.
            Set(0, k, IntWall); Set(Wd + 1, k, !b && _roy == 0 ? Stair : IntWall);
            for (int a = 1; a <= Wd; a++) Set(a, k, Stair);
        }
        if (!b) for (int a = 0; a <= Wd + 1; a++) Set(a, RampLen + 1, IntWall); // au rez-de-chaussée, la trémie est close au fond
        else for (int k = 1; k <= 2; k++)                                   // au sous-sol, le pied de rampe reste dégagé
            for (int a = 0; a <= Wd + 1; a++) { var (x, y) = RC(a, RampLen + k); _keep[L(x, y)] = true; }
    }

    /// <summary>Retire ce qui encombre une cellule de rue (gravats, poubelles) et la réserve.</summary>
    private void FreeCell(int wx, int wy)
    {
        if (!P.In(wx, wy) || P.BuildingId[P.Idx(wx, wy)] >= 0) return;
        int i = P.Idx(wx, wy);
        if (P.PropBlock[i] != 0)
            P.Props.RemoveAll(p =>
            {
                if (p.Level != 0) return false;
                var d = PropCatalog.Get(p.Id);
                if (wx < p.Cell.X || wx >= p.Cell.X + d.Fw || wy < p.Cell.Y || wy >= p.Cell.Y + d.Fh) return false;
                for (int j = 0; j < d.Fh; j++) for (int q = 0; q < d.Fw; q++) P.PropBlock[P.Idx(p.Cell.X + q, p.Cell.Y + j)] = 0;
                return true;
            });
        P.Reserved[i] = true;
    }

    private void MarkRamp()
    {
        bool b = _lvl == B;
        // La rampe monte vers la façade : codes 1/2 (nord/sud) et 5/6 (est/ouest) vus d'en bas, 3/4 et 7/8 vus d'en haut.
        int dir = _roy < 0 ? 1 : _roy > 0 ? 2 : _rox > 0 ? 5 : 6;
        byte kind = (byte)(b ? dir : dir + 2);
        int minX = int.MaxValue, minY = int.MaxValue;
        for (int k = 1; k <= RampLen; k++)
            for (int a = 1; a <= Wd; a++)
            {
                var (x, y) = RC(a, k);
                int i = P.Idx(x + _x0, y + _y0, _lvl);
                P.Flight[i] = kind; P.Reserved[i] = true;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                if (b && k == 1) P.BaseLink[(y + _y0) * P.W + x + _x0] = 1;
            }
        string letter = _roy < 0 ? "n" : _roy > 0 ? "s" : _rox > 0 ? "e" : "w";
        P.Props.Add(new PropSpec { Id = $"{(b ? "ramp_up_" : "ramp_dn_")}{letter}{RampLen}_{Wd}", Cell = new Vector2I(minX + _x0, minY + _y0), Level = _lvl });
        // Milieu de la trémie à la profondeur k (px monde).
        Vector2 Mid(int k) { var (x1, y1) = RC(1, k); var (x2, y2) = RC(Wd, k); return new Vector2((x1 + x2 + 1) * 8 + _x0 * 16, (y1 + y2 + 1) * 8 + _y0 * 16); }
        var outv = new Vector2(_rox, _roy);
        // Tubes au néon le long de la trémie : leur lumière froide ressort par la porte et s'étale sur le trottoir.
        var neon = new Color(0.72f, 0.95f, 0.9f);
        for (int k = b ? 4 : 2; k <= RampLen; k += 3)
        {
            float r = Rng.Hash01((int)Mid(k).X, (int)Mid(k).Y, P.Seed + (b ? 5 : 9));
            P.Lights.Add(new LightSpec
            {
                Pos = Mid(k), Level = _lvl, Color = neon, Energy = k == 2 ? 1.8f : 1.35f, Radius = k == 2 ? 140f : 95f, Shadow = true,
                Anim = k == 2 ? (byte)0 : r < 0.3f ? (byte)1 : r < 0.42f ? (byte)5 : (byte)0,
            });
        }
        if (b) return;
        if (_roy == 0)
            for (int k = 1; k <= RampLen; k++)
            {
                var (px, py) = RC(Wd + 1, k);
                int pi = P.Idx(px + _x0, py + _y0);
                P.Props.Add(new PropSpec { Id = "parapet", Cell = new Vector2I(px + _x0, py + _y0), Level = 0 });
                P.PropBlock[pi] = 1; P.Reserved[pi] = true;
            }
        // La nappe de lumière sur le seuil : un faisceau net (ombres des montants) et un halo plus large sur le trottoir.
        P.Lights.Add(new LightSpec { Pos = Mid(0) - outv * 4, Level = 0, Color = neon, Energy = 2.0f, Radius = 150f, Shadow = true });
        P.Lights.Add(new LightSpec { Pos = Mid(0) + outv * 22, Level = 0, Color = neon, Energy = 1.1f, Radius = 110f });
        // Porte basculante, relevée : on entre sous son tablier.
        P.Props.Add(new PropSpec { Id = (_roy != 0 ? "garage_open" : "garage_open_side") + Wd, Cell = new Vector2I(minX + _x0 + (_rox > 0 ? RampLen : _rox < 0 ? -1 : 0), minY + _y0 + (_roy > 0 ? RampLen : _roy < 0 ? -1 : 0)), Level = 0, FlipH = _rox < 0 });
        for (int a = 1; a <= Wd; a++)
        {
            var (tx, ty) = RC(a, 0);
            P.Reserved[P.Idx(tx + _x0, ty + _y0)] = true;
            for (int k = 1; k <= 3; k++) { var (x, y) = RC(a, -k); FreeCell(x + _x0, y + _y0); }
        }
        // Signalétique : le « P » bleu des parkings (sur les façades vues de face), et sa lueur.
        var (sx, sy) = RC(-1, -1);
        if (_roy > 0 && P.In(sx + _x0, sy + _y0))
        {
            P.Props.Add(new PropSpec { Id = "neon_park", Cell = new Vector2I(sx + _x0, sy + _y0), Level = 0 });
            P.Lights.Add(new LightSpec { Pos = new Vector2((sx + _x0) * 16 + 16, (sy + _y0) * 16 + 8), Level = 0, Color = new Color(0.25f, 0.5f, 1f), Energy = 1.0f, Radius = 70f, Anim = 4 });
        }
    }

    /// <summary>
    /// Parking souterrain : plateau de béton, travées de stationnement séparées par des allées, poteaux, tubes au néon
    /// dont certains agonisent, quelques voitures abandonnées — et ce qui rôde entre elles.
    /// </summary>
    private void DecorateBasement(List<RoomInfo> rooms)
    {
        foreach (var room in rooms)
        {
            var c0 = room.Cells[0];
            if (InCore(c0.X - _x0, c0.Y - _y0)) { DecorateLanding(room); continue; }
            room.ModuleName = "Parking souterrain";
            foreach (var c in room.Cells) P.SetGround(c.X, c.Y, GF.Concrete, (int)(Rng.Hash(c.X, c.Y, P.Seed + 3) % 4), _lvl);
            if (room.Cells.Count < 30) continue;

            int rid = _room[L(c0.X - _x0, c0.Y - _y0)];
            var blocked = new bool[_w * _h];
            bool Mine(int lx, int ly) => C(lx, ly) == Floor && _room[L(lx, ly)] == rid;
            bool Usable(int lx, int ly)
            {
                if (!Mine(lx, ly) || blocked[L(lx, ly)] || _keep[L(lx, ly)] || P.Reserved[WI(lx, ly)]) return false;
                foreach (var d in room.DoorInside) if (Math.Abs(d.X - _x0 - lx) + Math.Abs(d.Y - _y0 - ly) <= 1) return false;
                return true;
            }
            int total = room.Cells.Count;
            var start = room.DoorInside.Count > 0 ? room.DoorInside[0] : c0;
            // Rien ne doit couper le plateau : on vérifie après chaque obstacle que tout reste joignable.
            bool Whole(int nBlocked)
            {
                var seen = new bool[_w * _h];
                var q = new Queue<int>();
                int s0 = L(start.X - _x0, start.Y - _y0);
                if (blocked[s0]) return false;
                q.Enqueue(s0); seen[s0] = true;
                int count = 0;
                while (q.Count > 0)
                {
                    int k = q.Dequeue(); count++;
                    foreach (var (dx, dy) in Dirs4)
                    {
                        int nx = k % _w + dx, ny = k / _w + dy;
                        if (!Mine(nx, ny) || blocked[L(nx, ny)] || seen[L(nx, ny)]) continue;
                        seen[L(nx, ny)] = true; q.Enqueue(L(nx, ny));
                    }
                }
                return count == total - nBlocked;
            }
            int nb = 0;
            bool Block(params (int lx, int ly)[] cs)
            {
                foreach (var (lx, ly) in cs) if (!Usable(lx, ly)) return false;
                foreach (var (lx, ly) in cs) blocked[L(lx, ly)] = true;
                if (Whole(nb + cs.Length))
                {
                    nb += cs.Length;
                    foreach (var (lx, ly) in cs) { P.PropBlock[WI(lx, ly)] = 1; P.Reserved[WI(lx, ly)] = true; }
                    return true;
                }
                foreach (var (lx, ly) in cs) blocked[L(lx, ly)] = false;
                return false;
            }

            string[] pool = { "car_sedan0", "car_sedan1", "car_sedan2", "car_taxi", "car_sedan0", "car_police" };
            for (int ly = 1; ly < _h - 1; ly++)
                for (int lx = 1; lx < _w - 1; lx++)
                {
                    if (!Mine(lx, ly)) continue;
                    int wx = lx + _x0, wy = ly + _y0;
                    int row = ly % 5, col = lx % 3;
                    // Travées : deux rangées sur cinq, un poteau toutes les trois places.
                    if (row == 0 && col == 0) { if (Block((lx, ly))) P.Props.Add(new PropSpec { Id = "pillar_b", Cell = new Vector2I(wx, wy), Level = B }); }
                    else if (row == 0 && Mine(lx, ly + 1) && Usable(lx, ly) && Usable(lx, ly + 1))
                    {
                        P.Props.Add(new PropSpec { Id = "bay_line", Cell = new Vector2I(wx, wy), Level = B });
                        if (_rng.Chance(0.3f))
                        {
                            string car = _rng.Pick(pool);
                            var size = PropCatalog.CarSize(car);
                            if (size.X <= 34 && Block((lx, ly), (lx, ly + 1)))
                                P.Cars.Add(new CarSpec { Id = car, Pos = new Vector2(wx * 16 + 8, wy * 16 + 16), Rot = CarArt.DirAngle(CarArt.DirIndex(_rng.Chance(0.5f) ? Mathf.Pi / 2 : -Mathf.Pi / 2)), Level = B });
                        }
                        else if (_rng.Chance(0.06f)) P.Props.Add(new PropSpec { Id = "debris", Cell = new Vector2I(wx, wy), Level = B });
                    }
                    // Allées : un tube au néon tous les sept mètres, certains fatigués, d'autres à l'agonie.
                    if (row == 3 && lx % 5 == 2)
                    {
                        float r = Rng.Hash01(wx, wy, P.Seed + 77);
                        if (r > 0.12f) P.Lights.Add(new LightSpec
                        {
                            Pos = new Vector2(wx * 16 + 8, wy * 16 + 8), Level = B,
                            Color = new Color(0.72f, 0.95f, 0.85f), Energy = 1.3f, Radius = 110f, Shadow = true,
                            Anim = r < 0.4f ? (byte)1 : r < 0.55f ? (byte)5 : (byte)0,
                        });
                        if (Usable(lx, ly)) P.Props.Add(new PropSpec { Id = "park_arrow", Cell = new Vector2I(wx, wy), Level = B, FlipH = (ly / 5) % 2 == 0 });
                    }
                    if (row >= 2 && Usable(lx, ly) && _rng.Chance(0.012f)) P.IndoorSpawns.Add(new Vector3I(wx, wy, B));
                }
        }
    }

    private bool InCore(int lx, int ly) => HasCore && lx >= _cx && lx < _cx + _cw && ly >= _cy && ly < _cy + 6;

    /// <summary>Escalier d'appoint : cellule de sol dégagée (couloir ou hall de préférence), loin des portes ; conservée à tous les étages.</summary>
    private void ChooseStairs()
    {
        var cands = new List<(int lx, int ly, float score)>();
        for (int ly = 1; ly < _h - 1; ly++)
            for (int lx = 1; lx < _w - 1; lx++)
            {
                if (C(lx, ly) != Floor || NearDoor(lx, ly)) continue;
                int floorN = Dirs4.Count(d => C(lx + d.Item1, ly + d.Item2) == Floor);
                if (floorN < 3) continue;
                float score = floorN * 2 + (_corr[L(lx, ly)] ? 6 : 0) + _rng.Float() * 3;
                bool nearWall = Dirs4.Any(d => C(lx + d.Item1, ly + d.Item2) is ExtWall or IntWall);
                if (nearWall) score += 2; // contre un mur, comme une vraie cage d'escalier
                cands.Add((lx, ly, score));
            }
        if (cands.Count == 0) return;
        var best = cands.OrderByDescending(c => c.score).First();
        _stairL = new Vector2I(best.lx, best.ly);
        _keep[L(best.lx, best.ly)] = true;
    }

    // ------------------------------------------------------------------ écriture

    private void WriteStructures(int id, BuildingType type)
    {
        WallMat ext = type switch
        {
            BuildingType.Office or BuildingType.Hospital or BuildingType.Shop => WallMat.Office, // mur-rideau vitré
            BuildingType.Police or BuildingType.Warehouse => (id * 7 + 3) % 5 < 2 ? WallMat.Office : WallMat.Concrete,
            _ => (id * 7 + 3) % 5 < 3 ? WallMat.Office : WallMat.Brick,
        };
        WallMat inner = type == BuildingType.Warehouse ? WallMat.Concrete : WallMat.Plaster;
        if (_lvl == B) ext = inner = WallMat.Concrete; // sous terre : voiles de béton brut
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                byte c = _code[L(lx, ly)];
                if (c == Out) continue;
                int wx = lx + _x0, wy = ly + _y0;
                int wi = WI(lx, ly);
                P.BuildingId[wi] = (short)id;
                P.Floor[wi] = true;
                switch (c)
                {
                    case ExtWall:
                        P.SetStruct(wx, wy, StructKind.Wall, ext, true, _rng.Chance(0.06f) ? StructState.Damaged : StructState.Intact, l: _lvl);
                        break;
                    case IntWall:
                        if (_rampMask[L(lx, ly)] && !_coreMask[L(lx, ly)] && (_lvl == 0 || _lvl == B)) { P.SetStruct(wx, wy, StructKind.Wall, WallMat.Concrete, false, StructState.Intact, l: _lvl); break; }
                        P.SetStruct(wx, wy, StructKind.Wall, inner, false, _rng.Chance(0.04f) ? StructState.Damaged : StructState.Intact, l: _lvl);
                        break;
                    case DiagUp or DiagDn:
                        P.SetStruct(wx, wy, StructKind.Wall, ext, true, StructState.Intact, c == DiagUp ? StructVariant.DiagUp : StructVariant.DiagDown, _lvl);
                        break;
                    case IDiagUp or IDiagDn:
                        P.SetStruct(wx, wy, StructKind.Wall, inner, false, StructState.Intact, c == IDiagUp ? StructVariant.DiagUp : StructVariant.DiagDown, _lvl);
                        break;
                    case IntDoor:
                        P.SetStruct(wx, wy, StructKind.Door, inner, false, _rng.Chance(0.1f) ? StructState.Damaged : StructState.Intact, l: _lvl);
                        break;
                    case ExtDoor:
                        P.SetStruct(wx, wy, StructKind.Door, ext, true, _rng.Chance(0.12f) ? StructState.Damaged : StructState.Intact,
                            _exitDoor[L(lx, ly)] ? StructVariant.ExitDoor : StructVariant.None, _lvl);
                        break;
                    case Win:
                    {
                        float r = _rng.Float();
                        float broken = _lvl == 0 ? 0.28f : 0.15f;
                        var st = r < broken ? StructState.Destroyed : r < broken + 0.17f ? StructState.Damaged : StructState.Intact;
                        P.SetStruct(wx, wy, StructKind.Window, ext, true, st, _shopFront[L(lx, ly)] ? StructVariant.Shopfront : StructVariant.None, _lvl);
                        if (st == StructState.Destroyed && _lvl == 0 && _rng.Chance(0.15f))
                        {
                            var s = P.Structs[wi]; s.Boarded = true; P.Structs[wi] = s;
                        }
                        break;
                    }
                }
            }
        foreach (int li in _elev)
        {
            int wi = P.Idx(li % _w + _x0, li / _w + _y0, _lvl);
            var s = P.Structs[wi];
            if (!s.Has || !(s.Kind is StructKind.Wall or StructKind.Door)) continue;
            s.Variant = StructVariant.Elevator; s.State = StructState.Intact;
            P.Structs[wi] = s;
        }
    }

    private List<RoomInfo> BuildRooms(BuildingInfo info, Vector2I mainDoor, int roomCount)
    {
        var rooms = new List<RoomInfo>();
        for (int r = 0; r < roomCount; r++) rooms.Add(new RoomInfo { Id = r, Level = _lvl });
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                int r = _room[L(lx, ly)];
                if (r >= 0 && C(lx, ly) == Floor) rooms[r].Cells.Add(new Vector2I(lx + _x0, ly + _y0));
            }
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                byte c = C(lx, ly);
                if (c != IntDoor && c != ExtDoor) continue;
                foreach (var (dx, dy) in Dirs4)
                {
                    if (C(lx + dx, ly + dy) != Floor) continue;
                    int r = _room[L(lx + dx, ly + dy)];
                    rooms[r].DoorInside.Add(new Vector2I(lx + dx + _x0, ly + dy + _y0));
                    if (_lvl == 0 && c == ExtDoor && lx == mainDoor.X && ly == mainDoor.Y) rooms[r].IsEntrance = true;
                }
            }
        // L'escalier compte comme un accès : la pièce qui le contient doit rester traversable jusqu'à lui.
        if (_stairL.X >= 0 && C(_stairL.X, _stairL.Y) == Floor)
        {
            int r = _room[L(_stairL.X, _stairL.Y)];
            rooms[r].HasStairs = true;
            rooms[r].DoorInside.Add(new Vector2I(_stairL.X + _x0, _stairL.Y + _y0));
        }
        var result = new List<RoomInfo>();
        foreach (var room in rooms)
        {
            if (room.Cells.Count == 0) continue;
            room.IsCorridor = IsCorrRoom(room.Id) && !room.IsEntrance;
            int minX = room.Cells.Min(c => c.X), minY = room.Cells.Min(c => c.Y);
            int maxX = room.Cells.Max(c => c.X), maxY = room.Cells.Max(c => c.Y);
            room.Bounds = new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
            result.Add(room);
            info.Rooms.Add(room);
        }
        if (_lvl == 0 && !result.Any(r => r.IsEntrance) && result.Count > 0)
            result.OrderByDescending(r => r.Cells.Count).First().IsEntrance = true;
        return result;
    }

    private void SetFlight(int wx, int wy, byte kind, string prop)
    {
        for (int k = 0; k < 2; k++)
        {
            int i = P.Idx(wx, wy + k, _lvl);
            P.Flight[i] = kind;
            P.Reserved[i] = true;
        }
        P.Props.Add(new PropSpec { Id = prop, Cell = new Vector2I(wx, wy), Level = _lvl });
    }

    private void MarkStairs(BuildingInfo info, int floors)
    {
        if (HasCore)
        {
            if (_rx >= 0 && (_lvl == 0 || _lvl == B)) MarkRamp();
            bool even = Even;
            int ty = _cy + 2 + _y0;
            if (_lvl == B || _lvl < floors - 1)
            {
                int ux = (even ? _cx + 1 : _cx + 3) + _x0;
                // le haut de la volée : c'est là qu'on change d'étage
                if (_lvl == B) P.BaseLink[(ty + 1) * P.W + ux] = 1; else P.StairUp[P.Idx(ux, even ? ty : ty + 1, _lvl)] = 1;
                SetFlight(ux, ty, (byte)(even ? 1 : 2), (even ? "stairs_up_n" : "stairs_up_s") + (_lvl == 0 ? "_g" : ""));
            }
            if (_lvl != B && (_lvl > 0 || _base))
            {
                int dx = (even ? _cx + 3 : _cx + 1) + _x0;
                SetFlight(dx, ty, (byte)(even ? 4 : 3), even ? "stairs_dn_s" : "stairs_dn_n");
            }
            for (int x = _cx + 1; x <= _cx + 3; x++) P.Reserved[P.Idx(x + _x0, (even ? _cy + 4 : _cy + 1) + _y0, _lvl)] = true;
            if (_cabin)
            {
                // L'intérieur de la cabine : plancher, paroi du fond contre le mur de gaine, plafonnier.
                var cab = new Vector2I(_cx + 5 + _x0, _cy + 3 + _y0);
                info.Cabin = cab;
                P.Props.Add(new PropSpec { Id = "lift_floor", Cell = cab, Level = _lvl });
                P.Props.Add(new PropSpec { Id = "lift_back", Cell = cab, Level = _lvl, Jitter = new Vector2(0, -15) });
                P.Lights.Add(new LightSpec { Pos = new Vector2(cab.X * 16 + 16, cab.Y * 16 + 14), Level = _lvl, Color = new Color(1f, 0.9f, 0.72f), Energy = 0.95f, Radius = 46f });
            }
            if (_cabin)
                for (int y = _cy + 3; y <= _cy + 4; y++)
                    for (int x = _cx + 5; x <= _cx + 6; x++)
                    {
                        int ci = P.Idx(x + _x0, y + _y0, _lvl);
                        P.Reserved[ci] = true;
                        if (_lvl == B) P.BaseLink[(y + _y0) * P.W + x + _x0] = 1;
                        else if (_lvl < floors - 1) P.StairUp[ci] = 1; // la cabine relie l'étage à celui du dessus (touches E / A)
                    }
            return;
        }
        if (_stairL.X < 0) return;
        int wx = _stairL.X + _x0, wy = _stairL.Y + _y0;
        int i = P.Idx(wx, wy, _lvl);
        P.Reserved[i] = true;
        bool up = _lvl < floors - 1;
        if (up) P.StairUp[i] = 1;
        P.Props.Add(new PropSpec { Id = up ? "stairs_up" : "stairs_down", Cell = new Vector2I(wx, wy), Level = _lvl });
    }

    private bool InRoom(int wx, int wy, int roomId)
    {
        int lx = wx - _x0, ly = wy - _y0;
        if (C(lx, ly) != Floor || _room[L(lx, ly)] != roomId) return false;
        return !P.Structs[P.Idx(wx, wy, _lvl)].Has;
    }

    private void Decorate(List<RoomInfo> rooms, BuildingType type, HashSet<string> used, Vector2I mainDoor)
    {
        var onFloor = new Dictionary<string, int>();
        foreach (var room in rooms)
        {
            var c0 = room.Cells[0];
            if (InCore(c0.X - _x0, c0.Y - _y0)) { DecorateLanding(room); continue; }
            var mod = RoomModuleLibrary.Choose(type, room, used, _rng, _lvl, onFloor);
            onFloor[mod.ModuleName] = onFloor.GetValueOrDefault(mod.ModuleName) + 1;
            room.ModuleName = mod.ModuleName;
            if (mod.Unique) used.Add(mod.ModuleName);
            int v = _rng.Range(0, 2);
            foreach (var c in room.Cells) P.SetGround(c.X, c.Y, mod.Floor, (int)(Rng.Hash(c.X, c.Y, P.Seed) % 3 == 0 ? (v + 1) % 4 : v), _lvl);

            var clear = new HashSet<Vector2I>();
            foreach (var d in room.DoorInside)
            {
                clear.Add(d);
                foreach (var (dx, dy) in Dirs4)
                {
                    var nb = new Vector2I(d.X + dx, d.Y + dy);
                    var door = new Vector2I(d.X - dx, d.Y - dy);
                    if (!P.In(door)) continue;
                    var ds = P.Structs[P.Idx(door.X, door.Y, _lvl)];
                    if (ds.Has && ds.Kind == StructKind.Door) clear.Add(nb);
                }
            }
            if (room.HasStairs)
                foreach (var (dx, dy) in Dirs4) clear.Add(new Vector2I(_stairL.X + _x0 + dx, _stairL.Y + _y0 + dy));
            // Devant les portes d'ascenseur : on ne pose rien.
            foreach (int li in _elev) { clear.Add(new Vector2I(li % _w + _x0, li / _w + _y0 + 1)); clear.Add(new Vector2I(li % _w + _x0, li / _w + _y0 + 2)); }
            // Hall d'entrée : une allée dégagée de la porte vers l'intérieur.
            if (room.IsEntrance)
                foreach (var d in room.DoorInside)
                    for (int k = 1; k <= 3; k++)
                        foreach (var (dx, dy) in Dirs4)
                        {
                            var door = new Vector2I(d.X - dx, d.Y - dy);
                            if (door.X - _x0 == mainDoor.X && door.Y - _y0 == mainDoor.Y) clear.Add(new Vector2I(d.X + dx * k, d.Y + dy * k));
                        }

            RoomInfo decoRoom = room;
            if (mod.Special == "cells") decoRoom = BuildCells(room) ?? room;
            bool hall = room.IsEntrance && _lvl == 0 && room.Cells.Count >= 36 && type is not (BuildingType.Shop or BuildingType.Warehouse);
            if (hall || mod.Special == "elevator") PlaceElevator(room, type == BuildingType.Office ? 4 : 2);

            int rid = room.Id;
            HashSet<Vector2I> decoCells = decoRoom == room ? null : new HashSet<Vector2I>(decoRoom.Cells);
            var deco = new RoomDecorator(P, _rng, decoRoom, (x, y) => InRoom(x, y, rid) && (decoCells == null || decoCells.Contains(new Vector2I(x, y))), clear);
            if (hall)
            {
                // Colonnade : un pilier toutes les quatre cellules, sur toute la hauteur du hall.
                var bd = room.Bounds;
                foreach (var c in room.Cells)
                    if ((c.X - bd.Position.X) % 4 == 2 && (c.Y - bd.Position.Y) % 4 == 2) deco.TryPlace(PropCatalog.Get("pillar"), c, true);
            }
            deco.Apply(mod);
            RoomLights(room, mod, deco.Placed);

            if (_rng.Chance(0.18f) && _lvl == 0)
            {
                var c = room.Cells[_rng.Next(room.Cells.Count)];
                P.BloodPools.Add((new Vector2(c.X * 16 + 8, c.Y * 16 + 8), 1));
            }
            // Quelques infectés restés enfermés dans les étages.
            if (_lvl > 0 && _rng.Chance(0.45f))
            {
                int count = _rng.Range(1, Math.Max(1, room.Cells.Count / 10));
                for (int k = 0; k < count; k++)
                {
                    var c = room.Cells[_rng.Next(room.Cells.Count)];
                    if (P.PropBlock[P.Idx(c.X, c.Y, _lvl)] == 0) P.IndoorSpawns.Add(new Vector3I(c.X, c.Y, _lvl));
                }
            }
        }
    }

    /// <summary>
    /// Éclairage d'une pièce : les lumières partent des objets qui éclairent (lampadaire, télé restée allumée,
    /// distributeur, baies de serveurs), plus un plafonnier au néon — souvent fatigué, parfois à l'agonie.
    /// </summary>
    private void RoomLights(RoomInfo room, RoomModule mod, List<(string id, Vector2I cell)> placed)
    {
        bool warm = false, rack = false;
        foreach (var (id, cell) in placed)
        {
            var d = PropCatalog.Get(id);
            var pos = new Vector2((cell.X + d.Fw / 2f) * 16, (cell.Y + d.Fh / 2f) * 16);
            switch (id)
            {
                case "floor_lamp":
                    if (!_rng.Chance(0.85f)) break;
                    warm = true;
                    P.Lights.Add(new LightSpec { Pos = pos, Level = _lvl, Color = new Color(1f, 0.78f, 0.48f), Energy = 1.25f, Radius = 110f, Shadow = true, Flicker = _rng.Chance(0.1f) });
                    break;
                case "nightstand":
                    if (!_rng.Chance(0.4f)) break;
                    warm = true;
                    P.Lights.Add(new LightSpec { Pos = pos, Level = _lvl, Color = new Color(1f, 0.72f, 0.4f), Energy = 1.0f, Radius = 60f });
                    break;
                case "tv":
                    if (!_rng.Chance(0.35f)) break;
                    P.Lights.Add(new LightSpec { Pos = pos + new Vector2(0, 10), Level = _lvl, Color = new Color(0.5f, 0.68f, 1f), Energy = 1.1f, Radius = 75f, Shadow = true, Anim = 6 });
                    break;
                case "vending":
                    if (!_rng.Chance(0.6f)) break;
                    P.Lights.Add(new LightSpec { Pos = pos + new Vector2(0, 8), Level = _lvl, Color = new Color(0.45f, 0.85f, 1f), Energy = 0.9f, Radius = 48f, Anim = (byte)(_rng.Chance(0.3f) ? 1 : 0) });
                    break;
                case "server_rack":
                    if (rack) break;
                    rack = true;
                    var mid = new Vector2((float)room.Cells.Average(c => c.X) * 16 + 8, (float)room.Cells.Average(c => c.Y) * 16 + 8);
                    P.Lights.Add(new LightSpec { Pos = mid, Level = _lvl, Color = new Color(0.25f, 1f, 0.55f), Energy = 0.85f, Radius = 90f, Shadow = true, Anim = 4 });
                    break;
            }
        }
        if (_rng.Chance(mod.ColdLightChance))
        {
            float cx = (float)room.Cells.Average(c => c.X), cy = (float)room.Cells.Average(c => c.Y);
            float r = _rng.Float();
            byte anim = !mod.FlickerLight ? (byte)(r < 0.08f ? 1 : 0) : r < 0.30f ? (byte)1 : r < 0.42f ? (byte)5 : (byte)0;
            P.Lights.Add(new LightSpec
            {
                Pos = new Vector2(cx * 16 + 8, cy * 16 + 8),
                Level = _lvl,
                Color = mod.Special == "elevator" ? new Color(0.9f, 0.92f, 1f) : room.IsCorridor ? new Color(0.72f, 0.92f, 0.86f) : new Color(0.72f, 0.86f, 1f),
                Energy = mod.ModuleName.Contains("opération") ? 1.6f : 1.25f,
                Radius = Mathf.Clamp(Mathf.Sqrt(room.Cells.Count) * 19f, 85f, 200f),
                Anim = anim,
                Shadow = true,
            });
        }
        else if (!warm && _rng.Chance(room.IsCorridor ? 0.4f : 0.5f))
        {
            // Veilleuse restée allumée : petite lumière chaude.
            var c = room.Cells[_rng.Next(room.Cells.Count)];
            P.Lights.Add(new LightSpec
            {
                Pos = new Vector2(c.X * 16 + 8, c.Y * 16 + 8), Level = _lvl,
                Color = new Color(1f, 0.75f, 0.45f), Energy = 1.1f, Radius = 90f, Shadow = true,
                Flicker = _rng.Chance(0.2f),
            });
        }
    }

    /// <summary>Palier de la cage d'escalier : béton brut et tube néon, une fois sur trois hors service.</summary>
    private void DecorateLanding(RoomInfo room)
    {
        if (room.Cells[0].X - _x0 >= _cx + 5)
        {
            room.ModuleName = "Ascenseur";
            foreach (var c in room.Cells) P.SetGround(c.X, c.Y, GF.Linoleum, 0, _lvl);
            float ex = (float)room.Cells.Average(c => c.X), ey = (float)room.Cells.Average(c => c.Y);
            P.Lights.Add(new LightSpec { Pos = new Vector2(ex * 16 + 8, ey * 16 + 8), Level = _lvl, Color = new Color(1f, 0.95f, 0.8f), Energy = 1.2f, Radius = 46f });
            return;
        }
        room.ModuleName = "Cage d'escalier";
        foreach (var c in room.Cells) P.SetGround(c.X, c.Y, GF.Concrete, 0, _lvl);
        float r = _rng.Float();
        if (r < 0.3f) return;
        float cx = (float)room.Cells.Average(c => c.X), cy = (float)room.Cells.Average(c => c.Y);
        P.Lights.Add(new LightSpec
        {
            Pos = new Vector2(cx * 16 + 8, cy * 16 + 8), Level = _lvl,
            Color = new Color(0.7f, 0.95f, 0.82f), Energy = 1.15f, Radius = 80f, Shadow = true,
            Anim = r < 0.55f ? (byte)1 : r < 0.68f ? (byte)5 : (byte)0,
        });
    }

    private static readonly Color[] NeonColors =
    {
        new(1f, 0.18f, 0.55f), new(0.15f, 0.9f, 1f), new(1f, 0.16f, 0.1f), new(0.3f, 1f, 0.4f), new(1f, 0.62f, 0.1f), new(0.62f, 0.32f, 1f), new(1f, 0.8f, 0.55f),
    };

    /// <summary>
    /// Enseignes au néon sur les façades donnant sur la rue : une lumière colorée qui grésille sur le trottoir,
    /// et l'enseigne elle-même sur les murs vus de face (côté sud).
    /// </summary>
    private void NeonSigns(BuildingType type)
    {
        int want = type switch
        {
            BuildingType.Shop => _rng.Range(2, 3),
            BuildingType.Warehouse => 0,
            BuildingType.Hospital => 1,
            _ => _rng.Chance(0.6f) ? 1 : 0,
        };
        if (want == 0) return;
        var cells = FacadeCells().Where(f => C(f.lx, f.ly) == ExtWall && StreetFacing(f.lx, f.ly, f.ox, f.oy)).ToList();
        _rng.Shuffle(cells);
        // Les murs vus de face d'abord : l'enseigne s'y lit.
        cells.Sort((a, b) => (b.oy == 1).CompareTo(a.oy == 1));
        var taken = new List<Vector2I>();
        foreach (var f in cells)
        {
            if (taken.Count >= want) break;
            if (taken.Any(t => Math.Abs(t.X - f.lx) + Math.Abs(t.Y - f.ly) < 6)) continue;
            int wx = f.lx + _x0 + f.ox, wy = f.ly + _y0 + f.oy;
            int k = type == BuildingType.Hospital ? 3 : _rng.Next(NeonColors.Length);
            bool sign = f.oy == 1 && WallLike(C(f.lx + 1, f.ly)) && P.In(wx + 1, wy);
            if (sign) P.Props.Add(new PropSpec { Id = type == BuildingType.Hospital ? "neon_cross" : "neon_" + k, Cell = new Vector2I(wx, wy), Level = 0 });
            P.Lights.Add(new LightSpec
            {
                Pos = new Vector2(wx * 16 + (sign ? 16 : 8), wy * 16 + 8), Level = 0,
                Color = NeonColors[k], Energy = 1.3f, Radius = 95f, Shadow = true, Anim = (byte)(_rng.Chance(0.3f) ? 1 : 4),
            });
            taken.Add(new Vector2I(f.lx, f.ly));
        }
    }
    /// <summary>Bloc cellulaire : rangée de barreaux + cloisons, lits et toilettes, prisonniers zombies.</summary>
    private RoomInfo BuildCells(RoomInfo room)
    {
        var b = room.Bounds;
        int bx = b.Position.X, by = b.Position.Y, w = b.Size.X;
        if (w < 7 || b.Size.Y < 6) return null;
        for (int y = by; y <= by + 3; y++)
            for (int x = bx; x < bx + w; x++)
                if (!InRoom(x, y, room.Id)) return null;
        if (room.DoorInside.Any(d => d.Y <= by + 4)) return null;
        for (int x = bx; x < bx + w; x++) P.SetStruct(x, by + 3, StructKind.Bars, WallMat.Concrete, false, l: _lvl);
        for (int x0 = bx; x0 < bx + w - 1; x0 += 3)
        {
            int div = x0 + 2;
            if (div < bx + w - 1)
                for (int y = by; y < by + 3; y++) P.SetStruct(div, y, StructKind.Bars, WallMat.Concrete, false, l: _lvl);
            int i0 = P.Idx(x0, by, _lvl), i1 = P.Idx(x0, by + 1, _lvl), it = P.Idx(x0 + 1, by, _lvl);
            if (!P.Reserved[i0] && !P.Reserved[i1])
            {
                P.Props.Add(new PropSpec { Id = "cell_bed", Cell = new Vector2I(x0, by), Level = _lvl });
                P.Reserved[i0] = P.Reserved[i1] = true;
                P.PropBlock[i0] = P.PropBlock[i1] = 1;
            }
            if (!P.Reserved[it])
            {
                P.Props.Add(new PropSpec { Id = "toilet", Cell = new Vector2I(x0 + 1, by), Level = _lvl });
                P.Reserved[it] = true;
                P.PropBlock[it] = 1;
            }
            if (_rng.Chance(0.75f)) P.PrisonerCells.Add(new Vector3I(x0 + 1, by + 2, _lvl));
        }
        var sub = new RoomInfo { Id = room.Id, Level = _lvl, IsEntrance = room.IsEntrance, HasStairs = room.HasStairs };
        sub.Cells.AddRange(room.Cells.Where(c => c.Y > by + 3));
        sub.DoorInside.AddRange(room.DoorInside);
        if (sub.Cells.Count == 0) return null;
        sub.Bounds = new Rect2I(bx, by + 4, w, Math.Max(1, b.End.Y - (by + 4)));
        return sub;
    }

    /// <summary>Batterie d'ascenseurs (hors service) sur le mur du fond du hall : jusqu'à <paramref name="count"/> portes.</summary>
    private void PlaceElevator(RoomInfo room, int count = 1)
    {
        foreach (var c in room.Cells.OrderBy(c => c.Y).ThenBy(c => Math.Abs(c.X - room.Bounds.GetCenter().X)))
        {
            int lx = c.X - _x0, ly = c.Y - _y0 - 1;
            byte k = C(lx, ly);
            if (k != IntWall || InCore(lx, ly) || _rampMask[L(lx, ly)]) continue;
            if (!WallLike(C(lx - 1, ly)) && C(lx - 1, ly) != IntWall) continue;
            if (!WallLike(C(lx + 1, ly)) && C(lx + 1, ly) != IntWall) continue;
            int i = P.Idx(c.X, c.Y - 1, _lvl);
            var s = P.Structs[i];
            if (!s.Has || s.Kind != StructKind.Wall) continue;
            s.Variant = StructVariant.Elevator;
            s.State = StructState.Intact;
            P.Structs[i] = s;
            if (--count <= 0) return;
        }
    }

    /// <summary>Le sol sous un mur reprend le sol de la pièce voisine (visible par les portes ouvertes / brèches).</summary>
    private void GroundUnderWalls()
    {
        for (int ly = 0; ly < _h; ly++)
            for (int lx = 0; lx < _w; lx++)
            {
                byte c = C(lx, ly);
                if (c == Out || c == Floor) continue;
                int wx = lx + _x0, wy = ly + _y0;
                if (c == Stair) { P.SetGround(wx, wy, GF.Concrete, 0, _lvl); continue; }
                GF f = GF.Rubble; int v = 0;
                foreach (var (dx, dy) in Dirs4)
                    if (C(lx + dx, ly + dy) == Floor)
                    {
                        int j = P.Idx(wx + dx, wy + dy, _lvl);
                        f = P.Fam[j]; v = P.Var[j];
                        break;
                    }
                P.SetGround(wx, wy, f, v, _lvl);
            }
    }
}
