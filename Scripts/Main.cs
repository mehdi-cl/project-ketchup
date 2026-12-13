using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ketchup.Art;
using Ketchup.Gameplay;
using Ketchup.Horde;
using Ketchup.UI;
using Ketchup.World;

namespace Ketchup;

/// <summary>
/// Point d'entrée : génère les atlas procéduraux (une seule fois par exécution), la ville (seed), les étages,
/// l'escouade, la horde et câble les systèmes entre eux.
///
/// Arguments de ligne de commande (après « -- ») :
///   --seed=N            seed de la ville
///   --dump-atlases      écrit tous les atlas en PNG ×4 dans atlas_dump/ puis quitte
///   --screenshot=path   capture après --shot-delay secondes (défaut 4) puis quitte
///   --cam=x,y           centre la caméra sur une cellule ; --zoom=z ; --view-level=n
///   --cam-type=Office   centre la caméra sur un bâtiment de ce type (--cam-nth=k) ; --dump-map=path  plan de la ville en PNG
/// Touches : F5 nouveau niveau, F2 capture, PgUp/PgDn étage affiché.
/// </summary>
public partial class Main : Node2D
{
    private static int? _nextSeed;
    private static bool _artBuilt;

    [Export] public PackedScene SoldierScene;

    private OrganicCityGenerator _gen;
    private HordeManager _horde;
    private CameraController _cam;
    private SquadController _squad;
    private BuildManager _build;
    private FxLayer _fx;
    private Hud _hud;
    private Node2D _world;

    private LevelLayer[] _levels;
    private DecalLayer[] _decals;
    private CityGrid _grid;
    private readonly List<Soldier> _soldiers = new();
    private readonly Dictionary<DestructibleStructure, float> _doorClose = new();
    private float _doorT;

    private int _viewOffset;       // décalage manuel PgUp/PgDn par rapport à l'étage du soldat actif
    private int _lastLeaderLevel = -1;

    private string _shotPath;
    private float _shotDelay = 4f, _time;
    private Soldier _walk; private Vector3I _walkGoal; private int _walkLast = -1;
    // Test de l'ascenseur : passager, bâtiment, étape du scénario, appuis différés (--lift-go), pire image du trajet.
    private Soldier _liftS; private BuildingInfo _liftB; private int _liftStep, _liftGo, _liftLast = -1; private float _liftT0, _liftWorst;
    private Dictionary<string, string> _args;

    private int _seed;

    /// <summary>Les atlas doivent exister avant le _Ready des enfants (HUD, soldats).</summary>
    public override void _EnterTree()
    {
        _args = ParseArgs();
        int seed = _nextSeed ?? (_args.TryGetValue("seed", out var s) && int.TryParse(s, out var si) ? si : (int)(Time.GetUnixTimeFromSystem() % 100000));
        _nextSeed = seed;
        _seed = seed;
        var t0 = Time.GetTicksMsec();
        if (!_artBuilt)
        {
            GroundTiles.Build(seed);
            StructureArt.Register();
            PropCatalog.Register();
            SpriteAtlas.Build();
            CharacterArt.Build();
            _artBuilt = true;
        }
        GD.Print($"[Ketchup] atlas : {Time.GetTicksMsec() - t0} ms");
    }

