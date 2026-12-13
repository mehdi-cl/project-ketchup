using System.Collections.Generic;
using Godot;
using Ketchup.Art;

namespace Ketchup.World;

public struct StructSpec
{
    public bool Has;
    public StructKind Kind;
    public WallMat Mat;
    public StructVariant Variant;
    public StructState State;
    public bool Exterior;
    public bool Boarded;
}

public struct PropSpec
{
    public string Id;
    public Vector2I Cell;     // coin haut-gauche de l'empreinte
    public int Level;
    public Vector2 Jitter;
    public bool FlipH;
}

public struct CarSpec
{
    public string Id;
    public Vector2 Pos;
    public float Rot;
    public int Level;
}

public struct LightSpec
{
    /// <summary>0 fixe, 1 néon fatigué, 2 feu, 3 gyrophare (alterne Color / Color2), 4 enseigne au néon (respire et grésille), 5 tube à l'agonie, 6 lueur de télévision.</summary>
    public byte Anim;
    public Color Color2;
    public Vector2 Pos;
    public int Level;
    public Color Color;
    public float Energy;
    public float Radius;
    public bool Flicker;
    public bool Shadow;
}

public sealed class RoomInfo
{
    public int Id;
    public int Level;
    public List<Vector2I> Cells = new();
    public List<Vector2I> DoorInside = new();   // cellules de la pièce adjacentes à une porte (ou à l'escalier)
    public bool IsCorridor, IsEntrance, HasStairs;
    public string ModuleName;
    public Rect2I Bounds;
}

public sealed class BuildingInfo
{
    public int Id;
    public BuildingType Type;
    public int Floors = 1;
    /// <summary>Hauteur apparente depuis la rue (façade et toit). Seuls les <see cref="Floors"/> premiers étages sont visitables.</summary>
    public int VisualFloors => Floors;
    public List<Vector2I> Cells = new();
    public List<RoomInfo> Rooms = new();
    public Vector2I MainDoor;
    public Vector2I Stairs = new(-1, -1);
    /// <summary>Parking en sous-sol (niveau <see cref="GameConst.Basement"/>), relié par la cage et, si possible, une rampe.</summary>
    public bool Basement;
    /// <summary>Pied de la rampe de parking au rez-de-chaussée (seuil sur la rue), ou (−1, −1).</summary>
    public Vector2I Ramp = new(-1, -1);
    /// <summary>Direction de la rue depuis ce seuil.</summary>
    public Vector2I RampDir;
    /// <summary>Longueur et largeur de la rampe, en cellules.</summary>
    public int RampLen, RampWidth;
    /// <summary>Coin nord-ouest de la cabine d'ascenseur (2 x 2 cellules, à tous les niveaux), ou (−1, −1) s'il n'y en a pas.</summary>
    public Vector2I Cabin = new(-1, -1);
    public string Name => Type switch
    {
        BuildingType.Hospital => "Hôpital",
        BuildingType.Police => "Commissariat",
        BuildingType.Office => "Tour de bureaux",
        BuildingType.Shop => "Boutique",
        BuildingType.Apartment => "Immeuble",
        _ => "Entrepôt",
    };
}

/// <summary>
/// Résultat de la génération procédurale (données pures, sans nœuds), en grille 3D (niveau, y, x).
/// Le niveau 0 couvre toute la ville ; les niveaux supérieurs n'ont de plancher (<see cref="Floor"/>) qu'au-dessus des bâtiments.
/// Indexation : ((niveau * H) + y) * W + x. Les méthodes sans niveau visent le rez-de-chaussée.
/// </summary>
public sealed class CityPlan
{
    /// <summary>Nombre de niveaux de la grille (hauteur des plus hautes tours). Le moteur n'a que 20 calques de lumière 2D
    /// et 32 calques physiques : ils sont réutilisés d'un étage à l'autre (voir <see cref="GameConst.LightLayer"/>).</summary>
    public const int MaxLevels = 41;
    /// <summary>Nombre maximal d'étages d'une tour (rez-de-chaussée compris) ; le dernier niveau de la grille est le sous-sol.</summary>
    public const int MaxFloors = GameConst.Basement;

