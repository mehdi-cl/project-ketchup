using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

public enum Placement { NorthWall, Wall, Center, Grid, Corner, Scatter, CounterRow }

public sealed class PropRule
{
    public string Prop;
    public Placement Where;
    public int Min, Max;
    public string Companion;   // prop placé juste au sud (ex. chaise devant un bureau)

    /// <summary>Meubles d'accompagnement, placés par rapport au coin haut-gauche du meuble principal : un ensemble cohérent.</summary>
    public readonly List<(string prop, int dx, int dy)> Extra = new();

    public PropRule(string prop, Placement where, int min, int max, string companion = null)
    { Prop = prop; Where = where; Min = min; Max = max; Companion = companion; }

    public PropRule Plus(string prop, int dx, int dy) { Extra.Add((prop, dx, dy)); return this; }
}

/// <summary>
/// Module de pièce pré-créé : sol, règles de placement du mobilier, éclairage fixe et contraintes
/// (taille, entrée, couloir, unicité par bâtiment). Exposé comme <see cref="Resource"/> Godot pour pouvoir
/// en créer/ajuster dans l'inspecteur ; la bibliothèque par défaut est définie en code dans <see cref="RoomModuleLibrary"/>.
/// </summary>
[GlobalClass]
public partial class RoomModule : Resource
{
    [Export] public string ModuleName = "";
    [Export] public BuildingType Building;
    [Export] public GF Floor = GF.Linoleum;
    [Export] public int MinArea = 4;
    [Export] public int MaxArea = 9999;
    [Export] public bool ForEntrance;
    [Export] public bool ForCorridor;
    [Export] public bool Unique;
    [Export] public float Weight = 1f;
    [Export] public float ColdLightChance;
    [Export] public bool FlickerLight;
    [Export] public string Special = "";

    public PropRule[] Rules = Array.Empty<PropRule>();

    public RoomModule() { }

    public RoomModule(string name, BuildingType b, GF floor, params PropRule[] rules)
    {
        ModuleName = name; Building = b; Floor = floor; Rules = rules;
    }

    public RoomModule With(Action<RoomModule> cfg) { cfg(this); return this; }
}

/// <summary>Bibliothèque des modules par type de bâtiment.</summary>
public static class RoomModuleLibrary
{
    private static List<RoomModule> _all;

    public static IReadOnlyList<RoomModule> All => _all ??= Build();

    private static PropRule R(string p, Placement w, int min, int max, string comp = null) => new(p, w, min, max, comp);

    /// <summary>Table (2x2) entourée de ses chaises.</summary>
    private static PropRule Dining(Placement w, int min, int max) =>
        R("table", w, min, max).Plus("chair", 0, 2).Plus("chair", 1, 2).Plus("chair", -1, 0).Plus("chair", 2, 1).Plus("chair", 0, -1);

    /// <summary>Coin salon : canapé adossé, table basse devant, fauteuil et lampadaire de part et d'autre.</summary>
    private static PropRule Lounge(Placement w, int min, int max) =>
        R("sofa", w, min, max).Plus("coffee_table", 0, 1).Plus("armchair", -1, 1).Plus("floor_lamp", 2, 0);

