using System;
using System.Collections.Generic;
using Godot;
using Ketchup.Art;
using Ketchup.Gameplay;
using Ketchup.World;

namespace Ketchup.Horde;

/// <summary>Données d'un zombie : struct en mémoire contiguë (aucun nœud par zombie).</summary>
public struct Zombie
{
    public Vector2 Pos, Vel, WanderDir;
    public float Hp, Speed, AnimT, AttackCd, AlertT, WanderT, Flash, ClimbT;
    public byte Variant, Facing, State, Level; // Facing : 0 S, 1 E, 2 N, 3 O ; State : 0 errance, 1 traque, 2 attaque soldat, 3 attaque structure, 4 escalier
    public bool Crawler, Dead;
}

/// <summary>
/// Gestionnaire centralisé orienté données de la horde (2 000 à 5 000 zombies), multi-étages :
/// <list type="bullet">
/// <item>déplacement par Flow Field 3D global (O(1) par zombie), avec montée/descente d'escaliers ; recalcul en tâche de fond
/// quand la grille (mur détruit, barricade, porte) ou la position des soldats change ;</item>
/// <item>Spatial Hash 3D (une cellule = une tuile d'un étage) pour la séparation, les collisions et les impacts de balles ;</item>
/// <item>bruit des tirs propagé à l'étage et, atténué, aux étages voisins ;</item>
/// <item>rendu GPU instancié : MultiMeshInstance2D + shader d'atlas (frame dans INSTANCE_CUSTOM). Une MultiMesh par rangée de tuiles
/// et par étage, placée dans le conteneur Y-Sort de l'étage : tri correct avec murs/mobilier/soldats ;
/// seules les bandes visibles des étages affichés sont envoyées au GPU.</item>
/// </list>
/// </summary>
public partial class HordeManager : Node2D
{
    [Export] public int InitialCount = 3400;
    [Export] public int TargetPopulation = 4200;
    [Export] public float RespawnPerSecond = 5f;
    [Export] public int BandRows = 1;
    /// <summary>Distance à laquelle un zombie repère un soldat dans le noir (avec ligne de vue).</summary>
    [Export] public float SightRange = 80f;
    /// <summary>Un soldat dont la lampe torche est braquée sur le zombie est repéré de beaucoup plus loin.</summary>
    [Export] public float BeamSightRange = 190f;
    /// <summary>Contact : odeur, bruits de pas — repéré sans ligne de vue.</summary>
    [Export] public float SmellRange = 28f;
    private int _frame;
    [Export] public float FlareLureRadius = 300f;
    [Export] public float ClimbTime = 0.9f;

    public int Count => _n;
    public int Kills { get; private set; }
    public FlowField Flow { get; private set; }
    public double LastUpdateMs { get; private set; }
    public int ViewLevel { get; set; }
    /// <summary>Étages réellement affichés (fourni par Main) : les autres ne sont pas dessinés.</summary>
    public bool[] LevelVisible;
    /// <summary>Décalage vertical à l'écran de chaque étage (fourni par Main), pour ne dessiner que ce qui est dans le champ.</summary>
    public float[] LevelOffset;

    private Zombie[] _z = new Zombie[8192];
    private int _n;
    private CityGrid _g;
    private int W, H, Lv, Plane;
    private int[] _head, _next;
    private List<Soldier> _soldiers;
    private DecalLayer[] _decals;
    private Vector2 _flare;
    private Rng _rng;
    private readonly List<(Vector2 pos, float r, int level)> _noise = new();

    // rendu par bandes [niveau][bande]
    private MultiMesh[][] _bandMM;
    private float[][][] _bandBuf;
    private int[][] _bandCap, _bandPrev;
    private int[] _bandCount, _rowStart, _order;
    private int _bands;
    private static readonly Aabb BigAabb = new(new Vector3(-4096, -8192, -1), new Vector3(16384, 16384, 2));

    private int _lastStructVersion = -1;
    private readonly List<int> _targets = new();
    private readonly HashSet<int> _lastTargetSet = new();
    private float _flowTimer, _spawnAcc;