    public readonly int W, H, L, Seed;
    public readonly GF[] Fam;
    public readonly byte[] Var;
    public readonly bool[] Floor;
    public readonly StructSpec[] Structs;
    public readonly bool[] Reserved;     // occupé (bâtiment, prop, voiture, escalier)
    public readonly byte[] PropBlock;
    public readonly short[] BuildingId;
    public readonly byte[] StairUp;      // 1 = escalier vers le niveau supérieur (même x, y)
    /// <summary>Volée d'escalier (2 cellules N-S) ou rampe : 1 = monte vers le nord, 2 = vers le sud, 5 = vers l'est,
    /// 6 = vers l'ouest (départ de cet étage) ; 3 / 4 / 7 / 8 = la même vue de l'étage d'arrivée (elle descend). 0 = rien.</summary>
    public readonly byte[] Flight;
    public readonly byte[] RoadCover;    // (niveau 0 seulement) nombre de routes recouvrant la cellule
    /// <summary>(plan 2D) 1 = liaison verticale entre le sous-sol et le rez-de-chaussée : haut de volée, haut de rampe, cabine.</summary>
    public readonly byte[] BaseLink;

    public readonly List<PropSpec> Props = new();
    public readonly List<CarSpec> Cars = new();
    public readonly List<LightSpec> Lights = new();
    public readonly List<BuildingInfo> Buildings = new();
    public readonly List<Vector3I> PrisonerCells = new();   // (x, y, niveau)
    public readonly List<Vector3I> IndoorSpawns = new();    // zombies coincés dans les étages
    public readonly List<Vector2I> SquadCells = new();
    public readonly List<(Vector2 pos, int size)> BloodPools = new();
    public Vector2 FlarePos;
    /// <summary>Foyers d'incendie (épaves, poubelles) : particules de flammes, au rez-de-chaussée.</summary>
    public readonly List<(Vector2 pos, float size)> Fires = new();

    public CityPlan(int w, int h, int seed, int levels = MaxLevels)
    {
        W = w; H = h; L = levels; Seed = seed;
        int n = w * h * levels;
        Fam = new GF[n];
        Var = new byte[n];
        Floor = new bool[n];
        Structs = new StructSpec[n];
        Reserved = new bool[n];
        PropBlock = new byte[n];
        BuildingId = new short[n];
        StairUp = new byte[n];
        Flight = new byte[n];
        RoadCover = new byte[w * h];
        BaseLink = new byte[w * h];
        System.Array.Fill(BuildingId, (short)-1);
        for (int i = 0; i < w * h; i++) Floor[i] = true;
    }

    public int Idx(int x, int y, int l = 0) => (l * H + y) * W + x;
    public bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;
    public bool In(Vector2I c) => In(c.X, c.Y);
    public GF FamAt(int x, int y, int l = 0) => In(x, y) ? Fam[Idx(x, y, l)] : GF.Concrete;

    public void SetGround(int x, int y, GF f, int v, int l = 0)
    {
        if (!In(x, y)) return;
        int i = Idx(x, y, l);
        Fam[i] = f;
        Var[i] = (byte)v;
        Floor[i] = true;
    }

    public void SetStruct(int x, int y, StructKind k, WallMat m, bool exterior, StructState st = StructState.Intact, StructVariant v = StructVariant.None, int l = 0)
    {
        if (!In(x, y)) return;
        int i = Idx(x, y, l);
        Structs[i] = new StructSpec { Has = true, Kind = k, Mat = m, Exterior = exterior, State = st, Variant = v };
        Reserved[i] = true;
    }

    public bool IsRoad(int x, int y)
    {
        var f = FamAt(x, y);
        return f is GF.Asphalt or GF.AsphaltCrack or GF.Puddle or GF.Manhole or GF.Drain or GF.LineH or GF.LineV or GF.CrossRoadH or GF.CrossRoadV;
    }

    /// <summary>Cellule extérieure (rez-de-chaussée) libre et praticable.</summary>
    public bool FreeOutdoor(int x, int y)
    {
        if (!In(x, y)) return false;
        int i = Idx(x, y);
        return !Reserved[i] && BuildingId[i] < 0 && !Structs[i].Has;
    }
}