    public override void _Ready()
    {
        int seed = _seed;
        ulong t0;

        if (_args.ContainsKey("dump-atlases"))
        {
            DumpAtlases();
            GetTree().Quit();
            return;
        }

        _gen = GetNode<OrganicCityGenerator>("Generator");
        _horde = GetNode<HordeManager>("Horde");
        _cam = GetNode<CameraController>("Camera");
        _world = GetNode<Node2D>("World");
        _fx = GetNode<FxLayer>("Overlay/Fx");
        _squad = GetNode<SquadController>("Overlay/Squad");
        _build = GetNode<BuildManager>("Overlay/Build");
        _hud = GetNode<Hud>("HUD");
        GetNode<CanvasModulate>("Night").Color = GameConst.NightColor;
        // Halo des sources lumineuses : tout ce qui dépasse le blanc (néons, flammes, sols sous une lampe vive) bave en lumière.
        if (!_args.ContainsKey("no-glow"))
        {
            GetViewport().UseHdr2D = true;
            AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Canvas,
                    GlowEnabled = true,
                    GlowIntensity = 0.9f,
                    GlowStrength = 1.05f,
                    GlowBloom = 0.04f,
                    GlowHdrThreshold = 0.92f,
                    GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Screen,
                },
            });
        }
        SoldierScene ??= GD.Load<PackedScene>("res://Scenes/Soldier.tscn");

        // ---------- ville
        _gen.Seed = seed;
        t0 = Time.GetTicksMsec();
        var plan = _gen.Generate();
        GD.Print($"[Ketchup] génération ({plan.W}x{plan.H}x{plan.L}, {plan.Buildings.Count} bâtiments) : {Time.GetTicksMsec() - t0} ms");

        _levels = new LevelLayer[plan.L];
        _decals = new DecalLayer[plan.L];
        for (int l = 0; l < plan.L; l++)
        {
            _levels[l] = LevelLayer.Create(_world, l);
            // décals (sang, cadavres) entre le sol et les entités Y-triées
            var d = new DecalLayer { Name = "Decals", LightMask = GameConst.LightLayer(l) };
            _levels[l].Root.AddChild(d);
            _levels[l].Root.MoveChild(d, _levels[l].Entities.GetIndex());
            _decals[l] = d;
        }

        t0 = Time.GetTicksMsec();
        _grid = _gen.Instantiate(plan, _levels);
        // Rez-de-chaussée : relief (occlusion ambiante) et clair de lune. Les étages sont cuits à leur chargement (LevelStreamer).
        _levels[0].FloorDecor.AddChild(ShadowBaker.Bake(_grid, 0));
        var moon = MoonBaker.Bake(_grid, 0);
        if (moon != null) _levels[0].Root.AddChild(moon);
        _stream = _gen.Streamer;
        _stream.LightAdded = RegisterLight;
        foreach (var child in _levels[0].Lights.GetChildren()) if (child is PointLight2D pl) RegisterLight(pl, 0);
        _grid_buildings = plan.Buildings;
        LiftCar.Setup(plan.Buildings, _levels, _soldiers, _fx);
        _lowestTop = plan.Buildings.Count > 0 ? plan.Buildings.Min(b => b.Floors) - 1 : 0;
        GD.Print($"[Ketchup] instanciation : {Time.GetTicksMsec() - t0} ms");
        t0 = Time.GetTicksMsec();
        _shells = BuildingShell.Build(plan, _levels); // façades et toits, à l'échelle des étages
        GD.Print($"[Ketchup] enveloppes : {Time.GetTicksMsec() - t0} ms, {plan.Buildings.Average(b => b.Floors):0.0} étages en moyenne");

        foreach (var (pos, size) in plan.BloodPools)
            for (int k = 0; k < 1 + size * 2; k++)
                _decals[0].Blood(pos + new Vector2((float)GD.RandRange(-6, 6), (float)GD.RandRange(-6, 6)), size > 1);

        // ---------- fusée de détresse
        var flare = new Flare { Name = "Flare", Position = plan.FlarePos + new Vector2(8, 8) };
        _levels[0].Entities.AddChild(flare);

        // ---------- escouade
        var pathfinder = new SoldierPathfinder(_grid);
        string[] names = { "Reyes", "Novak", "Okafor", "Lindqvist" };
        for (int i = 0; i < 4; i++)
        {
            var sol = SoldierScene.Instantiate<Soldier>();
            sol.Index = i;
            sol.SoldierName = names[i];
            var cell = plan.SquadCells.Count > 0 ? plan.SquadCells[i % plan.SquadCells.Count] : new Vector2I(plan.W / 2, plan.H / 2);
            sol.Position = GameConst.CellCenter(cell) + new Vector2((i % 2) * 3 - 1.5f, (i / 2) * 3 - 1.5f);
            sol.Horde = _horde; sol.Fx = _fx; sol.Squad = _squad; sol.Cam = _cam;
            sol.Decals = _decals; sol.Levels = _levels; sol.Pathfinder = pathfinder;
            sol.Name = $"Soldier{i + 1}_{names[i]}";
            _levels[0].Entities.AddChild(sol);
            sol.SetLevel(0);
            _soldiers.Add(sol);
            _squad.Soldiers.Add(sol);
        }
        _squad.Fx = _fx;
        _squad.SetPlayer(_soldiers[0]);
        foreach (var m in _squad.Mates) m.Selected = true;

        _squad.WorldRef = _world;
        _squad.Build = _build;
        _build.Squad = _squad; _build.Horde = _horde; _build.Levels = _levels; _build.Fx = _fx;
        _cam.Squad = _squad; _cam.Build = _build;
        _cam.SetBounds(plan.W, plan.H);
        _cam.SnapToLeader();

        // ---------- horde
        t0 = Time.GetTicksMsec();
        _horde.Setup(_grid, _levels, _soldiers, _decals, plan.FlarePos, plan.PrisonerCells, plan.IndoorSpawns, seed);
        GD.Print($"[Ketchup] horde : {Time.GetTicksMsec() - t0} ms");

        // ---------- HUD
        _hud.Squad = _squad; _hud.Horde = _horde; _hud.Build = _build; _hud.Grid = _grid; _hud.Seed = seed;
        var mm = _hud.Minimap;
        mm.Grid = _grid; mm.Horde = _horde; mm.Squad = _squad; mm.Cam = _cam; mm.FlarePos = plan.FlarePos;
        mm.Init();

        // ---------- pluie (espace écran)
        var rainLayer = GetNode<CanvasLayer>("Rain");
        rainLayer.AddChild(Flare.MakeRain(new Vector2(640, 360)));

        // ---------- options de test
        if (_args.TryGetValue("cam", out var cam))
        {
            var p = cam.Split(',');
            if (p.Length == 2 && int.TryParse(p[0], out var cx) && int.TryParse(p[1], out var cy))
            {
                _cam.FreeLook = true;
                _cam.Position = GameConst.CellCenter(new Vector2I(cx, cy));
            }
        }
        if (_args.TryGetValue("cam-door", out var cd) && int.TryParse(cd, out var cdi))
        {
            // Test visuel : caméra sur la k-ième porte du rez-de-chaussée
            var doors = _grid.Doors.Where(d => d.Level == 0).ToList();
            if (doors.Count > 0)
            {
                _cam.FreeLook = true;
                _cam.Position = GameConst.CellCenter(doors[cdi % doors.Count].Cell);
            }
        }
        if (_args.TryGetValue("cam-car", out var cc) && int.TryParse(cc, out var cci) && plan.Cars.Count > 0)
        {
            _cam.FreeLook = true;
            _cam.Position = plan.Cars[cci % plan.Cars.Count].Pos;
        }
        if (_args.TryGetValue("cam-type", out var ct) && Enum.TryParse<BuildingType>(ct, true, out var bt))
        {
            // Test visuel : caméra sur le premier bâtiment de ce type (Office, Apartment, Shop...) ; --cam-nth=k pour le k-ième
            var list = plan.Buildings.Where(b => b.Type == bt).ToList();
            if (list.Count > 0)
            {
                var b = list[(_args.TryGetValue("cam-nth", out var nth) && int.TryParse(nth, out var ni) ? ni : 0) % list.Count];
                _cam.FreeLook = true;
                _cam.Position = new Vector2((float)b.Cells.Average(c => c.X), (float)b.Cells.Average(c => c.Y)) * 16f;
                GD.Print($"[Ketchup] {b.Name} : {b.Cells.Count} cellules, {b.Floors} étages");
            }
        }
        if (_args.TryGetValue("tp-type", out var tt) && Enum.TryParse<BuildingType>(tt, true, out var tbt))
        {
            // Test visuel : l'escouade est déposée dans le hall d'entrée du k-ième bâtiment de ce type (--cam-nth=k)
            var list = plan.Buildings.Where(b => b.Type == tbt).ToList();
            if (list.Count > 0)
            {
                var b = list[(_args.TryGetValue("cam-nth", out var nth2) && int.TryParse(nth2, out var ni2) ? ni2 : 0) % list.Count];
                var hall = b.Rooms.FirstOrDefault(r => r.Level == 0 && r.IsEntrance) ?? b.Rooms.First(r => r.Level == 0);
                var mid = new Vector2((float)hall.Cells.Average(c => c.X), (float)hall.Cells.Average(c => c.Y));
                var free = hall.Cells.Where(c => !_grid.SoldierNavSolid(c.X, c.Y, 0)).OrderBy(c => (new Vector2(c.X, c.Y) - mid).LengthSquared()).ToList();
                for (int k = 0; k < _soldiers.Count && k < free.Count; k++) _soldiers[k].GlobalPosition = GameConst.CellCenter(free[k]);
                GD.Print($"[Ketchup] escouade dans {b.Name} #{b.Id} ({hall.ModuleName}, {hall.Cells.Count} cellules)");
            }
        }
        if (_args.ContainsKey("tp-base"))
        {
            // Test visuel : l'escouade est déposée au pied de la rampe du premier parking souterrain (--cam-nth=k)
            var list = plan.Buildings.Where(b => b.Basement).OrderByDescending(b => b.Ramp.X >= 0).ToList();
            if (list.Count > 0)
            {
                var b = list[(_args.TryGetValue("cam-nth", out var nth3) && int.TryParse(nth3, out var ni3) ? ni3 : 0) % list.Count];
                var park = b.Rooms.Where(r => r.Level == GameConst.Basement).OrderByDescending(r => r.Cells.Count).First();
                var mid = new Vector2((float)park.Cells.Average(c => c.X), (float)park.Cells.Average(c => c.Y));
                var free = park.Cells.Where(c => !_grid.SoldierNavSolid(c.X, c.Y, GameConst.Basement)).OrderBy(c => (new Vector2(c.X, c.Y) - mid).LengthSquared()).ToList();
                for (int k = 0; k < _soldiers.Count && k < free.Count; k++) { _soldiers[k].GlobalPosition = GameConst.CellCenter(free[k]); _soldiers[k].SetLevel(GameConst.Basement); }
                GD.Print($"[Ketchup] escouade au sous-sol de {b.Name} #{b.Id} ({park.Cells.Count} cellules, rampe en {b.Ramp})");
            }
        }
        if (_args.TryGetValue("cam-ramp", out var cr) && int.TryParse(cr, out var cri))
        {
            // Test visuel : caméra sur la k-ième rampe (--ramp-dir=0,1 pour ne garder qu'une orientation) ;
            // --ramp-squad=n dépose l'escouade n cellules devant le seuil (négatif : dans la trémie).
            var list = plan.Buildings.Where(b => b.Ramp.X >= 0).ToList();
            if (_args.TryGetValue("ramp-dir", out var rdir)) list = list.Where(b => $"{b.RampDir.X},{b.RampDir.Y}" == rdir).ToList();
            if (list.Count > 0)
            {
                var b = list[cri % list.Count];
                _cam.FreeLook = true; _cam.Position = GameConst.CellCenter(b.Ramp - b.RampDir * 3);
                if (_args.TryGetValue("ramp-squad", out var rsq) && int.TryParse(rsq, out var rsn))
                {
                    var side = new Vector2I(Math.Abs(b.RampDir.Y), Math.Abs(b.RampDir.X));
                    for (int k = 0; k < _soldiers.Count; k++)
                        _soldiers[k].GlobalPosition = GameConst.CellCenter(b.Ramp + b.RampDir * (rsn + (rsn < 0 ? -k / 2 : k / 2)) + side * (k % 2));
                }
                GD.Print($"[Ketchup] rampe de {b.Name} #{b.Id}, vers la rue {b.RampDir}");
            }
        }
        if (_args.TryGetValue("dump-map", out var dm)) mm.SaveBase(dm);
        if (_args.ContainsKey("test-climb"))
        {
            // Test : l'escouade peut-elle rejoindre à pied le dernier étage de chaque bâtiment à étages ?
            var path = new List<Vector3I>();
            var from = GameConst.ToCell(_soldiers[0].GlobalPosition);
            foreach (var b in plan.Buildings.Where(b => b.Floors > 1))
            {
                int top = b.Floors - 1;
                var room = b.Rooms.LastOrDefault(r => r.Level == top);
                // Un coin de pièce peut être pris derrière un meuble : il suffit qu'une cellule libre de la pièce soit joignable.
                var goal = Vector2I.Zero; bool ok = false;
                if (room != null)
                    foreach (var gc in room.Cells.Where(c => !_grid.SoldierNavSolid(c.X, c.Y, top)).Take(4))
                    {
                        goal = gc;
                        if (ok = pathfinder.FindPath(new Vector3I(from.X, from.Y, 0), new Vector3I(gc.X, gc.Y, top), path, 400000)) break;
                    }
                GD.Print($"[Ketchup] montée {b.Name} #{b.Id} ({b.Floors} étages) : {(ok ? "OK" : "ÉCHEC")}, {path.Count} pas");
                if (ok) continue;
                // Diagnostic : dernier étage atteignable, et nombre de pièces de l'étage suivant qu'on ne peut pas rejoindre.
                int reach = -1;
                for (int l = 0; l < b.Floors; l++)
                {
                    bool any = false;
                    foreach (var r in b.Rooms.Where(r => r.Level == l))
                    {
                        var g2 = r.Cells.FirstOrDefault(c => !_grid.SoldierNavSolid(c.X, c.Y, l));
                        if (pathfinder.FindPath(new Vector3I(from.X, from.Y, 0), new Vector3I(g2.X, g2.Y, l), path, 400000)) { any = true; break; }
                    }
                    if (!any) break;
                    reach = l;
                }
                GD.Print($"[Ketchup]   objectif {goal} (pièce « {room?.ModuleName} », {room?.Cells.Count} cellules, {room?.Cells.Count(c => !_grid.SoldierNavSolid(c.X, c.Y, top))} libres), origine du plan ({b.Cells.Min(c => c.X) - 1}, {b.Cells.Min(c => c.Y) - 1})");
                GD.Print($"[Ketchup]   dernier étage atteint : {reach}, escalier en {b.Stairs}, porte en {b.MainDoor}, emprise {b.Cells.Count}");
                int dl = Math.Min(reach + 1, b.Floors - 1);
                foreach (var d4 in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
                {
                    var oc = b.MainDoor + d4;
                    if (!_grid.In(oc.X, oc.Y)) { GD.Print($"[plan] voisin {oc} hors carte"); continue; }
                    int oi = _grid.Idx(oc.X, oc.Y, 0);
                    GD.Print($"[plan] voisin {oc} bât={_grid.BuildingId[oi]} solide={_grid.SoldierNavSolid(oc.X, oc.Y, 0)} prop={_grid.PropBlock[oi]} sol={_grid.GroundFam[oi]} struct={_grid.Structs[oi]?.Kind} ; porte solide={_grid.SoldierNavSolid(b.MainDoor.X, b.MainDoor.Y, 0)}");
                }
                int bx0 = Math.Max(0, b.Cells.Min(c => c.X) - 3), bx1 = Math.Min(_grid.W - 1, b.Cells.Max(c => c.X) + 3), by0 = Math.Max(0, b.Cells.Min(c => c.Y) - 3), by1 = Math.Min(_grid.H - 1, b.Cells.Max(c => c.Y) + 3);
                foreach (int pl in new[] { Math.Max(0, reach), dl }.Distinct())
                for (int y = by0; y <= by1; y++)
                {
                    int dlv = pl;
                    var sb = new System.Text.StringBuilder("[plan] ");
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int gi = _grid.Idx(x, y, dlv);
                        var st = _grid.Structs[gi];
                        char ch = _grid.BuildingId[gi] != b.Id ? (dlv != 0 ? ' ' : _grid.BuildingId[gi] >= 0 ? 'B' : _grid.SoldierNavSolid(x, y, 0) ? 'x' : plan.IsRoad(x, y) ? '=' : ',') : _grid.Flight[gi] != 0 ? (char)('0' + _grid.Flight[gi]) : st != null ? (st.Kind == StructKind.Door ? 'D' : st.Kind == StructKind.Window ? 'W' : '#') : _grid.PropBlock[gi] != 0 ? 'p' : '.';
                        sb.Append(ch);
                    }
                    GD.Print(sb.ToString() + $"  (étage {dlv})");
                }
            }
            // Sous-sols : le parking est-il joignable depuis la rue (par la rampe ou par la cage) ?
            int nb = 0, okb = 0, ramps = 0;
            foreach (var b in plan.Buildings.Where(b => b.Basement))
            {
                nb++; if (b.Ramp.X >= 0) ramps++;
                var park = b.Rooms.Where(r => r.Level == GameConst.Basement).OrderByDescending(r => r.Cells.Count).First();
                var goal = park.Cells.First(c => !_grid.SoldierNavSolid(c.X, c.Y, GameConst.Basement));
                bool ok = pathfinder.FindPath(new Vector3I(from.X, from.Y, 0), new Vector3I(goal.X, goal.Y, GameConst.Basement), path, 400000);
                bool viaRamp = ok && b.Ramp.X >= 0 && path.Any(p => p.Z == 0 && p.X == b.Ramp.X && p.Y == b.Ramp.Y);
                if (ok) okb++;
                if (!ok)
                {
                    int qx0 = b.Cells.Min(c => c.X) - 1, qx1 = b.Cells.Max(c => c.X) + 1, qy0 = b.Cells.Min(c => c.Y) - 1, qy1 = b.Cells.Max(c => c.Y) + 1;
                    foreach (int pl in new[] { 0, GameConst.Basement })
                        for (int y = qy0; y <= qy1; y++)
                        {
                            var sb = new System.Text.StringBuilder("[plan] ");
                            for (int x = qx0; x <= qx1; x++)
                            {
                                int gi = _grid.Idx(x, y, pl);
                                var st = _grid.Structs[gi];
                                sb.Append(_grid.BuildingId[gi] != b.Id ? ' ' : _grid.Flight[gi] != 0 ? (char)('0' + _grid.Flight[gi]) : st != null ? (st.Kind == StructKind.Door ? 'D' : st.Kind == StructKind.Window ? 'W' : '#') : _grid.PropBlock[gi] != 0 ? 'p' : _grid.BaseLink[y * _grid.W + x] != 0 ? 'L' : '.');
                            }
                            GD.Print(sb.ToString() + $"  (niveau {pl}, objectif {goal})");
                        }
                }
                GD.Print($"[Ketchup] sous-sol {b.Name} #{b.Id} : {(ok ? "OK" : "ÉCHEC")}, {path.Count} pas, rampe {(b.Ramp.X < 0 ? "absente" : (viaRamp ? "empruntée " : "présente ") + b.RampDir)}");
            }
            GD.Print($"[Ketchup] sous-sols : {okb}/{nb} joignables, {ramps} rampes");
            GD.Print("[Ketchup] montée : fin du test");
            GetTree().CallDeferred(SceneTree.MethodName.Quit, 0);
        }
        if (_args.ContainsKey("test-lift"))
        {
            // Test : la cabine d'ascenseur fait-elle monter et descendre (touches E / A) ? Et un trajet calculé la prend-il ?
            Vector2I cab = new(-1, -1); BuildingInfo cb = null;
            foreach (var b in plan.Buildings)
            {
                foreach (var c in b.Cells)
                    if (c.X + 1 < plan.W && c.Y + 1 < plan.H && _grid.StairUp[_grid.Idx(c.X, c.Y, 0)] != 0 && _grid.StairUp[_grid.Idx(c.X + 1, c.Y, 0)] != 0
                        && _grid.StairUp[_grid.Idx(c.X, c.Y + 1, 0)] != 0 && _grid.StairUp[_grid.Idx(c.X + 1, c.Y + 1, 0)] != 0 && _grid.Flight[_grid.Idx(c.X, c.Y, 0)] == 0)
                    { cab = c; cb = b; break; }
                if (cb != null && cb.Basement) break;
            }
            if (cb == null) GD.Print("[Ketchup] ascenseur : aucune cabine dans cette ville");
            else
            {
                var s = _soldiers.First(q => !q.IsPlayer);
                s.FollowPlayer = false;
                s.GlobalPosition = GameConst.CellCenter(cab);
                GD.Print($"[Ketchup] ascenseur de {cb.Name} #{cb.Id} en {cab} (sous-sol : {cb.Basement}, {cb.Floors} étages), aide « {s.StairHint()} »");
                _liftS = s; _liftB = cb;
                var path = new List<Vector3I>();
                var from = GameConst.ToCell(_soldiers[0].GlobalPosition);
                var room = cb.Rooms.First(r => r.Level == 12 && r.ModuleName != "Cage d'escalier" && r.ModuleName != "Ascenseur");
                var goal = room.Cells.First(c => !_grid.SoldierNavSolid(c.X, c.Y, 12));
                bool found = pathfinder.FindPath(new Vector3I(from.X, from.Y, 0), new Vector3I(goal.X, goal.Y, 12), path, 400000);
                int inCab = path.Count(p => p.X >= cab.X && p.X <= cab.X + 1 && p.Y >= cab.Y && p.Y <= cab.Y + 1);
                // Horde : depuis les parkings, le champ de flux mène-t-il jusqu'à l'escouade restée dans la rue ?
                int parks = 0, linked = 0;
                foreach (var pb in plan.Buildings.Where(q => q.Basement))
                {
                    var park = pb.Rooms.Where(r => r.Level == GameConst.Basement).OrderByDescending(r => r.Cells.Count).First();
                    var pc = park.Cells.First(c => !_grid.ZombieSolid(c.X, c.Y, GameConst.Basement));
                    parks++;
                    if (_horde.Flow.Dist[_grid.Idx(pc.X, pc.Y, GameConst.Basement)] != FlowField.Unreachable) linked++;
                }
                GD.Print($"[Ketchup] horde : {linked}/{parks} parkings reliés à la rue par le champ de flux");
                GD.Print($"[Ketchup] ascenseur : trajet rue > étage 12 {(found ? "trouvé" : "INTROUVABLE")}, {path.Count} pas dont {inCab} dans la cabine");
            }
            if (cb == null) GetTree().CallDeferred(SceneTree.MethodName.Quit, 0);
        }
        if (_args.ContainsKey("tp-lift"))
        {
            // Test visuel : l'escouade est déposée dans la première cabine d'ascenseur ; --lift-go=n appuie n fois sur E
            // (négatif : sur A) une seconde plus tard.
            var b = plan.Buildings.Where(q => q.Cabin.X >= 0).OrderByDescending(q => q.Basement).Skip(_args.TryGetValue("cam-nth", out var nth5) && int.TryParse(nth5, out var ni5) ? ni5 : 0).FirstOrDefault();
            if (b != null)
            {
                bool solo = _args.ContainsKey("lift-solo"); // le joueur seul en cabine, les autres sur le palier
                for (int k = 0; k < _soldiers.Count; k++)
                    _soldiers[k].GlobalPosition = solo ? (k == 0 ? new Vector2(b.Cabin.X * 16 + 9, b.Cabin.Y * 16 + 20) : new Vector2(b.Cabin.X * 16 - 40 + k * 14, b.Cabin.Y * 16 + 70))
                        : new Vector2(b.Cabin.X * 16 + 9 + (k % 2) * 14, b.Cabin.Y * 16 + 10 + (k / 2 % 2) * 12);
                if (_args.TryGetValue("lift-go", out var lg) && int.TryParse(lg, out var lgi)) _liftGo = lgi;
                GD.Print($"[Ketchup] escouade dans la cabine de {b.Name} #{b.Id} en {b.Cabin} ({b.Floors} étages)");
            }
        }
        if (_args.ContainsKey("test-ramp"))
        {
            // Test : un équipier descend-il la rampe à pied, de la rue jusqu'au parking ?
            var b = plan.Buildings.Where(q => q.Ramp.X >= 0).Skip(_args.TryGetValue("cam-nth", out var nth4) && int.TryParse(nth4, out var ni4) ? ni4 : 0).FirstOrDefault();
            if (b != null)
            {
                var rd = b.RampDir;
                int len = 0;
                while (_grid.Flight[_grid.Idx(b.Ramp.X - rd.X * (len + 1), b.Ramp.Y - rd.Y * (len + 1), 0)] != 0) len++;
                var s = _soldiers.First(q => !q.IsPlayer);
                s.FollowPlayer = false;
                s.GlobalPosition = GameConst.CellCenter(b.Ramp + rd * 2);
                var goal = b.Ramp - rd * (len + 2);
                s.MoveTo(goal, GameConst.Basement);
                _walk = s; _walkGoal = new Vector3I(goal.X, goal.Y, GameConst.Basement);
                GD.Print($"[Ketchup] rampe : {b.Name} #{b.Id}, {len} cellules, vers la rue {rd}, objectif {_walkGoal}, en route = {s.IsMoving}");
            }
        }
        if (_args.ContainsKey("test-walk"))
        {
            // Test : un équipier gravit-il réellement l'escalier (à pied, volée par volée) jusqu'au 3e étage du bâtiment le plus proche ?
            var s = _soldiers.First(q => !q.IsPlayer);
            var b = plan.Buildings.Where(q => q.Floors > 3 && q.Stairs.X >= 0).OrderBy(q => ((Vector2)(q.MainDoor * 16) - s.GlobalPosition).Length()).First();
            var room = b.Rooms.First(r => r.Level == 3 && r.ModuleName != "Cage d'escalier");
            var goal = room.Cells.First(c => !_grid.SoldierNavSolid(c.X, c.Y, 3));
            s.FollowPlayer = false;
            s.MoveTo(goal, 3);
            _walk = s; _walkGoal = new Vector3I(goal.X, goal.Y, 3);
            GD.Print($"[Ketchup] marche : {b.Name} #{b.Id}, objectif {_walkGoal}, en route = {s.IsMoving}");
        }
        if (_args.ContainsKey("no-hud")) _hud.Visible = false;
        if (_args.TryGetValue("zoom", out var z) && float.TryParse(z, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var zf))
            _cam.SetZoom(zf);
        if (_args.TryGetValue("view-level", out var vl) && int.TryParse(vl, out var vli)) _viewOffset = vli;
        if (_args.TryGetValue("screenshot", out var sp)) _shotPath = sp;
        if (_args.TryGetValue("shot-delay", out var sd) && float.TryParse(sd, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sdf)) _shotDelay = sdf;

        UpdateViewLevel();
    }

    public override void _Process(double delta)
    {
        if (_grid == null) return;
        float dt = (float)delta;
        _time += dt;
        if (_walk != null)
        {
            if (_walk.Level != _walkLast || _walk.StairLift != 0 && (int)(_time * 4) != (int)((_time - dt) * 4))
                GD.Print($"[Ketchup] marche t={_time:0.0}s étage {_walk.Level} pos {_walk.GlobalPosition} hauteur {_walk.StairLift:0.0}");
            _walkLast = _walk.Level;
            var wc = GameConst.ToCell(_walk.GlobalPosition);
            bool done = _walk.Level == _walkGoal.Z && wc.X == _walkGoal.X && wc.Y == _walkGoal.Y;
            if (done || _time > 90f || !_walk.Alive)
            {
                GD.Print($"[Ketchup] marche : {(done ? "ARRIVÉ" : "ÉCHEC")} à t={_time:0.0}s, étage {_walk.Level}, cellule {wc}, vivant={_walk.Alive}");
                GetTree().Quit();
                _walk = null;
            }
        }
        if (_liftGo != 0 && _time > 1f)
        {
            for (int k = 0; k < Math.Abs(_liftGo); k++) _squad.Player?.UseStairs(_liftGo > 0);
            _liftGo = 0;
        }
        if (_liftS != null) LiftTest(dt);
        UpdateViewLevel();
        StreamLevels();
        UpdateDoors(dt);
        UpdateWallFade(dt);
        UpdateElevation(dt);
        UpdateShells(dt);
        UpdateLevelCollision();
        UpdateVision(dt);

        if (_shotPath != null && _time >= _shotDelay)
        {
            Screenshot(_shotPath);
            _shotPath = null;
            GetTree().Quit();
        }
    }

    private VisionMask _vision;
    private readonly List<Vector3I> _eyes = new();

    /// <summary>On ne voit, dans les immeubles, que ce que l'escouade a sous les yeux (voir <see cref="VisionMask"/>).</summary>
    private void UpdateVision(float dt)
    {
        _vision ??= new VisionMask(_grid, _levels);
        _eyes.Clear();
        foreach (var s in _soldiers)
        {
            if (!s.Alive) continue;
            var c = GameConst.ToCell(s.GlobalPosition);
            // Dans une cabine en marche, portes closes : on ne voit rien de l'étage (la cabine se dessine par-dessus le masque).
            _eyes.Add(s.Ride != null ? new Vector3I(-1, -1, s.Level) : new Vector3I(c.X, c.Y, s.Level));
        }
        _vision.Update(dt, _squad.ViewLevel, _eyes, id => _shellAlpha == null || id >= _shellAlpha.Length || _shellAlpha[id] < 0.5f, !_args.ContainsKey("no-fog"));
    }

    /// <summary>Scénario --test-lift : trois appuis sur E, on attend l'arrivée au 3e ; puis quatre sur A, jusqu'en bas.
    /// Le trajet doit être progressif (hauteur continue, étages franchis un à un), jamais instantané.</summary>
    private void LiftTest(float dt)
    {
        var s = _liftS;
        var car = LiftCar.Of(_liftB);
        if (_liftStep is 1 or 3 && car != null && car.Moving) _liftWorst = Mathf.Max(_liftWorst, dt);
        if (s.Level != _liftLast)
        {
            if (_liftLast >= 0 && Math.Abs(GameConst.Elev(s.Level) - GameConst.Elev(_liftLast)) > GameConst.GroundWall + 2) _liftStep = 99; // un saut
            GD.Print($"[Ketchup] ascenseur t={_time - _liftT0:0.00}s : {GameConst.LevelName(s.Level)}, hauteur {s.StairLift:0.0}, vitesse {car?.Speed ?? 0:0}");
            _liftLast = s.Level;
        }
        int low = _liftB.Basement ? GameConst.Basement : 0;
        switch (_liftStep)
        {
            case 0:
                if (_time < 0.6f) break;
                _liftT0 = _time;
                bool ok = true;
                for (int k = 0; k < 3; k++) ok &= s.UseStairs(true);
                GD.Print($"[Ketchup] ascenseur : 3 appuis sur E {(ok ? "acceptés" : "REFUSÉS")}, étage toujours {s.Level} (pas de téléportation : {s.Level == 0}), aide « {s.StairHint()} »");
                _liftStep = ok && s.Level == 0 ? 1 : 99;
                break;
            case 1:
                if (car == null || car.Busy || s.Level != 3) break;
                GD.Print($"[Ketchup] ascenseur : arrivé à l'étage 3 en {_time - _liftT0:0.0}s, portes rouvertes, passager libre = {s.Ride == null}");
                _liftT0 = _time;
                for (int k = 0; k < 4; k++) s.UseStairs(false);
                _liftStep = 3;
                break;
            case 3:
                if (car == null || car.Busy || s.Level != low) break;
                GD.Print($"[Ketchup] ascenseur : redescendu ({GameConst.LevelName(s.Level)}) en {_time - _liftT0:0.0}s — RÉUSSI, pire image en route {_liftWorst * 1000:0} ms");
                _liftS = null; GetTree().Quit();
                return;
        }
        if (_liftStep == 99 || _time > 60f)
        {
            GD.Print($"[Ketchup] ascenseur : ÉCHEC (étape {_liftStep}, {GameConst.LevelName(s.Level)}, t={_time:0.0}s)");
            _liftS = null; GetTree().Quit();
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey k || !k.Pressed || k.Echo) return;
        switch (k.Keycode)
        {
            case Key.F5:
                _nextSeed = (_nextSeed ?? 0) + 1;
                GetTree().ReloadCurrentScene();
                break;
            case Key.F2:
                Screenshot($"user://capture_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                break;
            case Key.Pageup:
                _viewOffset++;
                break;
            case Key.Pagedown:
                _viewOffset--;
                break;
        }
    }

    // ------------------------------------------------------------ étages

    /// <summary>L'étage affiché suit le soldat actif ; PgUp/PgDn le décale. Les étages supérieurs sont masqués
    /// (comme un toit retiré), les inférieurs restent visibles par les trous du plancher (rues, cours, cages d'escalier).</summary>
    private void UpdateViewLevel()
    {
        var leader = _squad.Leader;
        int baseLevel = leader?.Level ?? 0;
        if (baseLevel != _lastLeaderLevel) { _viewOffset = _lastLeaderLevel < 0 ? _viewOffset : 0; _lastLeaderLevel = baseLevel; }
        // Le sous-sol (rangé en fin de grille) se regarde seul : au-dessus, il n'y a que de la terre et des dalles.
        const int B = GameConst.Basement;
        int view;
        if (baseLevel == B) { view = B; _viewOffset = 0; }
        else { view = Mathf.Clamp(baseLevel + _viewOffset, 0, B - 1); _viewOffset = view - baseLevel; }
        if (view == _squad.ViewLevel && _levels[view].Root.Visible && (view == B ? !_levels[0].Root.Visible : view + 1 >= B || !_levels[view + 1].Root.Visible)) return;
        _squad.ViewLevel = view;
        _horde.ViewLevel = view;
        GetNode<CanvasLayer>("Rain").Visible = view != B;
        // Sous l'étage regardé, seuls comptent la rue et les toits des tours plus basses : le reste est caché par les planchers.
        // On n'affiche donc jamais plus de LightSpan étages à la fois, ce qui permet de leur partager les calques de lumière.
        int low = Math.Max(_lowestTop, view - GameConst.LightSpan + 1);
        _horde.LevelVisible ??= new bool[_levels.Length];
        for (int l = 0; l < _levels.Length; l++)
            _levels[l].Root.Visible = _horde.LevelVisible[l] = l == view || (view != B && l != B && (l == 0 || (l < view && l >= low)));
        foreach (var (light, level) in _coveredLights) light.Visible = level >= view;
    }

    private int _lowestTop;

    /// <summary>La collision d'un étage n'est active que si un soldat s'y trouve (les calques physiques sont partagés).</summary>
    private void UpdateLevelCollision()
    {
        for (int l = 0; l < _levels.Length; l++)
        {
            bool need = false;
            foreach (var s in _soldiers) if (s.Alive && s.Level == l) { need = true; break; }
            if (_levels[l].Collision.CollisionEnabled != need) _levels[l].Collision.CollisionEnabled = need;
        }
    }

    /// <summary>Lampes entièrement recouvertes par le plancher de l'étage supérieur (intérieur d'un immeuble à étages).</summary>
    private readonly List<(Light2D light, int level)> _coveredLights = new();

    /// <summary>
    /// Une lampe n'éclaire que son étage. Dès que la vue passe au-dessus, celles dont tout le rayon est sous un plancher
    /// ne se voient plus : on les éteint, sinon une tour empilerait à l'écran les lampes (et leurs ombres) de tous ses étages.
    /// </summary>
    private void RegisterLight(PointLight2D light, int l)
    {
        if (l >= GameConst.Basement - 1) return;
        float radius = light.TextureScale * 128f;
        var c = GameConst.ToCell(light.Position);
        int r = Mathf.CeilToInt(radius / GameConst.Tile);
        for (int y = c.Y - r; y <= c.Y + r; y++)
            for (int x = c.X - r; x <= c.X + r; x++)
            {
                if (!_grid.In(x, y)) continue;
                if (_grid.Floor[_grid.Idx(x, y, l)] && !_grid.Floor[_grid.Idx(x, y, l + 1)]) return; // visible d'en haut
            }
        _coveredLights.Add((light, l));
        light.Visible = l >= _squad.ViewLevel;
    }

    // ------------------------------------------------------------ chargement des étages à la demande

    private LevelStreamer _stream;

    /// <summary>
    /// Charge l'étage où se trouve chaque soldat, puis ceux des bâtiments à l'écran pour l'étage regardé
    /// (ou leur dernier étage, vu d'au-dessus). Au plus deux bâtiments par image pour la vue : pas d'à-coup.
    /// </summary>
    private void StreamLevels()
    {
        foreach (var s in _soldiers)
        {
            if (!s.Alive || s.Level == 0) continue;
            var c = GameConst.ToCell(s.GlobalPosition);
            int b = _stream.BuildingAt(c.X, c.Y);
            _stream.Ensure(b, s.Level);
        }
        // Ascenseur : dès la fermeture des portes, on charge les étages du trajet, un par image, pour qu'ils défilent sans à-coup.
        foreach (var car in LiftCar.Active)
        {
            if (!car.Busy || car.Level == car.Target) continue;
            bool up = GameConst.Elev(car.Target) > GameConst.Elev(car.Level);
            bool loaded = false;
            for (int l = car.Level, n = 0; l != car.Target && l >= 0 && n < 12 && !loaded; n++)
            {
                l = up ? GameConst.Above(l) : GameConst.Below(l);
                if (l > 0) loaded = _stream.Ensure(car.Building.Id, l);
            }
            if (loaded) return;
        }
        int view = _squad.ViewLevel;
        if (view == 0 || view == GameConst.Basement) return; // le sous-sol se charge quand un soldat y descend
        var rect = GetViewport().GetCanvasTransform().AffineInverse() * GetViewportRect();
        rect = rect.Grow(48);
        int budget = _time < 0.5f ? 1000 : 2;
        foreach (var b in _grid_buildings)
        {
            var box = _stream.Bounds(b.Id);
            if (!rect.Intersects(new Rect2(box.Position.X * 16, box.Position.Y * 16, box.Size.X * 16, box.Size.Y * 16))) continue;
            if (_stream.Ensure(b.Id, Math.Min(view, b.Floors - 1)) && --budget <= 0) return;
        }
    }

    private List<BuildingInfo> _grid_buildings = new();

    // ------------------------------------------------------------ enveloppes des bâtiments (toits, façades)

    private List<BuildingShell> _shells = new();
    private readonly HashSet<int> _shellInside = new(), _shellBehind = new();

    private float[] _shellAlpha;
    private readonly Vector4[] _holes = new Vector4[8];
    private float _viewElev = float.NaN;

    /// <summary>
    /// Chaque étage est dessiné à son altitude : l'étage regardé reste à hauteur d'écran, ceux du dessous descendent d'autant.
    /// Monter un escalier fait donc réellement monter : la rue s'enfonce, les façades voisines plongent vers elle.
    /// Le glissement est animé pour qu'on sente la montée au lieu d'un changement de décor.
    /// </summary>
    private void UpdateElevation(float dt)
    {
        float target = GameConst.Elev(_squad.ViewLevel);
        // Dans un escalier, la vue suit la hauteur réelle du chef d'escouade : la montée est continue, marche après marche.
        var lead = _squad.Leader;
        if (lead != null && lead.Level == _squad.ViewLevel) target += lead.StairLift;
        _viewElev = float.IsNaN(_viewElev) || _time < 0.5f ? target : Mathf.MoveToward(_viewElev, target, dt * Mathf.Max(90f, Mathf.Abs(target - _viewElev) * 6f));
        _horde.LevelOffset ??= new float[_levels.Length];
        for (int l = 0; l < _levels.Length; l++)
        {
            float off = Mathf.Round(_viewElev - GameConst.Elev(l)) * GameConst.Up; // hauteur d'écran, donc compensée de l'inclinaison
            _horde.LevelOffset[l] = off;
            if (_levels[l].Root.Position.Y != off) _levels[l].Root.Position = new Vector2(0, off);
        }
    }

    /// <summary>
    /// Façades et toits. Vue de la rue, la façade d'un bâtiment s'efface quand un soldat y entre (vue en coupe) et devient
    /// translucide quand un soldat passe derrière. Vue d'un étage, les façades restent pleines : elles descendent vers la rue.
    /// </summary>
    private void UpdateShells(float dt)
    {
        _shellInside.Clear(); _shellBehind.Clear();
        int view = _squad.ViewLevel;
        _shellAlpha ??= Enumerable.Repeat(1f, _shells.Count).ToArray();
        foreach (var s in _soldiers)
        {
            if (!s.Alive) continue;
            var c = GameConst.ToCell(s.GlobalPosition);
            if (!_grid.In(c.X, c.Y)) continue;
            int here = _grid.BuildingId[_grid.Idx(c.X, c.Y, 0)];
            if (here >= 0 && s.Level == 0) _shellInside.Add(here);
            if (s.Level != 0 || view != 0) continue;
            // Comme dans Project Zomboid : tout immeuble dont la façade passe devant un soldat (ou devant ses abords
            // immédiats, plus larges pour le chef d'escouade) est retiré d'un bloc. Les autres restent pleins.
            int span = s.IsPlayer ? 9 : 3;
            for (int dy = 1; dy <= 92; dy++)
                for (int dx = -span; dx <= span; dx += 3)
                {
                    if (!_grid.In(c.X + dx, c.Y + dy)) continue;
                    int id = _grid.BuildingId[_grid.Idx(c.X + dx, c.Y + dy, 0)];
                    if (id < 0 || id == here || _shellBehind.Contains(id)) continue;
                    if ((c.Y + dy) * 16 + 10 - _shells[id].StreetH < s.GlobalPosition.Y + 4) _shellBehind.Add(id);
                }
        }
        BuildingShell.SetHoles(_holes, 0, 1.7778f);
        bool off = _args.ContainsKey("no-shells");
        foreach (var sh in _shells)
        {
            float target = off ? 0f : view > 0 ? 1f : _shellInside.Contains(sh.Id) || _shellBehind.Contains(sh.Id) ? 0f : 1f;
            float a = _time < 0.5f ? target : Mathf.MoveToward(_shellAlpha[sh.Id], target, dt * 7f);
            _shellAlpha[sh.Id] = a;
            sh.Update(view == GameConst.Basement ? 0 : view, view == GameConst.Basement ? 0f : a);
        }
    }

    // ------------------------------------------------------------ murs en transparence

    private HashSet<DestructibleStructure> _cut = new(), _cutPrev = new();

    /// <summary>
    /// Murs en coupe, comme dans Project Zomboid : les murs debout situés devant un soldat (ceux dont la face lui
    /// passerait dessus ou masquerait le sol autour de lui) sont rabattus en muret. On voit la pièce, on garde le tracé.
    /// </summary>
    private void UpdateWallFade(float dt)
    {
        (_cut, _cutPrev) = (_cutPrev, _cut);
        _cut.Clear();
        foreach (var s in _soldiers)
        {
            if (!s.Alive) continue;
            var c = GameConst.ToCell(s.GlobalPosition);
            int rows = Mathf.CeilToInt(((GameConst.WallH(s.Level) + 2) * GameConst.Up + 10) / 16f);
            int span = s.IsPlayer ? 6 : 2;
            for (int dy = 0; dy <= rows; dy++)
                for (int dx = -span; dx <= span; dx++)
                {
                    var st = _grid.StructAt(c.X + dx, c.Y + dy, s.Level);
                    if (st == null || !(st.IsDiag || (st.ShapeMask >= 0 && StructureArt.StandsUp(st.ShapeMask)))) continue;
                    if (dy == 0 && s.GlobalPosition.Y > (c.Y + 1) * 16 - 6) continue; // le soldat est devant ce mur
                    _cut.Add(st);
                }
        }
        // Rampe est-ouest : les cloisons situées juste devant elle (au sud) la cacheraient. Dès que l'immeuble est vu en
        // coupe (un soldat dedans ou derrière), on les rabat aussi : la trémie se lit d'un bout à l'autre.
        if (_squad.ViewLevel == 0 && _shellAlpha != null)
            foreach (var b in _grid_buildings)
            {
                if (b.Ramp.X < 0 || b.RampDir.Y != 0 || _shellAlpha[b.Id] > 0.5f) continue;
                int xa = b.Ramp.X - b.RampDir.X, xb = b.Ramp.X - b.RampDir.X * b.RampLen;
                int y0 = b.Ramp.Y + b.RampWidth, rows = Mathf.CeilToInt((GameConst.GroundWall + 2) * GameConst.Up / 16f);
                for (int y = y0; y <= y0 + rows; y++)
                    for (int x = Math.Min(xa, xb) - 1; x <= Math.Max(xa, xb) + 1; x++)
                    {
                        var st = _grid.StructAt(x, y, 0);
                        if (st != null && (st.IsDiag || (st.ShapeMask >= 0 && StructureArt.StandsUp(st.ShapeMask)))) _cut.Add(st);
                    }
            }
        foreach (var st in _cut) if (IsInstanceValid(st)) st.SetCut(true);
        foreach (var st in _cutPrev) if (!_cut.Contains(st) && IsInstanceValid(st)) st.SetCut(false);
    }

    // ------------------------------------------------------------ portes automatiques

    private void UpdateDoors(float dt)
    {
        _doorT -= dt;
        if (_doorT > 0) return;
        _doorT = 0.1f;
        foreach (var d in _grid.Doors)
        {
            if (d.State == StructState.Destroyed || d.Boarded || !IsInstanceValid(d)) continue;
            if (d.Variant == StructVariant.Elevator && LiftCar.HoldsDoor(d.Cell)) { d.SetOpen(false); continue; } // cabine en route
            var c = GameConst.CellCenter(d.Cell);
            float best = float.MaxValue;
            foreach (var s in _soldiers)
                if (s.Alive && s.Level == d.Level) best = Mathf.Min(best, s.GlobalPosition.DistanceTo(c));
            if (!d.IsOpen)
            {
                if (best < 22f) { d.SetOpen(true); _doorClose.Remove(d); }
            }
            else if (best > 30f)
            {
                _doorClose.TryGetValue(d, out var t);
                t += 0.1f;
                if (t > 0.8f && !_horde.AnyZombieInCell(d.Cell, d.Level)) { d.SetOpen(false); _doorClose.Remove(d); }
                else _doorClose[d] = t;
            }
            else _doorClose.Remove(d);
        }
    }

    // ------------------------------------------------------------ outils

    private void Screenshot(string path)
    {
        var img = GetViewport().GetTexture()?.GetImage();
        if (img == null) { GD.Print("[Ketchup] capture impossible (pas d'affichage)"); return; } // mode sans fenêtre
        string abs = ProjectSettings.GlobalizePath(path);
        var err = img.SavePng(abs);
        GD.Print($"[Ketchup] capture {abs} : {err}");
    }

    private static Dictionary<string, string> ParseArgs()
    {
        var d = new Dictionary<string, string>();
        foreach (var a in OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()))
        {
            if (!a.StartsWith("--")) continue;
            var t = a[2..];
            int eq = t.IndexOf('=');
            if (eq < 0) d[t] = "";
            else d[t[..eq]] = t[(eq + 1)..];
        }
        return d;
    }

    /// <summary>Exporte chaque atlas procédural en PNG agrandi ×4 (filtrage au plus proche) dans res://atlas_dump/.</summary>
    private static void DumpAtlases()
    {
        string dir = ProjectSettings.GlobalizePath("res://atlas_dump");
        DirAccess.MakeDirRecursiveAbsolute(dir);
        var list = new List<(string name, Image img)>
        {
            ("01_sol_tileset", GroundTiles.AtlasImage),
            ("02_structures_mobilier_vehicules", SpriteAtlas.Texture.GetImage()),
            ("03_soldats", CharacterArt.SoldierAtlas.GetImage()),
            ("04_zombies", CharacterArt.ZombieAtlas.GetImage()),
            ("05_decals_sang_cadavres", CharacterArt.DecalAtlas.GetImage()),
            ("06_lampe_torche", CharacterArt.FlashlightTex.GetImage()),
            ("07_halo_radial", CharacterArt.RadialTex.GetImage()),
            ("08_icone_balle", CharacterArt.BulletIcon.GetImage()),
            ("09_icone_planche", CharacterArt.PlankIcon.GetImage()),
        };
        for (int i = 0; i < CharacterArt.Portraits.Length; i++) list.Add(($"10_portrait_{i + 1}", CharacterArt.Portraits[i].GetImage()));
        foreach (var (name, src) in list)
        {
            if (src == null) continue;
            var img = (Image)src.Duplicate();
            if (img.IsCompressed()) img.Decompress();
            int scale = img.GetWidth() >= 256 && name.StartsWith("0") && (name.Contains("torche") || name.Contains("halo")) ? 1 : 4;
            img.Resize(img.GetWidth() * scale, img.GetHeight() * scale, Image.Interpolation.Nearest);
            var err = img.SavePng($"{dir}/{name}.png");
            GD.Print($"[Ketchup] dump {name} {src.GetWidth()}x{src.GetHeight()} → {err}");
        }
    }
}