    public void Setup(CityGrid grid, LevelLayer[] levels, List<Soldier> soldiers, DecalLayer[] decals, Vector2 flare,
                      IEnumerable<Vector3I> prisoners, IEnumerable<Vector3I> indoor, int seed)
    {
        _g = grid; W = grid.W; H = grid.H; Lv = grid.L; Plane = grid.Plane;
        _soldiers = soldiers; _decals = decals; _flare = flare;
        _rng = new Rng(seed ^ 0x2B0B);
        _head = new int[Plane * Lv];
        _next = new int[_z.Length];
        Flow = new FlowField(W, H, Lv, grid.StairUp, grid.BaseLink);
        ProcessPhysicsPriority = -10; // avant les soldats : le Spatial Hash est à jour quand ils tirent

        var quad = DecalLayer.Quad(CharacterArt.CellW, CharacterArt.CellH, -CharacterArt.CellW / 2f, -CharacterArt.FeetY);
        var mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/atlas_instanced.gdshader") };
        mat.SetShaderParameter("atlas_cells", new Vector2(CharacterArt.ZombieCols, CharacterArt.ZombieVariants * CharacterArt.ZombieDirs));

        _bands = (H + BandRows - 1) / BandRows;
        _bandMM = new MultiMesh[Lv][];
        _bandBuf = new float[Lv][][];
        _bandCap = new int[Lv][];
        _bandPrev = new int[Lv][];
        _bandCount = new int[_bands];
        _rowStart = new int[_bands + 1];
        _order = new int[_z.Length];
        for (int l = 0; l < Lv; l++)
        {
            _bandMM[l] = new MultiMesh[_bands];
            _bandBuf[l] = new float[_bands][];
            _bandCap[l] = new int[_bands];
            _bandPrev[l] = new int[_bands];
            for (int b = 0; b < _bands; b++)
            {
                if (!BandHasFloor(l, b)) continue; // étage sans plancher sur ces rangées : aucun zombie possible, pas de nœud
                var mm = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
                    UseColors = true,
                    UseCustomData = true,
                    Mesh = quad,
                };
                _bandCap[l][b] = 8;
                mm.InstanceCount = 8;
                mm.VisibleInstanceCount = 0;
                RenderingServer.MultimeshSetCustomAabb(mm.GetRid(), BigAabb);
                _bandMM[l][b] = mm;
                _bandBuf[l][b] = new float[8 * 16];
                levels[l].Entities.AddChild(new MultiMeshInstance2D
                {
                    Multimesh = mm,
                    Texture = CharacterArt.ZombieAtlas,
                    Material = mat,
                    LightMask = GameConst.LightLayer(l),
                    Name = $"HordeBand{b}",
                    // Origine de tri Y juste au-dessus du bas de la rangée : devant les murs de la rangée précédente,
                    // derrière ceux de la rangée courante.
                    Position = new Vector2(0, BandBaseY(b)),
                });
            }
        }