    private static List<RoomModule> Build()
    {
        const BuildingType H = BuildingType.Hospital, P = BuildingType.Police, O = BuildingType.Office,
            S = BuildingType.Shop, A = BuildingType.Apartment, W = BuildingType.Warehouse;
        var l = new List<RoomModule>
        {
            // ---------------- Hôpital
            new RoomModule("Hall d'accueil", H, GF.HospitalTile, R("reception", Placement.CounterRow, 1, 1).Plus("chair", 1, -1), R("bench", Placement.Wall, 2, 4), R("palm", Placement.Corner, 2, 3), R("vending", Placement.NorthWall, 0, 1), R("water_cooler", Placement.Wall, 0, 1))
                .With(m => { m.ForEntrance = true; m.ColdLightChance = 0.9f; }),
            new RoomModule("Couloir carrelé", H, GF.HospitalTile, R("bench", Placement.Wall, 0, 2), R("stretcher", Placement.Wall, 0, 1), R("iv_stand", Placement.Wall, 0, 1))
                .With(m => { m.ForCorridor = true; m.ColdLightChance = 0.7f; m.FlickerLight = true; }),
            new RoomModule("Chambre", H, GF.HospitalTile, R("hospital_bed", Placement.NorthWall, 2, 4).Plus("nightstand", 1, 0).Plus("iv_stand", -1, 0), R("curtain", Placement.NorthWall, 0, 2), R("med_cabinet", Placement.Wall, 0, 1), R("armchair", Placement.Corner, 0, 1))
                .With(m => { m.MinArea = 8; m.Weight = 3f; m.ColdLightChance = 0.5f; }),
            new RoomModule("Salle d'attente", H, GF.Linoleum, R("bench", Placement.Grid, 2, 5), R("coffee_table", Placement.Center, 1, 1), R("vending", Placement.NorthWall, 1, 1), R("plant", Placement.Corner, 1, 2), R("water_cooler", Placement.Wall, 0, 1))
                .With(m => { m.MinArea = 12; m.Weight = 1.5f; m.ColdLightChance = 0.7f; m.FlickerLight = true; }),
            new RoomModule("Salle d'opération", H, GF.Bath, R("op_table", Placement.Center, 1, 1), R("med_cabinet", Placement.NorthWall, 1, 3), R("iv_stand", Placement.Wall, 1, 2), R("medkit", Placement.Scatter, 0, 1))
                .With(m => { m.MinArea = 12; m.Unique = true; m.ColdLightChance = 1f; m.Weight = 4f; }),
            new RoomModule("Laboratoire", H, GF.Bath, R("desk", Placement.Grid, 2, 4, "chair"), R("med_cabinet", Placement.NorthWall, 2, 4), R("sink", Placement.NorthWall, 1, 1), R("server_rack", Placement.Corner, 0, 1), R("fridge", Placement.Wall, 1, 1))
                .With(m => { m.MinArea = 12; m.Weight = 1.5f; m.ColdLightChance = 0.8f; }),
            new RoomModule("Pharmacie", H, GF.HospitalTile, R("shelf", Placement.NorthWall, 1, 3), R("shelf", Placement.Grid, 0, 2), R("counter", Placement.CounterRow, 1, 2), R("medkit", Placement.Scatter, 1, 2))
                .With(m => { m.MinArea = 6; m.MaxArea = 40; m.Unique = true; m.Weight = 2f; m.ColdLightChance = 0.6f; }),

            // ---------------- Commissariat
            new RoomModule("Accueil", P, GF.Linoleum, R("reception", Placement.CounterRow, 1, 1).Plus("chair", 1, -1), R("bench", Placement.Wall, 1, 3), R("plant", Placement.Corner, 1, 2), R("filing", Placement.NorthWall, 1, 3), R("vending", Placement.Wall, 0, 1))
                .With(m => { m.ForEntrance = true; m.ColdLightChance = 0.9f; m.FlickerLight = true; }),
            new RoomModule("Couloir", P, GF.Linoleum, R("locker", Placement.Wall, 0, 2), R("water_cooler", Placement.Wall, 0, 1), R("bench", Placement.Wall, 0, 1))
                .With(m => { m.ForCorridor = true; m.ColdLightChance = 0.6f; m.FlickerLight = true; }),
            new RoomModule("Bureau des enquêteurs", P, GF.OfficeCarpet, R("whiteboard", Placement.NorthWall, 1, 1), R("desk", Placement.Grid, 2, 6, "chair"), R("filing", Placement.Wall, 1, 3), R("copier", Placement.Corner, 0, 1), R("plant", Placement.Corner, 0, 1))
                .With(m => { m.MinArea = 12; m.Weight = 3f; m.ColdLightChance = 0.7f; }),
            new RoomModule("Salle de repos", P, GF.Linoleum, Lounge(Placement.NorthWall, 1, 1), R("vending", Placement.Wall, 1, 1), R("fridge", Placement.Wall, 0, 1), Dining(Placement.Center, 0, 1))
                .With(m => { m.MinArea = 10; m.Weight = 1.5f; m.ColdLightChance = 0.4f; }),
            new RoomModule("Vestiaires", P, GF.Bath, R("locker", Placement.NorthWall, 3, 8), R("bench", Placement.Center, 1, 2), R("sink", Placement.Wall, 0, 1))
                .With(m => { m.MinArea = 8; m.MaxArea = 40; m.Weight = 1.5f; m.ColdLightChance = 0.6f; m.FlickerLight = true; }),
            new RoomModule("Bloc cellulaire", P, GF.Warehouse, R("trashcan", Placement.Scatter, 0, 1))
                .With(m => { m.MinArea = 18; m.Unique = true; m.Special = "cells"; m.Weight = 5f; m.ColdLightChance = 0.8f; m.FlickerLight = true; }),
            new RoomModule("Armurerie", P, GF.Warehouse, R("ammo", Placement.Wall, 2, 3), R("locker", Placement.NorthWall, 1, 3))
                .With(m => { m.MinArea = 6; m.MaxArea = 40; m.Unique = true; m.Weight = 4f; m.ColdLightChance = 0.6f; }),

            // ---------------- Tour de bureaux
            new RoomModule("Hall en marbre", O, GF.Marble, R("reception", Placement.CounterRow, 1, 1).Plus("chair", 1, -1), Lounge(Placement.Wall, 1, 2), R("palm", Placement.Corner, 2, 4), R("bench", Placement.Wall, 0, 2))
                .With(m => { m.ForEntrance = true; m.ColdLightChance = 1f; m.Special = "elevator"; }),
            new RoomModule("Couloir", O, GF.Marble, R("plant", Placement.Corner, 0, 2), R("water_cooler", Placement.Wall, 0, 1), R("bench", Placement.Wall, 0, 1))
                .With(m => { m.ForCorridor = true; m.ColdLightChance = 0.75f; m.FlickerLight = true; }),
            new RoomModule("Open-space", O, GF.OfficeCarpet, R("desk", Placement.Grid, 4, 12, "chair"), R("filing", Placement.Wall, 1, 3), R("copier", Placement.Corner, 0, 1), R("plant", Placement.Corner, 0, 2), R("water_cooler", Placement.Wall, 0, 1), R("whiteboard", Placement.NorthWall, 0, 1))
                .With(m => { m.MinArea = 16; m.Weight = 3f; m.ColdLightChance = 0.8f; m.FlickerLight = true; }),
            new RoomModule("Salle de réunion", O, GF.Parquet, R("whiteboard", Placement.NorthWall, 1, 1), Dining(Placement.Center, 1, 1), R("plant", Placement.Corner, 1, 2))
                .With(m => { m.MinArea = 16; m.Weight = 1.5f; m.ColdLightChance = 0.6f; }),
            new RoomModule("Bureau de direction", O, GF.Parquet, R("bookshelf", Placement.NorthWall, 1, 2), R("desk", Placement.Center, 1, 1, "chair"), Lounge(Placement.Wall, 1, 1), R("palm", Placement.Corner, 1, 1), R("floor_lamp", Placement.Corner, 1, 1))
                .With(m => { m.MinArea = 12; m.MaxArea = 60; m.Weight = 1.3f; m.ColdLightChance = 0.2f; }),
            new RoomModule("Salle des serveurs", O, GF.Linoleum, R("server_rack", Placement.Grid, 4, 12), R("desk", Placement.Wall, 0, 1, "chair"))
                .With(m => { m.MinArea = 8; m.MaxArea = 48; m.Weight = 0.8f; m.ColdLightChance = 0.3f; m.FlickerLight = true; }),
            new RoomModule("Cafétéria", O, GF.Kitchen, R("kitchen", Placement.NorthWall, 2, 3), R("sink", Placement.NorthWall, 1, 1), R("fridge", Placement.NorthWall, 1, 1), R("vending", Placement.Wall, 1, 2), Dining(Placement.Grid, 1, 3), R("trashcan", Placement.Corner, 0, 1))
                .With(m => { m.MinArea = 18; m.Weight = 1.2f; m.ColdLightChance = 0.75f; }),
            new RoomModule("Archives", O, GF.Linoleum, R("filing", Placement.NorthWall, 3, 7), R("copier", Placement.Wall, 1, 2), R("shelf", Placement.Wall, 0, 2), R("crate", Placement.Corner, 0, 2))
                .With(m => { m.MinArea = 6; m.MaxArea = 30; m.Weight = 1f; m.ColdLightChance = 0.5f; m.FlickerLight = true; }),

            // ---------------- Commerces (rez-de-chaussée ; au-dessus : logements)
            new RoomModule("Boutique vitrée", S, GF.Linoleum, R("counter", Placement.CounterRow, 2, 4), R("shelf", Placement.Grid, 3, 8), R("vending", Placement.Wall, 0, 1), R("plant", Placement.Corner, 0, 1))
                .With(m => { m.ForEntrance = true; m.ColdLightChance = 0.8f; m.FlickerLight = true; }),
            new RoomModule("Rayonnages", S, GF.Linoleum, R("shelf", Placement.Grid, 3, 10), R("shelf", Placement.NorthWall, 1, 3), R("crate", Placement.Corner, 0, 1))
                .With(m => { m.MinArea = 14; m.Weight = 2f; m.ColdLightChance = 0.7f; m.FlickerLight = true; }),
            new RoomModule("Réserve", S, GF.Warehouse, R("shelf", Placement.NorthWall, 1, 3), R("crate", Placement.Wall, 2, 5), R("pallet", Placement.Scatter, 1, 2), R("materials", Placement.Scatter, 1, 1))
                .With(m => { m.ColdLightChance = 0.4f; m.FlickerLight = true; }),
            new RoomModule("Arrière-boutique", S, GF.Linoleum, R("desk", Placement.Wall, 1, 1, "chair"), R("filing", Placement.Wall, 1, 2), R("locker", Placement.NorthWall, 1, 2), R("fridge", Placement.Wall, 0, 1))
                .With(m => { m.MaxArea = 30; m.ColdLightChance = 0.4f; }),

            // ---------------- Habitations
            new RoomModule("Hall d'immeuble", A, GF.Marble, R("mailboxes", Placement.NorthWall, 1, 2), R("bench", Placement.Wall, 1, 2), R("palm", Placement.Corner, 1, 3), R("floor_lamp", Placement.Corner, 1, 2))
                .With(m => { m.ForEntrance = true; m.ColdLightChance = 0.6f; m.FlickerLight = true; }),
            new RoomModule("Couloir", A, GF.Carpet, R("plant", Placement.Corner, 0, 1), R("nightstand", Placement.Wall, 0, 1))
                .With(m => { m.ForCorridor = true; m.ColdLightChance = 0.6f; m.FlickerLight = true; }),
            new RoomModule("Salon", A, GF.Parquet, Lounge(Placement.NorthWall, 1, 1), R("tv", Placement.Wall, 1, 1), R("bookshelf", Placement.Wall, 0, 2), R("rug", Placement.Center, 0, 1), R("plant", Placement.Corner, 0, 1))
                .With(m => { m.MinArea = 10; m.Weight = 2.5f; m.ColdLightChance = 0.15f; }),
            new RoomModule("Chambre", A, GF.Carpet, R("bed_double", Placement.NorthWall, 1, 1).Plus("nightstand", -1, 0).Plus("nightstand", 2, 0), R("wardrobe", Placement.Wall, 1, 1), R("armchair", Placement.Corner, 0, 1), R("rug", Placement.Center, 0, 1))
                .With(m => { m.MinArea = 9; m.Weight = 2.5f; m.ColdLightChance = 0.1f; }),
            new RoomModule("Chambre d'enfant", A, GF.Carpet, R("bed", Placement.NorthWall, 1, 2).Plus("nightstand", 1, 0), R("wardrobe", Placement.Wall, 1, 1), R("desk", Placement.Wall, 0, 1, "chair"), R("bookshelf", Placement.Wall, 0, 1))
                .With(m => { m.MinArea = 6; m.MaxArea = 30; m.Weight = 1.5f; m.ColdLightChance = 0.1f; }),
            new RoomModule("Cuisine", A, GF.Kitchen, R("kitchen", Placement.NorthWall, 2, 4), R("sink", Placement.NorthWall, 1, 1), R("fridge", Placement.NorthWall, 1, 1), Dining(Placement.Center, 0, 1))
                .With(m => { m.MinArea = 6; m.Weight = 1.5f; m.ColdLightChance = 0.5f; m.FlickerLight = true; }),
            new RoomModule("Salle à manger", A, GF.Parquet, Dining(Placement.Center, 1, 1), R("bookshelf", Placement.NorthWall, 0, 1), R("plant", Placement.Corner, 1, 2), R("floor_lamp", Placement.Corner, 1, 1))
                .With(m => { m.MinArea = 16; m.Weight = 1.2f; m.ColdLightChance = 0.15f; }),
            new RoomModule("Bureau", A, GF.Parquet, R("bookshelf", Placement.NorthWall, 1, 2), R("desk", Placement.Wall, 1, 1, "chair"), R("armchair", Placement.Corner, 1, 1), R("floor_lamp", Placement.Corner, 1, 1))
                .With(m => { m.MinArea = 6; m.MaxArea = 30; m.Weight = 1f; m.ColdLightChance = 0.1f; }),
            new RoomModule("Salle de bain", A, GF.Bath, R("bathtub", Placement.Corner, 0, 1), R("sink", Placement.NorthWall, 1, 1), R("toilet", Placement.Wall, 1, 1))
                .With(m => { m.MaxArea = 16; m.Weight = 2f; m.ColdLightChance = 0.5f; m.FlickerLight = true; }),

            // ---------------- Entrepôts (rez-de-chaussée ; au-dessus : bureaux)
            new RoomModule("Entrepôt", W, GF.Warehouse, R("shelf", Placement.Grid, 3, 10), R("crate", Placement.Wall, 3, 6), R("pallet", Placement.Scatter, 2, 4), R("materials", Placement.Scatter, 1, 2))
                .With(m => { m.ForEntrance = true; m.Weight = 3f; m.ColdLightChance = 0.7f; m.FlickerLight = true; }),
            new RoomModule("Stock", W, GF.Warehouse, R("shelf", Placement.Grid, 2, 8), R("crate", Placement.Corner, 1, 3), R("pallet", Placement.Wall, 1, 3))
                .With(m => { m.MinArea = 12; m.Weight = 2f; m.ColdLightChance = 0.5f; m.FlickerLight = true; }),
            new RoomModule("Bureau du contremaître", W, GF.Linoleum, R("desk", Placement.Wall, 1, 1, "chair"), R("filing", Placement.Wall, 1, 2), R("locker", Placement.NorthWall, 1, 2), R("ammo", Placement.Scatter, 0, 1))
                .With(m => { m.MaxArea = 30; m.ColdLightChance = 0.5f; }),
        };
        return l;
    }

