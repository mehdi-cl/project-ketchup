using System;
using System.Collections.Generic;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

/// <summary>Butin ramassable (caisse de munitions, matériaux, trousse de soins).</summary>
public sealed class LootItem
{
    public Vector2I Cell;
    public int Level;
    public LootType Type;
    public Sprite2D Sprite;
    public bool Taken;
}

/// <summary>
/// Modèle de données de la ville en grille 3D (niveau, y, x), partagé par tous les systèmes (tableaux plats) :
/// plancher, structures destructibles, obstacles, escaliers, coûts zombies du Flow Field, calques de collision
/// physique par étage. Toute modification passe par <see cref="NotifyCellChanged"/> qui propage aux sous-systèmes.
/// Indexation : ((niveau * H) + y) * W + x.
/// </summary>
public sealed class CityGrid
{
    public static CityGrid Current { get; private set; }

    public readonly int W, H, L, Plane;
    public readonly GF[] GroundFam;
    public readonly byte[] GroundVar;
    public readonly bool[] Floor;         // plancher présent (toujours vrai au niveau 0)
    public readonly DestructibleStructure[] Structs;
    public readonly byte[] PropBlock;     // 1 = mobilier / véhicule infranchissable
    public readonly short[] BuildingId;   // -1 = extérieur
    public readonly byte[] StairUp;       // 1 = escalier vers le niveau supérieur (même x, y)
    public readonly byte[] Flight;        // volées d'escalier (voir CityPlan.Flight)
    public byte[] BaseLink;               // liaisons sous-sol / rez-de-chaussée (voir CityPlan.BaseLink)
    public readonly byte[] ZCost;         // coût d'entrée pour les zombies (255 = infranchissable)

    public readonly List<DestructibleStructure> Doors = new();
    public readonly List<LootItem> Loot = new();

    public TileMapLayer[] CollisionLayers;

    /// <summary>Incrémenté à chaque changement structurel (le Flow Field se recalcule).</summary>
    public int StructureVersion { get; private set; }
    public bool MinimapDirty = true;

    public event Action<Vector3I> CellChanged;

    public CityGrid(int w, int h, int levels)
    {
        W = w; H = h; L = levels; Plane = w * h;
        int n = Plane * levels;
        GroundFam = new GF[n];
        GroundVar = new byte[n];
        Floor = new bool[n];
        Structs = new DestructibleStructure[n];
        PropBlock = new byte[n];
        BuildingId = new short[n];
        StairUp = new byte[n];
        Flight = new byte[n];
        Array.Fill(BuildingId, (short)-1);
        BaseLink = new byte[Plane];
        ZCost = new byte[n];
        Array.Fill(ZCost, (byte)1);
        Current = this;
    }

    public int Idx(int x, int y, int l) => (l * H + y) * W + x;
    public bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;
    public bool In(Vector2I c) => In(c.X, c.Y);
    public bool In(int x, int y, int l) => (uint)x < (uint)W && (uint)y < (uint)H && (uint)l < (uint)L;

    public DestructibleStructure StructAt(int x, int y, int l) => In(x, y, l) ? Structs[Idx(x, y, l)] : null;

    public bool HasStairUp(int x, int y, int l) => In(x, y, l) && (l == GameConst.Basement ? BaseLink[y * W + x] != 0 : StairUp[Idx(x, y, l)] != 0);
    public bool HasStairDown(int x, int y, int l) => In(x, y, l) && l != GameConst.Basement && (l == 0 ? BaseLink[y * W + x] != 0 : StairUp[Idx(x, y, l - 1)] != 0);

    // ------------------------------------------------------------ requêtes de passage