        SpawnInitial(prisoners, indoor);
        BuildTargets();
        Flow.ComputeNow(_g.ZCost, _targets);
        _lastStructVersion = _g.StructureVersion;
    }

    private float BandBaseY(int b) => Mathf.Min(H, (b + 1) * BandRows) * 16 - 0.5f;

    private bool BandHasFloor(int l, int b)
    {
        if (l == 0) return true;
        for (int y = b * BandRows; y < Math.Min(H, (b + 1) * BandRows); y++)
            for (int x = 0; x < W; x++)
                if (_g.Floor[_g.Idx(x, y, l)]) return true;
        return false;
    }

    // ================================================================== apparition

    private bool Walkable(int x, int y, int l) => _g.In(x, y, l) && !_g.ZombieSolid(x, y, l);

    private Vector2 SquadCenter()
    {
        Vector2 s = Vector2.Zero; int k = 0;
        foreach (var so in _soldiers) if (so.Alive) { s += so.GlobalPosition; k++; }
        return k > 0 ? s / k : new Vector2(W * 8, H * 8);
    }

    private void SpawnInitial(IEnumerable<Vector3I> prisoners, IEnumerable<Vector3I> indoor)
    {
        var squad = SquadCenter();
        foreach (var p in prisoners) Add(GameConst.CellCenter(p.X, p.Y), p.Z, false);
        foreach (var p in indoor)
            if (Walkable(p.X, p.Y, p.Z) && GameConst.CellCenter(p.X, p.Y).DistanceTo(squad) > 160)
                Add(GameConst.CellCenter(p.X, p.Y) + new Vector2(_rng.Signed() * 4, _rng.Signed() * 4), p.Z, false);
        int lure = _n + (int)(InitialCount * 0.3f);
        int guard = 0;
        // Foule massée autour de la fusée de détresse (attirée par la lueur rouge).
        while (_n < lure && guard++ < InitialCount * 20)
        {
            var p = _flare + new Vector2(_rng.Signed(), _rng.Signed()) * _rng.Range(20f, 190f);
            var c = GameConst.ToCell(p);
            if (Walkable(c.X, c.Y, 0) && p.DistanceTo(squad) > 260) Add(p, 0, false);
        }
        guard = 0;
        while (_n < InitialCount && guard++ < InitialCount * 30)
        {
            int x = _rng.Next(W), y = _rng.Next(H);
            if (!Walkable(x, y, 0)) continue;
            var p = GameConst.CellCenter(x, y) + new Vector2(_rng.Signed() * 5, _rng.Signed() * 5);
            if (p.DistanceTo(squad) < 380) continue;
            if (_g.BuildingId[_g.Idx(x, y, 0)] >= 0 && _rng.Chance(0.7f)) continue;
            Add(p, 0, false);
        }
    }

    public void Add(Vector2 pos, int level, bool alerted)
    {
        if (_n >= _z.Length) return;
        bool crawler = _rng.Chance(0.06f);
        _z[_n++] = new Zombie
        {
            Pos = pos,
            Level = (byte)level,
            Hp = crawler ? 60 : 100,
            Speed = crawler ? 7f : _rng.Range(15f, 29f),
            Variant = (byte)_rng.Next(CharacterArt.ZombieVariants),
            Facing = (byte)_rng.Next(4),
            AnimT = _rng.Float() * 4f,
            WanderT = _rng.Float() * 3f,
            WanderDir = Vector2.FromAngle(_rng.Float() * Mathf.Tau),
            AlertT = alerted ? 20f : 0f,
            Crawler = crawler,
        };
    }

    private void Respawn(float dt)
    {
        if (_n >= TargetPopulation) return;
        _spawnAcc += dt * RespawnPerSecond;
        var squad = SquadCenter();
        while (_spawnAcc >= 1f)
        {
            _spawnAcc -= 1f;
            for (int t = 0; t < 12; t++) // la marée arrive par les bords, hors champ
            {
                int side = _rng.Next(4);
                int x = side switch { 0 => 1, 1 => W - 2, _ => _rng.Range(1, W - 2) };
                int y = side switch { 2 => 1, 3 => H - 2, _ => _rng.Range(1, H - 2) };
                if (!Walkable(x, y, 0)) continue;
                var p = GameConst.CellCenter(x, y);
                if (p.DistanceTo(squad) < 420) continue;
                Add(p, 0, _rng.Chance(0.5f));
                break;
            }
        }
    }

    // ================================================================== bruit

    /// <summary>Un coup de feu alerte les zombies dans un rayon ; le son traverse les planchers (rayon réduit).</summary>
    public void MakeNoise(Vector2 pos, float radius, int level) => _noise.Add((pos, radius, level));

    private void ProcessNoise()
    {
        foreach (var (pos, r0, lvl) in _noise)
            for (int l = Math.Max(0, lvl - 1); l <= Math.Min(Lv - 1, lvl + 1); l++)
            {
                float r = l == lvl ? r0 : r0 * 0.45f;
                var c0 = GameConst.ToCell(pos - new Vector2(r, r));
                var c1 = GameConst.ToCell(pos + new Vector2(r, r));
                float r2 = r * r;
                for (int y = Math.Max(0, c0.Y); y <= Math.Min(H - 1, c1.Y); y++)
                    for (int x = Math.Max(0, c0.X); x <= Math.Min(W - 1, c1.X); x++)
                        for (int j = _head[_g.Idx(x, y, l)]; j != -1; j = _next[j])
                            if (_z[j].Pos.DistanceSquaredTo(pos) < r2) _z[j].AlertT = Mathf.Max(_z[j].AlertT, 14f);
            }
        _noise.Clear();
    }

    // ================================================================== mise à jour

    private void BuildTargets()
    {
        _targets.Clear();
        foreach (var s in _soldiers)
        {
            if (!s.Alive) continue;
            var c = GameConst.ToCell(s.GlobalPosition);
            if (_g.In(c.X, c.Y, s.Level)) _targets.Add(_g.Idx(c.X, c.Y, s.Level));
        }
        if (_targets.Count == 0)
        {
            var c = GameConst.ToCell(_flare);
            _targets.Add(_g.Idx(Math.Clamp(c.X, 0, W - 1), Math.Clamp(c.Y, 0, H - 1), 0));
        }
    }

    private void UpdateFlow(float dt)
    {
        Flow.Poll();
        _flowTimer -= dt;
        if (_flowTimer > 0) return;
        BuildTargets();
        bool changed = _targets.Count != _lastTargetSet.Count;
        if (!changed) foreach (int t in _targets) if (!_lastTargetSet.Contains(t)) { changed = true; break; }
        if (!changed && _g.StructureVersion == _lastStructVersion) return;
        if (Flow.Request(_g.ZCost, _targets))
        {
            _lastTargetSet.Clear();
            foreach (int t in _targets) _lastTargetSet.Add(t);
            _lastStructVersion = _g.StructureVersion;
            _flowTimer = 0.12f;
        }
    }

    private void Compact()
    {
        for (int i = 0; i < _n; i++)
        {
            if (!_z[i].Dead) continue;
            _z[i] = _z[--_n];
            i--;
        }
    }

    private int HashIdx(in Zombie z)
    {
        int cx = Math.Clamp((int)(z.Pos.X / 16), 0, W - 1);
        int cy = Math.Clamp((int)(z.Pos.Y / 16), 0, H - 1);
        return _g.Idx(cx, cy, z.Level);
    }

    private void BuildHash()
    {
        Array.Fill(_head, -1);
        for (int i = 0; i < _n; i++)
        {
            int c = HashIdx(_z[i]);
            _next[i] = _head[c];
            _head[c] = i;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_g == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        float dt = (float)delta;
        Compact();
        Respawn(dt);
        BuildHash();
        ProcessNoise();
        UpdateFlow(dt);
        Simulate(dt);
        LastUpdateMs = sw.Elapsed.TotalMilliseconds;
    }

    public override void _Process(double delta)
    {
        if (_g != null) Render();
    }

    private bool Solid(float px, float py, int l) => _g.ZombieSolidAt(px, py, l);

    private void Simulate(float dt)
    {
        var dist = Flow.Dist;
        var dirs = Flow.Dir;
        int sc = _soldiers.Count;
        Span<Vector2> sp = stackalloc Vector2[Math.Max(1, sc)];
        Span<int> sl = stackalloc int[Math.Max(1, sc)];
        Span<Vector2> sa = stackalloc Vector2[Math.Max(1, sc)];
        for (int s = 0; s < sc; s++) { sp[s] = _soldiers[s].GlobalPosition; sl[s] = _soldiers[s].Alive ? _soldiers[s].Level : -1; sa[s] = _soldiers[s].AimDir; }
        _frame++;
        float beamCos = Mathf.Cos(Mathf.DegToRad(26f));

        for (int i = 0; i < _n; i++)
        {
            ref Zombie z = ref _z[i];
            if (z.Dead) continue;
            z.AttackCd -= dt;
            z.AlertT -= dt;
            z.Flash = Mathf.Max(0, z.Flash - dt * 7f);
            int lv = z.Level;
            int cx = Math.Clamp((int)(z.Pos.X / 16), 0, W - 1), cy = Math.Clamp((int)(z.Pos.Y / 16), 0, H - 1);
            // Cellule de lecture du Flow Field : un zombie dans la partie libre d'une cellule de cloison
            // lit la cellule voisine praticable de son côté du mur.
            int fx = cx, fy = cy;
            if (_g.ZombieSolid(cx, cy, lv))
            {
                var off = z.Pos - GameConst.CellCenter(cx, cy);
                int ax = off.X >= 0 ? 1 : -1, ay = off.Y >= 0 ? 1 : -1;
                bool xFirst = MathF.Abs(off.X) > MathF.Abs(off.Y);
                int x1 = xFirst ? cx + ax : cx, y1 = xFirst ? cy : cy + ay;
                int x2 = xFirst ? cx : cx + ax, y2 = xFirst ? cy + ay : cy;
                if (Walkable(x1, y1, lv)) { fx = x1; fy = y1; }
                else if (Walkable(x2, y2, lv)) { fx = x2; fy = y2; }
            }
            int ci = _g.Idx(fx, fy, lv);

            // Soldat le plus proche sur le même étage
            int target = -1; float bestD2 = float.MaxValue;
            for (int s = 0; s < sc; s++)
            {
                if (sl[s] != lv) continue;
                float d2 = z.Pos.DistanceSquaredTo(sp[s]);
                if (d2 < bestD2) { bestD2 = d2; target = s; }
            }

            Vector2 desired = Vector2.Zero;
            float speed = z.Speed;
            byte fdir = Flow.Ready ? dirs[ci] : FlowField.NoDir;
            // Perception : par défaut un zombie erre. Il ne traque que s'il est alerté — bruit (tirs), vue d'un soldat
            // proche, lampe torche braquée sur lui, contact — ou contaminé par des voisins déjà en chasse.
            if (target >= 0 && z.AlertT < 4f && ((i + _frame) & 7) == 0)
            {
                float d = Mathf.Sqrt(bestD2);
                bool sensed = d < SmellRange;
                if (!sensed && d < BeamSightRange)
                {
                    var toZ = (z.Pos - sp[target]) / Mathf.Max(d, 0.001f);
                    bool inBeam = toZ.Dot(sa[target]) > beamCos;
                    if ((d < SightRange || inBeam) && _g.LineOfSight(z.Pos, sp[target], lv)) sensed = true;
                }
                if (sensed) z.AlertT = Mathf.Max(z.AlertT, 9f);
            }
            bool chase = z.AlertT > 0;

            if (target >= 0 && bestD2 < 11f * 11f)
            {
                z.State = 2; // corps à corps
                z.ClimbT = 0;
                FaceTo(ref z, sp[target] - z.Pos);
                if (z.AttackCd <= 0)
                {
                    z.AttackCd = 0.9f;
                    _soldiers[target].TakeDamage(z.Crawler ? 3f : 6f);
                }
            }
            else if (chase && (fdir == FlowField.Up || fdir == FlowField.Down))
            {
                // Prendre l'escalier : on se recentre sur la marche puis on change d'étage.
                z.State = 4;
                var center = GameConst.CellCenter(cx, cy);
                desired = (center - z.Pos).LengthSquared() > 4f ? (center - z.Pos).Normalized() : Vector2.Zero;
                speed *= 0.5f;
                z.ClimbT += dt;
                if (z.ClimbT >= ClimbTime * (z.Crawler ? 2.5f : 1f))
                {
                    z.ClimbT = 0;
                    int nl = fdir == FlowField.Up ? GameConst.Above(lv) : GameConst.Below(lv);
                    if (nl >= 0 && !_g.ZombieSolid(cx, cy, nl)) z.Level = (byte)nl;
                }
            }
            else
            {
                z.ClimbT = 0;
                if (chase && fdir < 8)
                {
                    z.State = 1;
                    var nextCenter = GameConst.CellCenter(fx + FlowField.DX[fdir], fy + FlowField.DY[fdir]);
                    desired = (nextCenter - z.Pos).Normalized();
                }
                else if (chase && target >= 0 && bestD2 < 200f * 200f)
                {
                    z.State = 1;
                    desired = (sp[target] - z.Pos).Normalized();
                }
                else
                {
                    z.State = 0;
                    z.WanderT -= dt;
                    if (z.WanderT <= 0)
                    {
                        z.WanderT = _rng.Range(1.5f, 4.5f);
                        if (lv == 0 && z.Pos.DistanceTo(_flare) < FlareLureRadius) // attirés par la lueur rouge
                            z.WanderDir = (_flare + Vector2.FromAngle(_rng.Float() * Mathf.Tau) * _rng.Range(15f, 70f) - z.Pos).Normalized();
                        else
                            z.WanderDir = _rng.Chance(0.35f) ? Vector2.Zero : Vector2.FromAngle(_rng.Float() * Mathf.Tau);
                    }
                    desired = z.WanderDir;
                    speed *= 0.3f;
                }
            }

            // Séparation (Spatial Hash 3x3 du même étage, voisins plafonnés)
            Vector2 sep = Vector2.Zero;
            int checks = 0;
            for (int ny = Math.Max(0, cy - 1); ny <= Math.Min(H - 1, cy + 1) && checks < 16; ny++)
                for (int nx = Math.Max(0, cx - 1); nx <= Math.Min(W - 1, cx + 1) && checks < 16; nx++)
                    for (int j = _head[_g.Idx(nx, ny, lv)]; j != -1 && checks < 16; j = _next[j])
                    {
                        if (j == i || _z[j].Level != lv) continue;
                        Vector2 d = z.Pos - _z[j].Pos;
                        float d2 = d.LengthSquared();
                        if (_z[j].AlertT > 4f && z.AlertT < 1f && d2 < 500f && _rng.Float() < dt * 1.5f) z.AlertT = _z[j].AlertT * 0.6f; // contagion de la horde
                        if (d2 < 36f)
                        {
                            checks++;
                            if (d2 < 0.0001f) d = new Vector2(i % 2 == 0 ? 0.1f : -0.1f, 0.05f);
                            float dl = Mathf.Sqrt(d2) + 0.001f;
                            sep += d / dl * (6f - dl);
                        }
                    }
            if (target >= 0 && bestD2 < 100f)
            {
                var d = z.Pos - sp[target];
                float dl = Mathf.Sqrt(bestD2) + 0.001f;
                sep += d / dl * (10f - dl) * 2f;
            }

            var here = _g.StructAt(cx, cy, lv);
            if (here != null && here.Kind == StructKind.Window) speed *= 0.4f; // enjambe une fenêtre brisée

            Vector2 vel = desired * speed + sep * 9f;
            z.Vel = vel;
            Vector2 np = z.Pos + vel * dt;
            const float R = 3.5f;
            if (vel.X != 0 && !Solid(np.X + Mathf.Sign(vel.X) * R, z.Pos.Y, lv)) z.Pos.X = np.X;
            if (vel.Y != 0 && !Solid(z.Pos.X, np.Y + Mathf.Sign(vel.Y) * R, lv)) z.Pos.Y = np.Y;

            // Bloqué par une structure sur le chemin du Flow Field : on la frappe.
            if (z.State == 1 && desired != Vector2.Zero)
            {
                var probe = GameConst.ToCell(z.Pos + desired * (R + 4f));
                if (_g.ZombieSolid(probe.X, probe.Y, lv))
                {
                    var st = _g.StructAt(probe.X, probe.Y, lv);
                    if (st != null && st.Kind != StructKind.Bars)
                    {
                        z.State = 3;
                        FaceTo(ref z, desired);
                        if (z.AttackCd <= 0)
                        {
                            z.AttackCd = 0.8f + _rng.Float() * 0.2f;
                            st.ApplyDamage(z.Crawler ? 4f : 9f);
                            if (st.Kind == StructKind.BarbedWire) DamageZombie(i, 7f, -desired, false);
                        }
                    }
                }
            }

            if (z.State <= 1 && vel.LengthSquared() > 4f) FaceTo(ref z, vel);
            z.AnimT += dt * (z.State == 2 || z.State == 3 ? 1f : Mathf.Clamp(vel.Length() / 18f, 0.15f, 1.8f));
        }
    }

    private static void FaceTo(ref Zombie z, Vector2 d)
    {
        if (Mathf.Abs(d.X) > Mathf.Abs(d.Y) * 1.1f) z.Facing = d.X > 0 ? (byte)1 : (byte)3;
        else if (Mathf.Abs(d.Y) > 0.001f) z.Facing = d.Y > 0 ? (byte)0 : (byte)2;
    }

    // ================================================================== combat

    /// <summary>
    /// Lancer de rayon sur un étage à travers la grille spatiale : renvoie le premier zombie touché (index) ou la structure
    /// qui arrête la balle. Les vitres intactes traversées volent en éclats.
    /// </summary>
    public bool Raycast(Vector2 from, Vector2 dir, float maxDist, int level, out int hitIndex, out float hitDist, out DestructibleStructure hitStruct)
    {
        hitIndex = -1; hitDist = maxDist; hitStruct = null;
        const float step = 2f, R = 6f;
        var startCell = GameConst.ToCell(from);
        Vector2I lastCell = new(int.MinValue, 0);
        float best = float.MaxValue; int bestIdx = -1;
        DestructibleStructure lastWindow = null;
        for (float t = 0; t <= maxDist; t += step)
        {
            var c = GameConst.ToCell(from + dir * t);
            if (!_g.In(c)) { hitDist = t; break; }
            if (c != lastCell)
            {
                lastCell = c;
                for (int ny = Math.Max(0, c.Y - 1); ny <= Math.Min(H - 1, c.Y + 1); ny++)
                    for (int nx = Math.Max(0, c.X - 1); nx <= Math.Min(W - 1, c.X + 1); nx++)
                        for (int j = _head[_g.Idx(nx, ny, level)]; j != -1; j = _next[j])
                        {
                            if (_z[j].Dead || _z[j].Level != level) continue;
                            Vector2 oc = _z[j].Pos + new Vector2(0, -3) - from; // plan du sol (cohérent avec la grille)
                            float tc = oc.Dot(dir);
                            if (tc < 0) continue;
                            float d2 = oc.LengthSquared() - tc * tc;
                            float r = _z[j].Crawler ? 4f : R;
                            if (d2 > r * r) continue;
                            float th = tc - Mathf.Sqrt(r * r - d2);
                            if (th < best && th <= maxDist) { best = th; bestIdx = j; }
                        }
            }
            {
                var s = _g.StructAt(c.X, c.Y, level);
                if (s != null && (c != startCell || s.ShapeMask >= 0))
                {
                    var p = from + dir * t;
                    bool inside = s.ShapeMask < 0 || CityGrid.InThin(s.ShapeMask, p.X - c.X * 16f, p.Y - c.Y * 16f);
                    if (inside && s.Kind == StructKind.Window && s.State != StructState.Destroyed && !s.Boarded && s != lastWindow)
                    {
                        lastWindow = s;
                        if (best > t) s.ApplyDamage(18f);
                    }
                    if (inside && s.BlocksBullets)
                    {
                        if (best < t) break;
                        hitStruct = s;
                        hitDist = t;
                        return false;
                    }
                }
            }
            if (best <= t) break;
        }
        if (bestIdx >= 0) { hitIndex = bestIdx; hitDist = best; return true; }
        return false;
    }

    public Vector2 ZombiePos(int i) => _z[i].Pos;
    public bool IsValid(int i) => i >= 0 && i < _n && !_z[i].Dead;

    public void DamageZombie(int i, float dmg, Vector2 dir, bool bullet = true)
    {
        ref Zombie z = ref _z[i];
        if (z.Dead) return;
        z.Hp -= dmg;
        z.Flash = 1f;
        z.AlertT = Mathf.Max(z.AlertT, 15f);
        var kb = z.Pos + dir * 2.5f;
        if (!Solid(kb.X, kb.Y, z.Level)) z.Pos = kb;
        var decals = _decals[z.Level];
        if (bullet && GD.Randf() < 0.55f) decals.Blood(z.Pos + dir * GD.Randf() * 10f);
        if (z.Hp <= 0)
        {
            z.Dead = true;
            Kills++;
            decals.Blood(z.Pos, true);
            decals.Add(z.Variant, 1, z.Pos + new Vector2(0, -3), dir.Angle() + GD.Randf() * 0.6f - 0.3f);
        }
        else if (!z.Crawler && z.Hp < 35 && GD.Randf() < 0.18f)
        {
            z.Crawler = true; // jambes touchées : il rampe
            z.Speed = 7f;
        }
    }

    /// <summary>Zombie le plus proche dans un cône, sur un étage, avec ligne de vue (acquisition de cible des soldats).</summary>
    public int FindTarget(Vector2 from, Vector2 aimDir, float range, float cosHalfAngle, bool requireLos, int level)
    {
        var c0 = GameConst.ToCell(from - new Vector2(range, range));
        var c1 = GameConst.ToCell(from + new Vector2(range, range));
        float bestD2 = range * range; int best = -1;
        for (int y = Math.Max(0, c0.Y); y <= Math.Min(H - 1, c1.Y); y++)
            for (int x = Math.Max(0, c0.X); x <= Math.Min(W - 1, c1.X); x++)
                for (int j = _head[_g.Idx(x, y, level)]; j != -1; j = _next[j])
                {
                    if (_z[j].Dead || _z[j].Level != level) continue;
                    Vector2 d = _z[j].Pos - from;
                    float d2 = d.LengthSquared();
                    if (d2 >= bestD2 || d2 < 1f) continue;
                    if (d.Dot(aimDir) < cosHalfAngle * Mathf.Sqrt(d2)) continue;
                    if (requireLos && !_g.LineOfSight(from, _z[j].Pos, level)) continue;
                    bestD2 = d2; best = j;
                }
        return best;
    }

    /// <summary>Densité de zombies par cellule (tous étages confondus) pour la minimap.</summary>
    public void FillDensity(byte[] dst)
    {
        Array.Clear(dst);
        for (int i = 0; i < _n; i++)
        {
            int cx = (int)(_z[i].Pos.X / 16), cy = (int)(_z[i].Pos.Y / 16);
            if ((uint)cx < (uint)W && (uint)cy < (uint)H)
            {
                int k = cy * W + cx;
                if (dst[k] < 255) dst[k]++;
            }
        }
    }

    public int CountOnLevel(int level)
    {
        int c = 0;
        for (int i = 0; i < _n; i++) if (_z[i].Level == level) c++;
        return c;
    }

    public bool AnyZombieInCell(Vector2I c, int level)
    {
        if (!_g.In(c.X, c.Y, level)) return false;
        for (int j = _head[_g.Idx(c.X, c.Y, level)]; j != -1; j = _next[j]) if (!_z[j].Dead) return true;
        return false;
    }

    // ================================================================== rendu

    private void Render()
    {
        var view = GetViewport().GetCanvasTransform().AffineInverse() * GetViewportRect();
        int vb0 = Math.Max(0, (int)((view.Position.Y - 32) / 16 / BandRows));
        int vb1 = Math.Min(_bands - 1, (int)((view.End.Y + 48) / 16 / BandRows));
        float vx0 = view.Position.X - 32, vx1 = view.End.X + 32;

        for (int l = 0; l < Lv; l++)
        {
            var mms = _bandMM[l];
            if (l > ViewLevel || (LevelVisible != null && !LevelVisible[l]))
            {
                // étage masqué (son calque est invisible) : on vide simplement les bandes encore remplies
                for (int b = 0; b < _bands; b++)
                    if (_bandPrev[l][b] != 0 && mms[b] != null) { mms[b].VisibleInstanceCount = 0; _bandPrev[l][b] = 0; }
                continue;
            }
            if (LevelOffset != null)
            {
                vb0 = Math.Max(0, (int)((view.Position.Y - LevelOffset[l] - 32) / 16 / BandRows));
                vb1 = Math.Min(_bands - 1, (int)((view.End.Y - LevelOffset[l] + 48) / 16 / BandRows));
            }
            Array.Clear(_bandCount);
            for (int i = 0; i < _n; i++)
            {
                ref Zombie z = ref _z[i];
                if (z.Dead || z.Level != l || z.Pos.X < vx0 || z.Pos.X > vx1) continue;
                int b = Math.Clamp((int)(z.Pos.Y / 16) / BandRows, 0, _bands - 1);
                if (b >= vb0 && b <= vb1) _bandCount[b]++;
            }
            _rowStart[0] = 0;
            for (int b = 0; b < _bands; b++) _rowStart[b + 1] = _rowStart[b] + _bandCount[b];
            Array.Copy(_rowStart, _bandCount, _bands); // réutilisé comme curseur d'écriture
            for (int i = 0; i < _n; i++)
            {
                ref Zombie z = ref _z[i];
                if (z.Dead || z.Level != l || z.Pos.X < vx0 || z.Pos.X > vx1) continue;
                int b = Math.Clamp((int)(z.Pos.Y / 16) / BandRows, 0, _bands - 1);
                if (b >= vb0 && b <= vb1) _order[_bandCount[b]++] = i;
            }
            for (int b = 0; b < _bands; b++)
            {
                if (mms[b] == null) continue;
                int start = _rowStart[b], count = _rowStart[b + 1] - start;
                if (count == 0)
                {
                    if (_bandPrev[l][b] != 0) { mms[b].VisibleInstanceCount = 0; _bandPrev[l][b] = 0; }
                    continue;
                }
                if (count > _bandCap[l][b])
                {
                    int cap = _bandCap[l][b];
                    while (cap < count) cap *= 2;
                    _bandCap[l][b] = cap;
                    mms[b].InstanceCount = cap;
                    _bandBuf[l][b] = new float[cap * 16];
                    RenderingServer.MultimeshSetCustomAabb(mms[b].GetRid(), BigAabb);
                }
                for (int a = start + 1; a < start + count; a++) // tri par Y dans la bande
                {
                    int v = _order[a]; float y = _z[v].Pos.Y; int k = a - 1;
                    while (k >= start && _z[_order[k]].Pos.Y > y) { _order[k + 1] = _order[k]; k--; }
                    _order[k + 1] = v;
                }
                float baseY = BandBaseY(b);
                var buf = _bandBuf[l][b];
                for (int a = 0; a < count; a++)
                {
                    ref Zombie z = ref _z[_order[start + a]];
                    int o = a * 16;
                    buf[o] = 1; buf[o + 1] = 0; buf[o + 2] = 0; buf[o + 3] = Mathf.Round(z.Pos.X);
                    buf[o + 4] = 0; buf[o + 5] = GameConst.Up; buf[o + 6] = 0; buf[o + 7] = Mathf.Round(z.Pos.Y) - baseY;
                    float shade = 0.82f + (z.Variant % 3) * 0.06f;
                    buf[o + 8] = shade; buf[o + 9] = shade; buf[o + 10] = shade; buf[o + 11] = 1;
                    int col;
                    if (z.Crawler) col = CharacterArt.ZCrawl0 + ((int)(z.AnimT * 3f) & 1);
                    else if (z.State == 2 || z.State == 3) col = CharacterArt.ZAttack0 + Math.Clamp((int)((0.9f - z.AttackCd) / 0.3f), 0, 2);
                    else if (z.Vel.LengthSquared() < 6f && z.State != 4) col = CharacterArt.ZIdle;
                    else col = CharacterArt.ZWalk0 + ((int)(z.AnimT * 7f) & 3);
                    buf[o + 12] = col;
                    buf[o + 13] = z.Variant * CharacterArt.ZombieDirs + (z.Facing == 3 ? 1 : z.Facing);
                    buf[o + 14] = z.Facing == 3 ? 1 : 0;
                    buf[o + 15] = z.Flash;
                }
                RenderingServer.MultimeshSetBuffer(mms[b].GetRid(), buf);
                mms[b].VisibleInstanceCount = count;
                _bandPrev[l][b] = count;
            }
        }
    }
}