    /// <summary>
    /// Module d'une pièce. Aux étages, une boutique devient des logements et un entrepôt des bureaux.
    /// <paramref name="onFloor"/> compte les modules déjà posés à cet étage : un module déjà présent pèse moins,
    /// pour que les pièces voisines ne soient pas toutes les mêmes.
    /// </summary>
    public static RoomModule Choose(BuildingType type, RoomInfo room, HashSet<string> usedUnique, Rng rng, int level = 0, Dictionary<string, int> onFloor = null)
    {
        if (level > 0) type = type == BuildingType.Shop ? BuildingType.Apartment : type == BuildingType.Warehouse ? BuildingType.Office : type;
        int area = room.Cells.Count;
        var pool = All.Where(m => m.Building == type).ToList();
        if (room.IsCorridor)
        {
            var c = pool.FirstOrDefault(m => m.ForCorridor);
            if (c != null) return c;
        }
        if (room.IsEntrance)
        {
            var e = pool.FirstOrDefault(m => m.ForEntrance);
            if (e != null) return e;
        }
        var cands = pool.Where(m => !m.ForCorridor && !m.ForEntrance && area >= m.MinArea && area <= m.MaxArea && !(m.Unique && usedUnique.Contains(m.ModuleName))).ToList();
        if (cands.Count == 0) cands = pool.Where(m => !m.ForCorridor && !m.ForEntrance && area >= m.MinArea).ToList();
        if (cands.Count == 0) cands = pool.Where(m => !m.ForCorridor && !m.ForEntrance).OrderBy(m => m.MinArea).Take(1).ToList();
        if (cands.Count == 0) return pool[0];
        float W(RoomModule m) => m.Weight / (1f + 1.5f * (onFloor != null && onFloor.TryGetValue(m.ModuleName, out int k) ? k : 0));
        float total = cands.Sum(W);
        float r = rng.Float() * total;
        foreach (var m in cands)
        {
            r -= W(m);
            if (r <= 0) return m;
        }
        return cands[^1];
    }
}

