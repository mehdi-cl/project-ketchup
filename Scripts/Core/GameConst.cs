using Godot;

namespace Ketchup;

/// <summary>Constantes globales du prototype (taille de tuile, hauteur des murs, couleurs d'ambiance).</summary>
public static class GameConst
{
    /// <summary>Taille d'une cellule de grille en pixels.</summary>
    public const int Tile = 16;

    /// <summary>Hauteur visible (face sud) des murs en vue 3/4, en pixels.</summary>
    public const int WallHeight = 26;

    /// <summary>Hauteur à l'écran d'un étage au-dessus du rez-de-chaussée, sur les façades vues de la rue (World.BuildingShell).</summary>
    public const int StoreyHeight = WallHeight + 2;

    /// <summary>Hauteur visible des murs du rez-de-chaussée.</summary>
    public const int GroundWall = 52;

    /// <summary>Hauteur des murs d'un étage : le rez-de-chaussée (halls, commerces) a une grande hauteur sous plafond.</summary>
    public static int WallH(int level) => level == 0 ? GroundWall : WallHeight;

    /// <summary>Indice du sous-sol dans la grille : rangé après le dernier étage, mais situé SOUS le rez-de-chaussée
    /// (voir <see cref="Above"/> / <see cref="Below"/>). Seuls certains immeubles en ont un (parking).</summary>
    public const int Basement = 40;
    /// <summary>Profondeur du sous-sol sous la rue, à l'écran.</summary>
    public const int BasementDepth = WallHeight + 2;
    /// <summary>Niveau situé juste au-dessus (−1 s'il n'y en a pas).</summary>
    public static int Above(int level) => level == Basement ? 0 : level + 1 >= Basement ? -1 : level + 1;
    /// <summary>Niveau situé juste en dessous (le sous-sol sous le rez-de-chaussée ; −1 sous le sous-sol).</summary>
    public static int Below(int level) => level == Basement ? -1 : level == 0 ? Basement : level - 1;
    public static string LevelName(int level) => level == Basement ? "Sous-sol" : level == 0 ? "Rez-de-chaussée" : $"Étage {level}";

    /// <summary>Altitude à l'écran du plancher d'un étage : même échelle dehors (façades) que dedans (murs). Monter d'un étage,
    /// c'est monter d'autant à l'écran.</summary>
    public static int Elev(int level) => level == Basement ? -BasementDepth : level <= 0 ? 0 : GroundWall + 2 + (level - 1) * StoreyHeight;

    /// <summary>Hauteur à l'écran du toit d'un bâtiment de <paramref name="floors"/> étages.</summary>
    public static int RoofHeight(int floors) => Elev(floors - 1) + WallHeight;

    /// <summary>Hauteur totale d'un sprite de structure (empreinte + hauteur).</summary>
    public const int StructSpriteH = Tile + WallHeight;

    /// <summary>Ambiance nocturne du CanvasModulate : ce qui reste à l'ombre et à l'intérieur (lueur diffuse du ciel).
    /// Le clair de lune direct s'y ajoute là où il porte (voir World.MoonBaker).</summary>
    public static readonly Color NightColor = new(0.30f, 0.34f, 0.47f, 1f);
    public const float NightBoost = 1.4f;

    // Calques physiques
    /// <summary>Calque physique des murs/mobilier d'un étage. 31 bits pour 40 étages : deux étages distants de 31 partagent
    /// un bit, mais seuls les étages où se trouve un soldat ont leur collision active (voir Main.UpdateLevelCollision).</summary>
    public static uint PhysLevel(int level) => 1u << (level % 31);
    /// <summary>Au-dessus des bits d'étage : ne doit jamais coïncider avec <see cref="PhysLevel"/>.</summary>
    public const uint PhysSoldier = 1u << 31;

    /// <summary>Masque de lumière (CanvasItem.LightMask / OccluderLightMask) d'un étage.</summary>
    /// Le moteur n'offre que 20 calques : le bit 0 est réservé à la rue, les étages se partagent les 19 autres par roulement.
    /// Deux étages distants de <see cref="LightSpan"/> ont le même masque ; Main n'en affiche jamais deux à la fois.
    public static int LightLayer(int level) => level == 0 ? 1 : 1 << (1 + (level - 1) % LightSpan);
    public const int LightSpan = 19;

    /// <summary>Décalage de Z entre étages : un étage est toujours dessiné au-dessus des étages inférieurs.</summary>
    /// Reste sous 1024 au dernier étage : au-delà, les Light2D (RangeZMax par défaut) n'éclairent plus les calques.
    /// <summary>Inclinaison de la vue : le sol est écrasé de ce facteur en hauteur d'écran, ce qui est debout (murs, personnages,
    /// mobilier) garde sa taille. Plus la valeur est faible, plus le regard est rasant.</summary>
    public const float Tilt = 0.72f;
    /// <summary>Étirement vertical appliqué à tout ce qui est debout pour compenser l'écrasement du sol.</summary>
    public const float Up = 1f / Tilt;
    public const int LevelZ = 25;

    public static Vector2 CellCenter(int x, int y) => new(x * Tile + Tile * 0.5f, y * Tile + Tile * 0.5f);
    public static Vector2 CellCenter(Vector2I c) => CellCenter(c.X, c.Y);
    public static Vector2I ToCell(Vector2 p) => new(Mathf.FloorToInt(p.X / Tile), Mathf.FloorToInt(p.Y / Tile));
}