    public bool ZombieSolid(int x, int y, int l)
    {
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i] || PropBlock[i] != 0) return true;
        var s = Structs[i];
        return s != null && s.BlocksZombies;
    }

    public bool SoldierSolid(int x, int y, int l)
    {
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i] || PropBlock[i] != 0) return true;
        var s = Structs[i];
        return s != null && s.BlocksSoldiers;
    }

    /// <summary>Solidité pour le pathfinding des soldats : les portes fermées sont franchissables (ouverture auto).</summary>
    public bool SoldierNavSolid(int x, int y, int l)
    {
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i] || PropBlock[i] != 0) return true;
        var s = Structs[i];
        if (s == null) return false;
        if (s.Kind == StructKind.Door && !s.Boarded && s.State != StructState.Destroyed) return false;
        return s.BlocksSoldiers;
    }

    public bool BulletSolid(int x, int y, int l)
    {
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i]) return false;
        var s = Structs[i];
        return s != null && s.BlocksBullets;
    }

    // ------------------------------------------------------------ mises à jour

    public void RecomputeCost(int i)
    {
        if (!Floor[i] || PropBlock[i] != 0) { ZCost[i] = 255; return; }
        var s = Structs[i];
        ZCost[i] = s == null ? (byte)1 : s.ZombieCost;
    }

    /// <summary>Appelé quand une cellule change (destruction, porte, barricade...).</summary>
    public void NotifyCellChanged(int x, int y, int l, bool structural = true)
    {
        if (!In(x, y, l)) return;
        int i = Idx(x, y, l);
        RecomputeCost(i);
        UpdateCollision(x, y, l);
        if (structural) StructureVersion++;
        if (l == 0) MinimapDirty = true;
        CellChanged?.Invoke(new Vector3I(x, y, l));
    }

    /// <summary>Tuile de collision d'une cellule : pleine (mobilier, barricade, vide) ou cloison fine selon la forme de la structure.</summary>
    public void UpdateCollision(int x, int y, int l)
    {
        var layer = CollisionLayers?[l];
        if (layer == null || !In(x, y, l) || !IsLive(x, y, l)) return;
        var c = new Vector2I(x, y);
        int i = Idx(x, y, l);
        if (!SoldierSolid(x, y, l) || (!Floor[i] && !NearFloor(x, y, l))) { layer.EraseCell(c); return; }
        int shape = Floor[i] && PropBlock[i] == 0 && Structs[i] != null ? Structs[i].ShapeMask : -1;
        layer.SetCell(c, GroundTiles.CollisionSourceIds[l], shape < 0 ? Vector2I.Zero : new Vector2I(1 + shape, 0));
    }

    /// <summary>Étages chargés dans la scène, par bâtiment (indice bâtiment * L + niveau) ; null = tout est chargé.
    /// Les étages sont créés à la demande (voir <see cref="LevelStreamer"/>) : pas de tuile de collision avant.</summary>
    public bool[] Live;

    public bool IsLive(int x, int y, int l)
    {
        if (l == 0 || Live == null) return true;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!In(x + dx, y + dy)) continue;
                int id = BuildingId[Idx(x + dx, y + dy, 0)];
                if (id >= 0 && Live[id * L + l]) return true;
            }
        return false;
    }

    /// <summary>Le vide des étages n'a besoin d'une collision qu'en bordure d'un plancher (on ne peut pas l'atteindre ailleurs) :
    /// évite des centaines de milliers de tuiles physiques inutiles quand la ville compte beaucoup de niveaux.</summary>
    private bool NearFloor(int x, int y, int l)
    {
        if (l == 0) return true;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (In(x + dx, y + dy) && Floor[Idx(x + dx, y + dy, l)]) return true;
        return false;
    }

    // ------------------------------------------------------------ cloisons fines
    // Un mur n'occupe qu'une bande de 4 px au milieu de sa cellule (poteau central + bras vers les voisins N/E/S/O).

    public const float ThinA = 6f, ThinB = 10f;

    /// <summary>Rectangles (coordonnées locales 0..16 de la cellule) composant la cloison de forme <paramref name="mask"/>.</summary>
    public static List<Rect2> ThinRects(int mask)
    {
        float a = ThinA, t = ThinB - ThinA;
        var r = new List<Rect2> { new(a, a, t, t) };
        if ((mask & 1) != 0) r.Add(new Rect2(a, 0, t, a));
        if ((mask & 4) != 0) r.Add(new Rect2(a, ThinB, t, 16 - ThinB));
        if ((mask & 2) != 0) r.Add(new Rect2(ThinB, a, 16 - ThinB, t));
        if ((mask & 8) != 0) r.Add(new Rect2(0, a, a, t));
        return r;
    }

    /// <summary>Le point local (0..16) de la cellule est-il dans la cloison de forme <paramref name="mask"/> ?</summary>
    public static bool InThin(int mask, float lx, float ly)
    {
        bool inX = lx >= ThinA && lx <= ThinB, inY = ly >= ThinA && ly <= ThinB;
        if (inX && inY) return true;
        if (inX && ly < ThinA && (mask & 1) != 0) return true;
        if (inX && ly > ThinB && (mask & 4) != 0) return true;
        if (inY && lx > ThinB && (mask & 2) != 0) return true;
        if (inY && lx < ThinA && (mask & 8) != 0) return true;
        return false;
    }

    private bool PointInStructure(DestructibleStructure s, int x, int y, float px, float py) =>
        s.ShapeMask < 0 || InThin(s.ShapeMask, px - x * 16f, py - y * 16f);

    /// <summary>Collision fine pour la horde (point monde).</summary>
    public bool ZombieSolidAt(float px, float py, int l)
    {
        int x = (int)MathF.Floor(px / 16f), y = (int)MathF.Floor(py / 16f);
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i] || PropBlock[i] != 0) return true;
        var s = Structs[i];
        return s != null && s.BlocksZombies && PointInStructure(s, x, y, px, py);
    }

    /// <summary>Arrêt des balles au point monde (cloisons fines).</summary>
    public bool BulletSolidAt(float px, float py, int l)
    {
        int x = (int)MathF.Floor(px / 16f), y = (int)MathF.Floor(py / 16f);
        if (!In(x, y, l)) return true;
        int i = Idx(x, y, l);
        if (!Floor[i]) return false;
        var s = Structs[i];
        return s != null && s.BlocksBullets && PointInStructure(s, x, y, px, py);
    }

    /// <summary>Initialise collisions et coûts pour toute la carte (après génération).</summary>
    public void BuildNavigation(TileMapLayer[] collisionLayers)
    {
        CollisionLayers = collisionLayers;
        for (int l = 0; l < L; l++)
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = Idx(x, y, l);
                    RecomputeCost(i);
                    if (Floor[i] || NearFloor(x, y, l)) UpdateCollision(x, y, l);
                }
        StructureVersion++;
    }

    /// <summary>Vrai si la cellule appartient à un mur/porte/fenêtre (pour l'auto-tiling des chapeaux de murs).</summary>
    public bool IsWallLike(int x, int y, int l)
    {
        var s = StructAt(x, y, l);
        if (s == null || s.State == StructState.Destroyed) return false;
        return s.Kind is StructKind.Wall or StructKind.Door or StructKind.Window;
    }

    public bool IsFenceLike(int x, int y, int l)
    {
        var s = StructAt(x, y, l);
        return s != null && (s.Kind == StructKind.Fence || s.Kind == StructKind.Bars || s.Kind == StructKind.Wall);
    }

    /// <summary>Ligne de vue sur la grille d'un niveau : faux si une cellule bloquant les balles est traversée.</summary>
    public bool LineOfSight(Vector2 a, Vector2 b, int l)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 1f) return true;
        int steps = (int)(len / 2f) + 1;
        Vector2 step = d / steps;
        Vector2 p = a;
        var start = GameConst.ToCell(a);
        for (int i = 0; i <= steps; i++)
        {
            var c = GameConst.ToCell(p);
            if (BulletSolidAt(p.X, p.Y, l) && (c != start || (StructAt(c.X, c.Y, l)?.ShapeMask ?? -1) >= 0)) return false;
            p += step;
        }
        return true;
    }
}