/// <summary>
/// Place le mobilier d'un module dans une pièce, avec jitter contrôlé, sans jamais bloquer
/// les axes de passage des portes (dégagement réservé + test de connexité BFS après chaque prop bloquant).
/// </summary>
public sealed class RoomDecorator
{
    private readonly CityPlan _p;
    private readonly Rng _rng;
    private readonly Func<int, int, bool> _inRoom;
    private readonly RoomInfo _room;
    private readonly HashSet<Vector2I> _clear;
    private readonly int _lvl;

    public RoomDecorator(CityPlan plan, Rng rng, RoomInfo room, Func<int, int, bool> inRoom, HashSet<Vector2I> clearance)
    {
        _p = plan; _rng = rng; _room = room; _inRoom = inRoom; _clear = clearance; _lvl = room.Level;
    }

    private bool Wall(int x, int y) => !_inRoom(x, y);

    public void Apply(RoomModule m)
    {
        foreach (var rule in m.Rules)
        {
            int want = _rng.Range(rule.Min, rule.Max);
            if (want <= 0) continue;
            var def = PropCatalog.Get(rule.Prop);
            int placed = 0;
            foreach (var c in Candidates(rule.Where, def))
            {
                if (placed >= want) break;
                if (!TryPlace(def, c)) continue;
                placed++;
                if (rule.Companion != null)
                {
                    var comp = PropCatalog.Get(rule.Companion);
                    TryPlace(comp, new Vector2I(c.X + def.Fw / 2, c.Y + def.Fh));
                }
                foreach (var (prop, dx, dy) in rule.Extra) TryPlace(PropCatalog.Get(prop), new Vector2I(c.X + dx, c.Y + dy), true);
            }
        }
    }

    private IEnumerable<Vector2I> Candidates(Placement where, PropDef def)
    {
        var cells = new List<Vector2I>(_room.Cells);
        _rng.Shuffle(cells);
        var b = _room.Bounds;
        switch (where)
        {
            case Placement.NorthWall:
                return cells.Where(c => Wall(c.X, c.Y - 1)).OrderBy(c => c.X % (def.Fw + 1) == b.Position.X % (def.Fw + 1) ? 0 : 1);
            case Placement.Wall:
                return cells.Where(c => Wall(c.X, c.Y - 1) || Wall(c.X - 1, c.Y) || Wall(c.X + def.Fw, c.Y) || Wall(c.X, c.Y + def.Fh));
            case Placement.Corner:
                return cells.Where(c => (Wall(c.X - 1, c.Y) || Wall(c.X + def.Fw, c.Y)) && (Wall(c.X, c.Y - 1) || Wall(c.X, c.Y + def.Fh)));
            case Placement.Center:
            {
                float cx = (float)cells.Average(c => c.X) - (def.Fw - 1) / 2f, cy = (float)cells.Average(c => c.Y) - (def.Fh - 1) / 2f;
                return cells.OrderBy(c => (c.X - cx) * (c.X - cx) + (c.Y - cy) * (c.Y - cy));
            }
            case Placement.Grid:
            {
                int sx = def.Fw + 1, sy = def.Fh + 2;
                return cells.Where(c => (c.X - b.Position.X - 1) % sx == 0 && (c.Y - b.Position.Y - 1) % sy == 0)
                            .OrderBy(c => c.Y * 1000 + c.X);
            }
            case Placement.CounterRow:
            {
                // Une rangée de comptoirs parallèle au mur nord, à 2 cellules de celui-ci.
                // Les comptoirs 1x1 s'alignent d'ouest en est ; une banque d'accueil large se centre dans la pièce.
                int row = b.Position.Y + Math.Min(2, Math.Max(1, b.Size.Y / 3));
                float mid = b.Position.X + (b.Size.X - def.Fw) / 2f;
                return def.Fw > 1 ? cells.Where(c => c.Y == row).OrderBy(c => Math.Abs(c.X - mid)) : cells.Where(c => c.Y == row).OrderBy(c => c.X);
            }
            default:
                return cells;
        }
    }

    /// <summary>Meubles posés dans la pièce (pour y accrocher lampes et lueurs d'écran).</summary>
    public readonly List<(string id, Vector2I cell)> Placed = new();

    public bool TryPlace(PropDef def, Vector2I at, bool fixedPos = false)
    {
        var fp = new List<Vector2I>();
        for (int j = 0; j < def.Fh; j++)
            for (int i = 0; i < def.Fw; i++)
            {
                var c = new Vector2I(at.X + i, at.Y + j);
                if (!_inRoom(c.X, c.Y) || _p.Reserved[_p.Idx(c.X, c.Y, _lvl)] || _clear.Contains(c)) return false;
                fp.Add(c);
            }
        foreach (var c in fp)
        {
            _p.Reserved[_p.Idx(c.X, c.Y, _lvl)] = true;
            if (def.Blocks) _p.PropBlock[_p.Idx(c.X, c.Y, _lvl)] = 1;
        }
        if (def.Blocks && !Connected())
        {
            foreach (var c in fp)
            {
                _p.Reserved[_p.Idx(c.X, c.Y, _lvl)] = false;
                _p.PropBlock[_p.Idx(c.X, c.Y, _lvl)] = 0;
            }
            return false;
        }
        _p.Props.Add(new PropSpec
        {
            Id = def.Id,
            Cell = at,
            Level = _lvl,
            Jitter = !fixedPos && def.Fw == 1 && def.Fh == 1 && def.Blocks ? new Vector2(_rng.Range(-1, 1), _rng.Range(-1, 0)) : Vector2.Zero,
            FlipH = !fixedPos && def.Fw == 1 && _rng.Chance(0.3f),
        });
        Placed.Add((def.Id, at));
        return true;
    }

    /// <summary>Toutes les cellules libres de la pièce restent atteignables depuis les portes.</summary>
    private bool Connected()
    {
        int free = 0;
        Vector2I start = new(int.MinValue, 0);
        foreach (var c in _room.Cells)
            if (_p.PropBlock[_p.Idx(c.X, c.Y, _lvl)] == 0)
            {
                free++;
                if (start.X == int.MinValue) start = c;
            }
        if (_room.DoorInside.Count > 0) start = _room.DoorInside[0];
        if (free == 0) return false;
        var seen = new HashSet<Vector2I> { start };
        var q = new Queue<Vector2I>();
        q.Enqueue(start);
        while (q.Count > 0)
        {
            var c = q.Dequeue();
            foreach (var d in new[] { Vector2I.Up, Vector2I.Down, Vector2I.Left, Vector2I.Right })
            {
                var n = c + d;
                if (!_inRoom(n.X, n.Y) || _p.PropBlock[_p.Idx(n.X, n.Y, _lvl)] != 0 || !seen.Add(n)) continue;
                q.Enqueue(n);
            }
        }
        if (seen.Count != free) return false;
        foreach (var d in _room.DoorInside) if (!seen.Contains(d)) return false;
        return true;
    }
}
