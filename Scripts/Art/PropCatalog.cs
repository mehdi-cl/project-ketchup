using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.Art;

public enum LootType : byte { None, Ammo, Materials, Medkit }

/// <summary>Définition d'un prop : emprise en cellules (Fw x Fh), hauteur visuelle, collisions, butin.</summary>
public sealed class PropDef
{
    public string Id;
    public int Fw = 1, Fh = 1;
    public int Extra;              // pixels au-dessus de l'empreinte (hauteur en vue 3/4)
    public bool Blocks = true;     // bloque soldats et zombies
    public bool FloorLevel;        // dessiné au sol, hors Y-Sort (tapis, débris)
    public LootType Loot;
    public int StairRise;          // volée d'escalier en volume : hauteur gravie (px) ; le sprite est ancré au nord de l'emprise
    public bool Glow;              // émissif : non éclairé par la scène, surexposé (enseignes au néon)
    public Action<PixelCanvas, int, int> Draw; // (canvas, largeur, hauteur)
    public int SpriteW => Fw * 16;
    public int SpriteH => Fh * 16 + Extra;
}

/// <summary>Catalogue et rendu procédural des props intérieurs/extérieurs et des véhicules.</summary>
public static class PropCatalog
{
    public static readonly Dictionary<string, PropDef> Defs = new();

    public static PropDef Get(string id) => Defs[id];

    private static readonly Color Shadow = new(0, 0, 0, 0.38f);
    private static readonly Color WoodC = new(0.40f, 0.27f, 0.16f);
    private static readonly Color MetalC = new(0.45f, 0.47f, 0.5f);

    private static void Def(string id, int fw, int fh, int extra, Action<PixelCanvas, int, int> draw, bool blocks = true, bool floor = false, LootType loot = LootType.None)
        => Defs[id] = new PropDef { Id = id, Fw = fw, Fh = fh, Extra = extra, Draw = draw, Blocks = blocks, FloorLevel = floor, Loot = loot };

    /// <summary>Boîte en vue 3/4 : dessus (top) + face avant (front) de hauteur h.</summary>
    private static void Box(PixelCanvas c, int x, int y, int w, int depth, int h, Color top, Color front)
    {
        c.Rect(x, y, w, depth, top);
        c.Rect(x, y + depth, w, h, front);
        c.HLine(x, x + w - 1, y + depth, front.Lightened(0.12f));
        c.RectOutline(x, y, w, depth + h, top.Darkened(0.6f));
    }

    /// <summary>Volée d'escalier vue de dessus. up : vue de l'étage de départ (elle monte) ; sinon de l'étage d'arrivée
    /// (une trémie où elle s'enfonce). north : le haut de la volée est au nord.</summary>
    private static void Flight(string id, bool up, bool north)
    {
        Def(id, 1, 2, 0, (c, w, h) =>
        {
            c.Rect(0, 0, 16, 32, new Color(0.05f, 0.05f, 0.06f));
            for (int y = 0; y < 32; y++)
            {
                float t = north ? 1f - y / 31f : y / 31f;          // 0 en bas de la volée, 1 en haut
                float l = up ? 0.20f + 0.34f * t : 0.06f + 0.36f * t * t;
                int step = (north ? 31 - y : y) % 4;                 // marches de 4 px, nez clair, contremarche sombre
                float k = step == 3 ? 1.25f : step == 0 ? 0.55f : 1f;
                c.HLine(2, 13, y, new Color(l * k, l * k * 0.97f, l * k * 0.93f));
            }
            var rail = up ? new Color(0.42f, 0.44f, 0.47f) : new Color(0.5f, 0.52f, 0.55f);
            c.VLine(0, 0, 31, rail.Darkened(0.4f)); c.VLine(1, 0, 31, rail);
            c.VLine(15, 0, 31, rail.Darkened(0.4f)); c.VLine(14, 0, 31, rail);
            // Bande podotactile jaune au départ de la volée.
            int edge = up == north ? 31 : 0;
            c.HLine(2, 13, edge, new Color(0.85f, 0.7f, 0.15f));
            c.HLine(2, 13, edge == 0 ? 1 : 30, new Color(0.6f, 0.5f, 0.1f));
        }, blocks: false, floor: true);
    }

    /// <summary>
    /// Volée d'escalier en volume, sur deux cellules. north : elle monte vers le fond (on voit marches et contremarches
    /// s'élever) ; sinon elle monte vers nous (on la voit par son extrémité haute, les marches fuyant derrière).
    /// Le sprite couvre l'emprise au sol (tassée par l'inclinaison de la vue) plus la hauteur gravie.
    /// </summary>
    private static void Staircase(string id, bool north, int rise)
    {
        int depth = Mathf.RoundToInt(32 * GameConst.Tilt);
        int hgt = depth + rise;
        const int n = 8;
        float d = depth / (float)n, r = rise / (float)n;
        Color tread = new(0.50f, 0.50f, 0.52f), riser = new(0.26f, 0.26f, 0.29f), nose = new(0.72f, 0.72f, 0.70f);
        Color side = new(0.20f, 0.20f, 0.23f), rail = new(0.62f, 0.64f, 0.68f), yellow = new(0.85f, 0.7f, 0.15f);
        Def(id, 1, 2, hgt - 32, (c, w, h) =>
        {
            if (north)
            {
                for (int k = 0; k < n; k++)
                {
                    int yb = Mathf.RoundToInt(h - k * d - k * r);            // bas de la contremarche
                    int ym = Mathf.RoundToInt(h - k * d - (k + 1) * r);      // nez de marche
                    int yt = Mathf.RoundToInt(h - (k + 1) * d - (k + 1) * r);// fond du giron
                    float sh = 1f - (n - 1 - k) * 0.035f;                    // les marches hautes prennent plus de lumière
                    c.Rect(1, ym, 14, yb - ym, Sh(riser, sh));
                    c.Rect(1, yt, 14, ym - yt, Sh(tread, sh));
                    c.HLine(1, 14, ym, Sh(k == 0 ? yellow : nose, sh));
                }
                // Limons et mains courantes qui montent avec la volée.
                for (int y = 0; y < h; y++)
                {
                    float t = 1f - y / (float)(h - 1);
                    c.Set(0, y, side); c.Set(15, y, side);
                    int ry = y - 7;
                    if (ry >= 0) { c.Set(0, ry, rail.Darkened(0.25f * (1f - t))); c.Set(15, ry, rail.Darkened(0.25f * (1f - t))); }
                }
                for (int k = 0; k <= n; k += 2)
                {
                    int yp = Mathf.RoundToInt(h - 1 - k * (d + r));
                    c.VLine(0, Math.Max(0, yp - 7), Math.Max(0, yp), rail.Darkened(0.35f)); c.VLine(15, Math.Max(0, yp - 7), Math.Max(0, yp), rail.Darkened(0.35f));
                }
            }
            else
            {
                // Les marches, de la plus basse (au fond) à la plus haute (devant) : chacune masque en partie la précédente.
                for (int k = 0; k < n; k++)
                {
                    int yt = Mathf.RoundToInt(rise + k * d - (k + 1) * r);
                    int yb = Mathf.RoundToInt(rise + (k + 1) * d - (k + 1) * r);
                    float sh = 0.72f + k * 0.04f;
                    c.Rect(1, yt, 14, Math.Max(1, yb - yt), Sh(tread, sh));
                    c.HLine(1, 14, yt, Sh(k == 0 ? yellow : nose, sh));
                }
                // Dessous de la volée : la paillasse en béton, vue de face, avec son ombre.
                int top = Mathf.RoundToInt(depth);
                for (int y = top; y < h; y++)
                {
                    float g = 0.30f - (y - top) / (float)rise * 0.14f;
                    c.HLine(1, 14, y, new Color(g, g, g * 1.08f));
                }
                c.HLine(1, 14, top, Sh(nose, 0.9f));
                for (int y = 0; y < h; y++) { c.Set(0, y, side); c.Set(15, y, side); }
                c.VLine(0, Math.Max(0, top - 8), top, rail); c.VLine(15, Math.Max(0, top - 8), top, rail);
                c.HLine(0, 15, Math.Max(0, top - 8), rail.Darkened(0.2f));
            }
        }, blocks: false);
        Defs[id].StairRise = rise;
    }

    private static void Neon(string id, int extra, Action<PixelCanvas, int, int> draw)
    {
        Def(id, 2, 1, extra, draw, blocks: false);
        Defs[id].Glow = true;
    }

    /// <summary>Point de tube néon : cœur presque blanc, halo de la couleur autour.</summary>
    private static void Glow(PixelCanvas c, int x, int y, Color col)
    {
        if (x < 0 || y < 0 || x >= c.W || y >= c.H) return;
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            if (x + dx >= 0 && y + dy >= 0 && x + dx < c.W && y + dy < c.H && c.Get(x + dx, y + dy).A < 0.5f)
                c.Set(x + dx, y + dy, new Color(col.R, col.G, col.B, 0.30f));
        c.Set(x, y, col.Lightened(0.35f));
    }

    private static void Tube(PixelCanvas c, Color col, params (int x0, int y0, int x1, int y1)[] segs)
    {
        foreach (var s in segs)
        {
            int n = Math.Max(Math.Abs(s.x1 - s.x0), Math.Abs(s.y1 - s.y0));
            for (int k = 0; k <= n; k++)
                Glow(c, n == 0 ? s.x0 : s.x0 + (s.x1 - s.x0) * k / n, n == 0 ? s.y0 : s.y0 + (s.y1 - s.y0) * k / n, col);
        }
    }

    private static readonly Dictionary<char, string> Font5 = new()
    {
        ['A'] = "01110100011000111111100011000110001", ['B'] = "11110100011000111110100011000111110", ['C'] = "01111100001000010000100001000001111",
        ['D'] = "11110100011000110001100011000111110", ['E'] = "11111100001000011110100001000011111", ['F'] = "11111100001000011110100001000010000",
        ['H'] = "10001100011000111111100011000110001", ['I'] = "11111001000010000100001000010011111", ['L'] = "10000100001000010000100001000011111",
        ['N'] = "10001110011010110101100111000110001", ['O'] = "01110100011000110001100011000101110", ['P'] = "11110100011000111110100001000010000",
        ['R'] = "11110100011000111110101001001010001", ['T'] = "11111001000010000100001000010000100", ['U'] = "10001100011000110001100011000101110",
        ['2'] = "01110100010000100110010001000011111", ['4'] = "00010001100101010010111110001000010", ['7'] = "11111000010001000100001000100001000",
        ['/'] = "00001000010001000100010001000010000",
    };

    /// <summary>Texte en tubes néon, police 5x7.</summary>
    private static void Text(PixelCanvas c, int x, int y, string s, Color col)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (!Font5.TryGetValue(s[i], out var g)) continue;
            for (int r = 0; r < 7; r++)
                for (int k = 0; k < 5; k++)
                    if (g[r * 5 + k] == '1') Glow(c, x + i * 6 + k, y + r, col);
        }
    }

    private static Color Sh(Color c, float k) => new(c.R * k, c.G * k, c.B * k);

    private static readonly Dictionary<char, int> Font = new()
    {
        ['A'] = 0b010_101_111_101_101, ['B'] = 0b110_101_110_101_110, ['C'] = 0b011_100_100_100_011, ['D'] = 0b110_101_101_101_110,
        ['E'] = 0b111_100_110_100_111, ['H'] = 0b101_101_111_101_101, ['I'] = 0b111_010_010_010_111, ['L'] = 0b100_100_100_100_111,
        ['N'] = 0b101_111_111_101_101, ['O'] = 0b111_101_101_101_111, ['P'] = 0b110_101_110_100_100, ['R'] = 0b110_101_110_101_101,
        ['T'] = 0b111_010_010_010_010, ['U'] = 0b101_101_101_101_111, ['2'] = 0b110_001_010_100_111, ['4'] = 0b101_101_111_001_001,
    };

    /// <summary>Lettre 3x5 dessinée en double hauteur, cœur clair comme un tube néon.</summary>
    private static void Glyph(PixelCanvas c, int x, int y, char ch, Color col)
    {
        if (!Font.TryGetValue(ch, out int bits)) return;
        for (int r = 0; r < 5; r++)
            for (int k = 0; k < 3; k++)
                if ((bits >> ((4 - r) * 3 + (2 - k)) & 1) != 0)
                {
                    c.Set(x + k, y + r * 2, col.Lightened(0.45f));
                    c.Set(x + k, y + r * 2 + 1, col);
                }
    }

    private static void FootShadow(PixelCanvas c, int w, int hgt, int inset = 1)
        => c.Rect(inset, hgt - 5, w - inset * 2, 4, Shadow);

    public static void Register()
    {
        // ---------------- Hôpital
        Def("hospital_bed", 1, 2, 4, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 3, 14, 26, 4, new Color(0.82f, 0.84f, 0.86f), MetalC);
            c.Rect(3, 4, 10, 5, new Color(0.95f, 0.95f, 0.97f));          // oreiller
            c.Rect(2, 12, 12, 16, new Color(0.55f, 0.68f, 0.72f));         // drap
            c.HLine(2, 13, 12, new Color(0.7f, 0.8f, 0.84f));
            c.VLine(1, 10, 28, MetalC.Darkened(0.3f)); c.VLine(14, 10, 28, MetalC.Darkened(0.3f));
        });
        Def("curtain", 1, 1, 14, (c, w, h) =>
        {
            c.HLine(0, 15, 1, MetalC);
            for (int x = 1; x < 15; x++)
            {
                var col = new Color(0.45f, 0.62f, 0.6f).Darkened(x % 3 == 0 ? 0.25f : 0f);
                c.VLine(x, 2, h - 6 + (x % 2), col);
            }
            c.Rect(1, h - 4, 14, 2, Shadow);
        });
        Def("op_table", 1, 2, 10, (c, w, h) =>
        {
            FootShadow(c, w, h);
            c.Rect(6, 22, 4, 12, MetalC.Darkened(0.3f));
            Box(c, 2, 8, 12, 18, 3, new Color(0.28f, 0.5f, 0.42f), MetalC);
            c.Rect(5, 12, 6, 10, new Color(0.35f, 0.58f, 0.5f));
            c.Disc(8, 5, 5, new Color(0.85f, 0.88f, 0.9f));                  // scialytique
            c.Disc(8, 5, 3, new Color(1f, 1f, 0.92f));
        });
        Def("med_cabinet", 1, 1, 14, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 2, 14, 4, h - 8, new Color(0.85f, 0.86f, 0.88f), new Color(0.72f, 0.74f, 0.76f));
            c.Rect(6, 10, 4, 1, new Color(0.8f, 0.1f, 0.1f)); c.Rect(7, 8, 2, 5, new Color(0.8f, 0.1f, 0.1f));
            c.VLine(8, 14, h - 4, new Color(0.5f, 0.5f, 0.52f));
        });
        Def("iv_stand", 1, 1, 14, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 4, 1.5f, Shadow);
            c.VLine(8, 3, h - 3, MetalC);
            c.Rect(5, 3, 4, 6, new Color(0.7f, 0.85f, 0.9f, 0.85f));
            c.HLine(5, 11, h - 3, MetalC.Darkened(0.3f));
        });
        Def("stretcher", 1, 2, 4, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 2, 4, 12, 24, 3, new Color(0.75f, 0.75f, 0.72f), MetalC.Darkened(0.2f));
            c.Ellipse(9, 16, 3, 4, new Color(0.45f, 0.05f, 0.04f, 0.85f));
        });

        // ---------------- Bureaux / commissariat
        Def("desk", 2, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 6, 30, 8, 7, WoodC.Lightened(0.1f), WoodC.Darkened(0.2f));
            c.Rect(11, 0, 10, 7, new Color(0.12f, 0.12f, 0.14f));          // moniteur
            c.Rect(12, 1, 8, 5, new Color(0.18f, 0.32f, 0.42f));
            c.Rect(15, 7, 2, 2, new Color(0.12f, 0.12f, 0.14f));
            c.Rect(11, 10, 9, 2, new Color(0.2f, 0.2f, 0.22f));             // clavier
            c.Rect(3, 8, 5, 4, new Color(0.85f, 0.85f, 0.8f));              // papiers
            c.Rect(24, 8, 4, 3, new Color(0.75f, 0.75f, 0.7f));
        });
        Def("chair", 1, 1, 6, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 5, 2, Shadow);
            c.Rect(4, 2, 8, 6, new Color(0.18f, 0.18f, 0.2f));
            c.Rect(4, 8, 8, 6, new Color(0.25f, 0.25f, 0.28f));
            c.VLine(8, 14, h - 3, new Color(0.15f, 0.15f, 0.15f));
        });
        Def("filing", 1, 1, 12, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 2, 1, 12, 4, h - 6, new Color(0.5f, 0.52f, 0.5f), new Color(0.4f, 0.42f, 0.4f));
            for (int y = 7; y < h - 4; y += 5) { c.HLine(3, 12, y, new Color(0.3f, 0.3f, 0.3f)); c.HLine(7, 8, y + 2, new Color(0.7f, 0.7f, 0.7f)); }
        });
        Def("locker", 1, 1, 14, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 14, 4, h - 6, new Color(0.35f, 0.42f, 0.38f), new Color(0.28f, 0.34f, 0.3f));
            c.VLine(8, 6, h - 5, new Color(0.18f, 0.22f, 0.2f));
            for (int y = 8; y < 12; y += 2) { c.HLine(3, 6, y, new Color(0.18f, 0.22f, 0.2f)); c.HLine(10, 13, y, new Color(0.18f, 0.22f, 0.2f)); }
        });
        Def("water_cooler", 1, 1, 14, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 5, 2, Shadow);
            Box(c, 4, 12, 8, 3, h - 18, new Color(0.85f, 0.85f, 0.85f), new Color(0.7f, 0.7f, 0.72f));
            c.Ellipse(8, 7, 4, 6, new Color(0.35f, 0.6f, 0.85f, 0.85f));
            c.Set(6, 4, new Color(0.8f, 0.9f, 1f));
        });
        Def("plant", 1, 1, 12, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 5, 2, Shadow);
            Box(c, 4, h - 12, 8, 2, 7, new Color(0.45f, 0.3f, 0.22f), new Color(0.35f, 0.22f, 0.15f));
            var rng = new Rng(h);
            for (int i = 0; i < 26; i++)
            {
                int x = rng.Range(2, 13), y = rng.Range(1, h - 12);
                c.Set(x, y, rng.Chance(0.5f) ? new Color(0.2f, 0.42f, 0.2f) : new Color(0.12f, 0.3f, 0.14f));
                c.Set(x, y + 1, new Color(0.1f, 0.25f, 0.1f));
            }
        });
        Def("counter", 1, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h, 0);
            Box(c, 0, 4, 16, 7, 9, new Color(0.55f, 0.5f, 0.42f), new Color(0.32f, 0.27f, 0.2f));
            c.HLine(0, 15, 14, new Color(0.25f, 0.2f, 0.15f));
        });
        Def("bench", 2, 1, 6, (c, w, h) =>
        {
            FootShadow(c, w, h);
            for (int i = 0; i < 4; i++)
            {
                int x = 1 + i * 8;
                c.Rect(x, 3, 6, 5, new Color(0.22f, 0.35f, 0.5f));
                c.Rect(x, 8, 6, 5, new Color(0.28f, 0.42f, 0.58f));
            }
            c.HLine(1, 30, 14, MetalC.Darkened(0.3f));
        });
        Def("vending", 1, 1, 18, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 14, 4, h - 6, new Color(0.6f, 0.12f, 0.12f), new Color(0.48f, 0.08f, 0.08f));
            c.Rect(3, 7, 7, 14, new Color(0.25f, 0.4f, 0.5f));
            for (int y = 8; y < 21; y += 3) c.HLine(4, 8, y, new Color(0.8f, 0.7f, 0.3f));
            c.Rect(11, 9, 2, 4, new Color(0.15f, 0.15f, 0.15f));
        });

        // ---------------- Habitations
        Def("bed", 1, 2, 4, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 2, 14, 27, 4, new Color(0.3f, 0.2f, 0.12f), new Color(0.22f, 0.14f, 0.08f));
            c.Rect(2, 3, 12, 25, new Color(0.75f, 0.73f, 0.68f));
            c.Rect(3, 4, 10, 5, new Color(0.9f, 0.9f, 0.86f));
            c.Rect(2, 12, 12, 16, new Color(0.45f, 0.22f, 0.25f));
            c.HLine(2, 13, 12, new Color(0.6f, 0.3f, 0.32f));
        });
        Def("cell_bed", 1, 2, 3, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 3, 4, 10, 24, 3, new Color(0.45f, 0.45f, 0.42f), MetalC.Darkened(0.35f));
            c.Rect(4, 5, 8, 4, new Color(0.65f, 0.65f, 0.6f));
        });
        Def("sofa", 2, 1, 7, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Color f = new(0.35f, 0.25f, 0.2f);
            Box(c, 1, 1, 30, 6, 4, f.Darkened(0.1f), f.Darkened(0.3f));
            Box(c, 1, 7, 30, 8, 6, f, f.Darkened(0.35f));
            c.VLine(16, 7, 14, f.Darkened(0.3f));
            c.Rect(1, 5, 3, 13, f.Darkened(0.15f)); c.Rect(28, 5, 3, 13, f.Darkened(0.15f));
        });
        Def("tv", 2, 1, 12, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 2, 12, 28, 4, 7, WoodC, WoodC.Darkened(0.3f));
            c.Rect(6, 0, 20, 12, new Color(0.08f, 0.08f, 0.09f));
            c.Rect(7, 1, 18, 10, new Color(0.12f, 0.14f, 0.18f));
            c.Line(8, 9, 12, 2, new Color(0.3f, 0.35f, 0.4f, 0.6f));
        });
        Def("table", 2, 2, 6, (c, w, h) =>
        {
            c.Ellipse(16, h - 8, 14, 6, Shadow);
            Color ch = new(0.3f, 0.2f, 0.12f);
            c.Rect(5, 0, 6, 6, ch); c.Rect(21, 0, 6, 6, ch);
            Box(c, 3, 6, 26, 16, 5, WoodC.Lightened(0.08f), WoodC.Darkened(0.3f));
            c.Rect(10, 10, 5, 4, new Color(0.8f, 0.8f, 0.78f));
            c.Rect(5, h - 10, 6, 7, ch); c.Rect(21, h - 10, 6, 7, ch);
        });
        Def("kitchen", 1, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h, 0);
            Box(c, 0, 3, 16, 9, 9, new Color(0.6f, 0.6f, 0.58f), new Color(0.42f, 0.36f, 0.3f));
            c.Disc(5, 7, 2.2f, new Color(0.15f, 0.15f, 0.15f)); c.Disc(11, 7, 2.2f, new Color(0.15f, 0.15f, 0.15f));
            c.HLine(1, 14, 15, new Color(0.3f, 0.25f, 0.2f));
        });
        Def("sink", 1, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h, 0);
            Box(c, 0, 3, 16, 9, 9, new Color(0.6f, 0.6f, 0.58f), new Color(0.42f, 0.36f, 0.3f));
            c.Rect(3, 5, 10, 6, new Color(0.7f, 0.74f, 0.78f)); c.Rect(4, 6, 8, 4, new Color(0.45f, 0.5f, 0.55f));
        });
        Def("fridge", 1, 1, 16, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 14, 5, h - 7, new Color(0.88f, 0.88f, 0.86f), new Color(0.75f, 0.75f, 0.73f));
            c.HLine(1, 14, 14, new Color(0.55f, 0.55f, 0.55f));
            c.VLine(12, 8, 12, new Color(0.5f, 0.5f, 0.5f)); c.VLine(12, 16, 22, new Color(0.5f, 0.5f, 0.5f));
        });
        Def("toilet", 1, 1, 6, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 5, 2, Shadow);
            Box(c, 4, 1, 8, 4, 4, new Color(0.88f, 0.9f, 0.9f), new Color(0.75f, 0.77f, 0.78f));
            c.Ellipse(8, 13, 4, 4.5f, new Color(0.88f, 0.9f, 0.9f));
            c.Ellipse(8, 13, 2.5f, 3f, new Color(0.45f, 0.55f, 0.6f));
        });
        Def("bathtub", 1, 2, 5, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 2, 14, 26, 5, new Color(0.88f, 0.9f, 0.9f), new Color(0.75f, 0.77f, 0.78f));
            c.Rect(3, 4, 10, 22, new Color(0.62f, 0.7f, 0.74f));
        });
        Def("wardrobe", 2, 1, 18, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 30, 5, h - 7, WoodC.Lightened(0.05f), WoodC.Darkened(0.15f));
            c.VLine(16, 7, h - 6, WoodC.Darkened(0.5f));
            c.Set(14, 16, new Color(0.8f, 0.7f, 0.4f)); c.Set(18, 16, new Color(0.8f, 0.7f, 0.4f));
        });
        Def("bookshelf", 2, 1, 18, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 30, 4, h - 6, WoodC, WoodC.Darkened(0.35f));
            var rng = new Rng(77);
            for (int y = 7; y < h - 6; y += 6)
            {
                for (int x = 3; x < 29; x += 2)
                    c.Rect(x, y, 2, 5, Color.FromHsv(rng.Float(), 0.5f, 0.45f));
                c.HLine(2, 29, y + 5, WoodC.Darkened(0.5f));
            }
        });
        Def("rug", 2, 2, 0, (c, w, h) =>
        {
            c.Rect(3, 4, 26, 24, new Color(0.38f, 0.16f, 0.14f));
            c.RectOutline(4, 5, 24, 22, new Color(0.62f, 0.5f, 0.3f));
            c.RectOutline(7, 8, 18, 16, new Color(0.25f, 0.12f, 0.15f));
        }, blocks: false, floor: true);

        // ---------------- Commerces / entrepôts
        Def("shelf", 2, 1, 14, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 30, 5, h - 7, MetalC, MetalC.Darkened(0.3f));
            var rng = new Rng(13);
            for (int y = 8; y < h - 6; y += 5)
            {
                for (int x = 3; x < 29; x += 3)
                    if (rng.Chance(0.7f)) c.Rect(x, y, 2, 3, Color.FromHsv(rng.Float(), 0.55f, 0.55f));
                c.HLine(2, 29, y + 3, MetalC.Darkened(0.5f));
            }
        });
        Def("crate", 1, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 2, 14, 9, 11, new Color(0.55f, 0.42f, 0.25f), new Color(0.42f, 0.3f, 0.17f));
            c.Line(2, 12, 13, 21, new Color(0.3f, 0.2f, 0.1f));
            c.HLine(1, 14, 6, new Color(0.38f, 0.28f, 0.15f));
        });
        Def("pallet", 1, 1, 6, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, h - 7, 14, 2, 3, new Color(0.5f, 0.38f, 0.22f), new Color(0.38f, 0.28f, 0.15f));
            Box(c, 2, 2, 12, 6, 7, new Color(0.62f, 0.52f, 0.36f), new Color(0.48f, 0.4f, 0.27f));
            c.VLine(8, 2, 14, new Color(0.75f, 0.7f, 0.55f));
        });
        Def("dumpster", 2, 1, 10, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 30, 9, 13, new Color(0.2f, 0.33f, 0.24f), new Color(0.15f, 0.25f, 0.18f));
            c.HLine(2, 29, 5, new Color(0.12f, 0.2f, 0.14f));
            c.Rect(4, 14, 6, 4, new Color(0.1f, 0.16f, 0.12f));
        });
        Def("trashbags", 1, 1, 5, (c, w, h) =>
        {
            c.Ellipse(8, h - 4, 7, 3, Shadow);
            c.Ellipse(5, h - 9, 4, 4, new Color(0.12f, 0.12f, 0.13f));
            c.Ellipse(11, h - 8, 4, 4.5f, new Color(0.15f, 0.15f, 0.17f));
            c.Ellipse(8, h - 13, 3.5f, 3.5f, new Color(0.1f, 0.1f, 0.11f));
            c.Set(10, h - 11, new Color(0.35f, 0.35f, 0.38f));
        });
        Def("trashcan", 1, 1, 8, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 5, 2, Shadow);
            c.Rect(4, 5, 8, h - 8, new Color(0.32f, 0.34f, 0.33f));
            c.Ellipse(8, 5, 4, 2, new Color(0.42f, 0.44f, 0.43f));
            for (int x = 5; x < 12; x += 2) c.VLine(x, 7, h - 5, new Color(0.25f, 0.27f, 0.26f));
        });

        // ---------------- Butin
        Def("ammo", 1, 1, 6, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 3, 14, 8, 8, new Color(0.3f, 0.36f, 0.22f), new Color(0.22f, 0.27f, 0.16f));
            c.Rect(4, 14, 8, 2, new Color(0.85f, 0.75f, 0.2f));
            c.HLine(1, 14, 6, new Color(0.18f, 0.22f, 0.13f));
        }, blocks: false, loot: LootType.Ammo);
        Def("materials", 1, 1, 5, (c, w, h) =>
        {
            FootShadow(c, w, h);
            for (int i = 0; i < 4; i++)
            {
                int y = h - 7 - i * 3;
                c.Rect(1 + (i % 2), y, 14, 2, new Color(0.55f, 0.4f, 0.24f).Lightened(i * 0.03f));
                c.HLine(1 + (i % 2), 14 + (i % 2), y + 2, new Color(0.3f, 0.2f, 0.1f));
            }
        }, blocks: false, loot: LootType.Materials);
        Def("medkit", 1, 1, 4, (c, w, h) =>
        {
            FootShadow(c, w, h, 3);
            Box(c, 3, 6, 10, 6, 5, new Color(0.9f, 0.9f, 0.88f), new Color(0.75f, 0.75f, 0.72f));
            c.Rect(7, 7, 2, 4, new Color(0.85f, 0.1f, 0.1f)); c.Rect(6, 8, 4, 2, new Color(0.85f, 0.1f, 0.1f));
        }, blocks: false, loot: LootType.Medkit);

        // ---------------- Extérieur
        Def("lamp", 1, 1, 58, (c, w, h) => StreetLamp(c, h, true));
        Def("lamp_broken", 1, 1, 58, (c, w, h) => StreetLamp(c, h, false));
        Def("hydrant", 1, 1, 6, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 4, 2, Shadow);
            c.Rect(6, 6, 5, h - 9, new Color(0.6f, 0.12f, 0.1f));
            c.Ellipse(8.5f, 6, 3, 2, new Color(0.7f, 0.18f, 0.14f));
            c.HLine(4, 12, 10, new Color(0.5f, 0.1f, 0.08f));
        });
        Def("barrier", 2, 1, 8, (c, w, h) =>
        {
            c.Rect(2, h - 4, 28, 3, Shadow);
            c.VLine(3, 4, h - 3, MetalC); c.VLine(28, 4, h - 3, MetalC);
            for (int x = 2; x < 30; x++)
            {
                bool red = ((x / 4) % 2) == 0;
                c.Set(x, 5, red ? new Color(0.7f, 0.12f, 0.1f) : new Color(0.85f, 0.85f, 0.82f));
                c.Set(x, 6, red ? new Color(0.55f, 0.1f, 0.08f) : new Color(0.7f, 0.7f, 0.68f));
                c.Set(x, 7, red ? new Color(0.7f, 0.12f, 0.1f) : new Color(0.85f, 0.85f, 0.82f));
            }
        });
        Def("cone", 1, 1, 6, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 4, 1.5f, Shadow);
            for (int y = 4; y < h - 3; y++)
            {
                int hw = 1 + (y - 4) / 3;
                c.HLine(8 - hw, 8 + hw, y, (y / 3) % 2 == 0 ? new Color(0.85f, 0.4f, 0.1f) : new Color(0.9f, 0.9f, 0.85f));
            }
        });
        Def("debris", 1, 1, 0, (c, w, h) =>
        {
            var rng = new Rng(9);
            for (int i = 0; i < 9; i++) c.Rect(rng.Range(1, 13), rng.Range(2, 13), rng.Range(1, 3), rng.Range(1, 2), new Color(0.33f, 0.31f, 0.29f).Lightened(rng.Range(-0.1f, 0.1f)));
            c.Rect(3, 9, 6, 2, new Color(0.75f, 0.75f, 0.7f, 0.8f)); // papier
        }, blocks: false, floor: true);
        Def("fountain", 3, 3, 14, (c, w, h) =>
        {
            c.Ellipse(24, h - 22, 23, 18, Shadow);
            c.Ellipse(24, h - 24, 22, 17, new Color(0.4f, 0.39f, 0.37f));
            c.Ellipse(24, h - 26, 19, 14, new Color(0.13f, 0.17f, 0.21f));
            c.Ellipse(24, h - 26, 6, 5, new Color(0.45f, 0.44f, 0.42f));
            c.Rect(21, 8, 6, h - 34, new Color(0.5f, 0.5f, 0.47f));
            c.Disc(24, 8, 4, new Color(0.55f, 0.55f, 0.52f));
            c.Set(10, h - 28, new Color(0.4f, 0.5f, 0.6f));
        });
        Def("planter", 2, 1, 8, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 6, 30, 6, 7, new Color(0.45f, 0.44f, 0.42f), new Color(0.35f, 0.34f, 0.32f));
            var rng = new Rng(4);
            for (int i = 0; i < 40; i++) c.Set(rng.Range(3, 28), rng.Range(0, 10), rng.Chance(0.5f) ? new Color(0.18f, 0.32f, 0.16f) : new Color(0.1f, 0.22f, 0.1f));
        });

        // ---------------- Mobilier d'ensemble (salons, halls, bureaux)
        Def("armchair", 1, 1, 7, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 6, 2, Shadow);
            Color f = new(0.30f, 0.34f, 0.42f);
            Box(c, 2, 1, 12, 5, 5, f.Darkened(0.1f), f.Darkened(0.3f));
            Box(c, 2, 8, 12, 6, 6, f.Lightened(0.08f), f.Darkened(0.35f));
            c.Rect(1, 6, 3, 12, f.Darkened(0.15f)); c.Rect(12, 6, 3, 12, f.Darkened(0.15f));
        });
        Def("coffee_table", 1, 1, 3, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 7, 2.5f, Shadow);
            Box(c, 1, 5, 14, 8, 3, WoodC.Lightened(0.15f), WoodC.Darkened(0.3f));
            c.Rect(4, 7, 4, 3, new Color(0.85f, 0.85f, 0.8f)); c.Rect(10, 8, 2, 2, new Color(0.7f, 0.2f, 0.15f));
        });
        Def("nightstand", 1, 1, 6, (c, w, h) =>
        {
            FootShadow(c, w, h, 3);
            Box(c, 3, 6, 10, 6, 8, WoodC.Lightened(0.05f), WoodC.Darkened(0.25f));
            c.HLine(4, 11, 16, WoodC.Darkened(0.5f));
            c.Rect(7, 2, 3, 4, new Color(0.9f, 0.8f, 0.55f)); c.VLine(8, 6, 7, MetalC.Darkened(0.3f)); // petite lampe
        });
        Def("floor_lamp", 1, 1, 18, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 4, 1.5f, Shadow);
            c.VLine(8, 9, h - 4, MetalC.Darkened(0.2f));
            c.HLine(6, 10, h - 4, MetalC.Darkened(0.4f));
            for (int y = 2; y < 9; y++) c.HLine(8 - 2 - (y - 2) / 3, 8 + 2 + (y - 2) / 3, y, new Color(1f, 0.86f, 0.55f).Darkened((8 - y) * 0.03f));
            c.HLine(5, 11, 9, new Color(0.75f, 0.6f, 0.35f));
        });
        Def("copier", 1, 1, 10, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 3, 14, 8, h - 13, new Color(0.82f, 0.83f, 0.84f), new Color(0.66f, 0.67f, 0.69f));
            c.Rect(3, 5, 8, 4, new Color(0.25f, 0.27f, 0.3f)); c.Set(12, 6, new Color(0.3f, 0.9f, 0.4f));
            c.HLine(2, 13, h - 8, new Color(0.45f, 0.46f, 0.48f));
        });
        Def("server_rack", 1, 1, 18, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 2, 1, 12, 5, h - 7, new Color(0.2f, 0.21f, 0.23f), new Color(0.12f, 0.13f, 0.15f));
            var rng = new Rng(21);
            for (int y = 8; y < h - 4; y += 3)
            {
                c.HLine(3, 12, y, new Color(0.22f, 0.23f, 0.26f));
                c.Set(4, y + 1, rng.Chance(0.7f) ? new Color(0.2f, 0.95f, 0.4f) : new Color(0.95f, 0.6f, 0.15f));
                if (rng.Chance(0.5f)) c.Set(6, y + 1, new Color(0.3f, 0.6f, 1f));
            }
        });
        Def("whiteboard", 2, 1, 16, (c, w, h) =>
        {
            c.Rect(3, h - 4, 26, 2, Shadow);
            c.VLine(5, 16, h - 3, MetalC.Darkened(0.2f)); c.VLine(26, 16, h - 3, MetalC.Darkened(0.2f));
            c.Rect(2, 1, 28, 16, MetalC.Darkened(0.35f));
            c.Rect(3, 2, 26, 14, new Color(0.92f, 0.93f, 0.92f));
            c.Line(6, 12, 13, 6, new Color(0.15f, 0.3f, 0.75f)); c.Line(13, 6, 19, 10, new Color(0.15f, 0.3f, 0.75f)); c.Line(19, 10, 26, 4, new Color(0.8f, 0.15f, 0.15f));
            c.HLine(6, 14, 14, new Color(0.2f, 0.2f, 0.22f));
        });
        Def("palm", 1, 1, 22, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 6, 2, Shadow);
            Box(c, 4, h - 13, 8, 2, 8, new Color(0.55f, 0.53f, 0.5f), new Color(0.4f, 0.38f, 0.36f));
            c.VLine(8, 10, h - 12, new Color(0.3f, 0.22f, 0.12f));
            var rng = new Rng(52);
            for (int k = 0; k < 9; k++)
            {
                float a = k / 9f * Mathf.Tau;
                c.Line(8, 10, 8 + (int)(Mathf.Cos(a) * 7), 8 + (int)(Mathf.Sin(a) * 6), rng.Chance(0.5f) ? new Color(0.16f, 0.4f, 0.2f) : new Color(0.1f, 0.3f, 0.14f));
            }
        });
        Def("reception", 3, 1, 9, (c, w, h) =>
        {
            FootShadow(c, w, h, 0);
            Box(c, 0, 4, 48, 7, 10, new Color(0.62f, 0.6f, 0.56f), new Color(0.26f, 0.24f, 0.26f));
            c.HLine(0, 47, 13, new Color(0.75f, 0.6f, 0.3f));                       // liseré laiton
            c.Rect(18, 0, 10, 6, new Color(0.1f, 0.1f, 0.12f)); c.Rect(19, 1, 8, 4, new Color(0.2f, 0.35f, 0.45f)); // écran
            c.Rect(6, 6, 5, 3, new Color(0.88f, 0.88f, 0.84f)); c.Rect(36, 5, 3, 4, new Color(0.7f, 0.2f, 0.2f));
        });
        Def("bed_double", 2, 2, 4, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 2, 30, 27, 4, new Color(0.3f, 0.2f, 0.12f), new Color(0.22f, 0.14f, 0.08f));
            c.Rect(2, 3, 28, 25, new Color(0.78f, 0.76f, 0.7f));
            c.Rect(4, 4, 10, 5, new Color(0.92f, 0.92f, 0.88f)); c.Rect(18, 4, 10, 5, new Color(0.92f, 0.92f, 0.88f));
            c.Rect(2, 12, 28, 16, new Color(0.24f, 0.32f, 0.45f));
            c.HLine(2, 29, 12, new Color(0.36f, 0.46f, 0.6f));
        });
        Def("mailboxes", 2, 1, 14, (c, w, h) =>
        {
            FootShadow(c, w, h);
            Box(c, 1, 1, 30, 3, h - 6, MetalC.Lightened(0.1f), MetalC.Darkened(0.15f));
            for (int y = 6; y < h - 5; y += 5)
                for (int x = 3; x < 29; x += 5) { c.RectOutline(x, y, 4, 4, MetalC.Darkened(0.5f)); c.Set(x + 2, y + 2, new Color(0.15f, 0.15f, 0.16f)); }
        });

        Def("pillar", 1, 1, GameConst.GroundWall - 6, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 7, 2.5f, Shadow);
            Color stone = new(0.72f, 0.70f, 0.66f);
            c.Rect(3, 0, 10, 4, stone.Lightened(0.12f)); c.HLine(3, 12, 4, stone.Darkened(0.35f));      // chapiteau
            for (int x = 4; x <= 11; x++)
                c.VLine(x, 5, h - 8, x < 6 ? stone.Lightened(0.08f) : x > 9 ? stone.Darkened(0.3f) : (x % 2 == 0 ? stone : stone.Darkened(0.08f))); // fût cannelé
            c.Rect(3, h - 8, 10, 5, stone.Darkened(0.15f)); c.HLine(3, 12, h - 8, stone.Lightened(0.15f)); // base
        });

        // ---------------- Escaliers (liaison verticale entre niveaux, non bloquants)
        Def("stairs_up", 1, 1, 0, (c, w, h) =>
        {
            for (int s = 0; s < 6; s++)
            {
                int y = 14 - s * 2 - 1;
                float l = 0.32f + s * 0.06f;
                c.Rect(1, y, 14, 2, new Color(l, l * 0.92f, l * 0.85f));
                c.HLine(1, 14, y + 1, new Color(l * 0.6f, l * 0.55f, l * 0.5f));
            }
            c.VLine(0, 1, 15, new Color(0.2f, 0.2f, 0.22f)); c.VLine(15, 1, 15, new Color(0.2f, 0.2f, 0.22f));
            c.Set(7, 3, new Color(0.9f, 0.9f, 0.8f)); c.Set(6, 4, new Color(0.9f, 0.9f, 0.8f)); c.Set(8, 4, new Color(0.9f, 0.9f, 0.8f)); // flèche montante
        }, blocks: false, floor: true);
        Def("stairs_down", 1, 1, 0, (c, w, h) =>
        {
            c.Rect(1, 1, 14, 14, new Color(0.04f, 0.04f, 0.05f));
            for (int s = 0; s < 4; s++) c.HLine(2, 13, 12 - s * 3, new Color(0.14f + s * 0.03f, 0.13f + s * 0.03f, 0.12f + s * 0.03f));
            c.RectOutline(0, 0, 16, 16, new Color(0.42f, 0.44f, 0.46f)); // garde-corps
            c.Set(7, 12, new Color(0.9f, 0.9f, 0.8f)); c.Set(6, 11, new Color(0.9f, 0.9f, 0.8f)); c.Set(8, 11, new Color(0.9f, 0.9f, 0.8f)); // flèche descendante
        }, blocks: false, floor: true);

        // ---------------- Volées d'escalier (2 cellules) : on les gravit à pied.
        foreach (var (suffix, rise) in new[] { ("", GameConst.StoreyHeight), ("_g", GameConst.Elev(1)) })
        {
            Staircase("stairs_up_n" + suffix, true, rise);
            Staircase("stairs_up_s" + suffix, false, rise);
        }
        Flight("stairs_dn_n", false, true); Flight("stairs_dn_s", false, false);

        // ---------------- Parking souterrain
        // Rampe : une pente douce et continue (pas de marches), béton strié contre le dérapage, chasse-roues sur les côtés.
        // up : vue du sous-sol (elle monte vers la rue). Sinon vue de la rue : une trémie qui s'enfonce — la paroi du fond
        // se découvre à mesure que la pente descend, les voiles y portent une ombre en biseau, le pied se perd dans le noir.
        foreach (int rwd in new[] { 3, 4 })
        foreach (int rlen in new[] { 6, 9, 12 })
            foreach (char dir in "nsew")
                foreach (bool up in new[] { true, false })
                {
                    bool horiz = dir is 'e' or 'w';
                    int len = rlen;
                    Def($"{(up ? "ramp_up_" : "ramp_dn_")}{dir}{rlen}_{rwd}", horiz ? rlen : rwd, horiz ? rwd : rlen, 0, (c, w, h) =>
                    {
                        int L = len * 16, V = (horiz ? h : w) - 1;                // V : dernier pixel en travers
                        const float Sink = 20f;                                   // enfoncement apparent au pied de la rampe (px)
                        Color Conc(float k) => new(k, k * 0.99f, k * 0.96f);
                        Color yellow = new(0.85f, 0.68f, 0.1f);
                        // Surface de la rampe : u = distance depuis le haut (côté rue), v = position en travers (0..31).
                        Color Surface(float u, float v, float shade)
                        {
                            float q = Mathf.Clamp(u / (L - 1f), 0f, 1f);
                            float l = up ? 0.44f - 0.12f * (1f - q) : 0.44f * (1f - 0.62f * q);
                            int ui = (int)u, vi = (int)v;
                            float k = l + (Rng.Hash01(ui, vi, 4242) - 0.5f) * 0.03f;
                            if ((ui + (vi >> 1)) % 6 == 0) k *= 0.86f;            // stries en léger chevron
                            if (vi < 3 || vi > V - 3) k = l * (vi == 2 || vi == V - 2 ? 0.55f : 1.3f); // chasse-roues
                            else if (vi < 5 || vi > V - 5) k *= 0.8f;             // pied des voiles : un peu d'ombre
                            var col = Conc(k);
                            if ((vi == V / 2 || vi == V / 2 + 1) && ui % 12 < 6) col = yellow * (0.35f + l);
                            if (ui < 3 && vi >= 3 && vi <= V - 3) col = (ui + vi) / 3 % 2 == 0 ? yellow : new Color(0.08f, 0.08f, 0.08f); // bande de vigilance
                            if (!up) col *= 1f - 0.55f * Mathf.SmoothStep(0.8f, 1f, q); // le pied se perd dans l'ombre du sous-sol
                            col *= shade; col.A = 1f;
                            return col;
                        }
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < w; x++)
                            {
                                if (up)
                                {
                                    float u0 = dir switch { 'n' => y, 's' => h - 1 - y, 'e' => w - 1 - x, _ => x };
                                    c.Set(x, y, Surface(u0, horiz ? y : x, 1f));
                                    continue;
                                }
                                if (horiz)
                                {
                                    // Trémie est-ouest : le voile du fond (nord) montre sa face, de plus en plus haute.
                                    float u = dir == 'e' ? w - 1 - x : x, q = u / (L - 1f);
                                    int face = Mathf.RoundToInt(q * Sink);
                                    if (y < face)
                                    {
                                        float g = y / Sink;
                                        var col = Conc(0.36f - 0.26f * g + (Rng.Hash01(x, y, 77) - 0.5f) * 0.03f);
                                        if (y == 0) col = Conc(0.52f);                                  // arête du voile
                                        if (x % 32 == 0) col = col.Darkened(0.3f);                      // joints de banche
                                        col *= 1f - 0.6f * Mathf.SmoothStep(0.75f, 1f, q); col.A = 1f;
                                        c.Set(x, y, col);
                                    }
                                    else
                                    {
                                        float v = y - face;
                                        // Ombre du voile sud, portée vers le fond : d'autant plus large que la rampe est basse.
                                        float sh = y > V - q * 18f ? 0.45f : y > V - 2 - q * 18f ? 0.7f : 1f;
                                        if (v < 2) sh *= 0.6f;                                          // pied de la paroi
                                        c.Set(x, y, Surface(u, v, sh));
                                    }
                                }
                                else if (dir == 's')
                                {
                                    // Entrée par le sud : la rampe file vers le fond et plonge sous la dalle, bouche de tunnel en haut.
                                    if (y < Sink)
                                    {
                                        float g = y / Sink;
                                        var col = y < 2 ? Conc(0.5f) : y < 5 ? Conc(0.26f) : Conc(0.02f + 0.07f * g * g);
                                        if (y >= 2 && (x < 2 || x > V - 2)) col = Conc(0.2f);
                                        col.A = 1f; c.Set(x, y, col);
                                    }
                                    else
                                    {
                                        float p = (y - Sink) / (1f - Sink / (L - 1f)), u = L - 1 - p, q = u / (L - 1f);
                                        float sh = x < q * 18f ? 0.45f : x < q * 18f + 2 ? 0.7f : 1f;   // ombre du voile ouest, en biseau
                                        c.Set(x, y, Surface(u, x, sh));
                                    }
                                }
                                else
                                {
                                    // Entrée par le nord : la rampe descend vers nous et disparaît sous le bord de la dalle.
                                    float u = y / (1f + Sink / (L - 1f)), q = u / (L - 1f);
                                    float sh = x < q * 18f ? 0.45f : x < q * 18f + 2 ? 0.7f : 1f;
                                    if (y > h - 5) sh *= 0.25f + 0.15f * (h - 1 - y);                   // ombre du bord de dalle
                                    c.Set(x, y, Surface(u, x, sh));
                                }
                            }
                    }, blocks: false, floor: true);
                }
        // Porte de garage basculante, relevée. De face : cadre d'acier, tablier nervuré basculé sous le linteau, bras de levage.
        foreach (int gw in new[] { 3, 4 })
        Def("garage_open" + gw, gw, 1, GameConst.GroundWall, (c, w, h) =>
        {
            int bot = h - 6, top = bot - GameConst.GroundWall;                      // la baie, du seuil au sommet du mur
            Color steel = new(0.46f, 0.48f, 0.52f), dark = new(0.16f, 0.17f, 0.19f);
            c.Rect(0, top, w, 5, new Color(0.40f, 0.40f, 0.39f)); c.HLine(0, w - 1, top, new Color(0.56f, 0.56f, 0.54f)); // linteau
            c.HLine(0, w - 1, top + 5, dark);
            for (int y = top + 6; y <= top + 19; y++)                               // tablier vu par en dessous, fuyant vers le fond
            {
                int k = y - top - 6, inset = k / 3;
                var col = (k % 4 == 3 ? steel.Darkened(0.45f) : steel).Darkened(0.12f + k * 0.03f);
                c.HLine(1 + inset, w - 2 - inset, y, col);
            }
            c.HLine(5, w - 6, top + 20, steel.Lightened(0.25f));                    // chant du tablier
            c.Rect(w / 2 - 2, top + 21, 4, 2, dark);                                // poignée
            for (int k = 0; k < 14; k++) { c.Set(2 + k / 4, top + 34 - k, steel.Darkened(0.2f)); c.Set(w - 3 - k / 4, top + 34 - k, steel.Darkened(0.2f)); } // bras
            for (int y = top + 6; y <= bot; y++)                                    // montants, bandes de vigilance en pied
            {
                bool haz = y > bot - 14;
                var col = haz ? ((y / 3) % 2 == 0 ? new Color(0.85f, 0.68f, 0.1f) : new Color(0.1f, 0.1f, 0.1f)) : steel.Darkened(0.3f);
                c.Set(0, y, col); c.Set(1, y, haz ? col : steel); c.Set(w - 1, y, col); c.Set(w - 2, y, haz ? col : steel.Darkened(0.45f));
            }
        }, blocks: false);
        // La même, sur une façade est ou ouest : on la voit par la tranche — linteau, et tablier à plat qui déborde côté rue.
        foreach (int gw in new[] { 3, 4 })
        Def("garage_open_side" + gw, 1, gw, GameConst.GroundWall, (c, w, h) =>
        {
            Color steel = new(0.46f, 0.48f, 0.52f);
            int y1 = h - GameConst.GroundWall - 1, y0 = y1 - Mathf.RoundToInt(gw * 16 * GameConst.Tilt) + 1; // la baie, à hauteur de linteau
            c.Rect(6, y0, 4, y1 - y0 + 1, new Color(0.42f, 0.42f, 0.41f)); c.VLine(6, y0, y1, new Color(0.56f, 0.56f, 0.54f));
            for (int x = 10; x <= 15; x++)
                for (int y = y0 + 1; y < y1; y++)
                    c.Set(x, y, ((y - y0) % 4 == 0 ? steel.Darkened(0.4f) : steel).Darkened((x - 10) * 0.04f));
            c.VLine(15, y0 + 1, y1 - 1, steel.Lightened(0.25f));
            c.Rect(6, y1 + 1, 10, 2, new Color(0.1f, 0.1f, 0.11f, 0.7f));           // dessous du tablier, dans l'ombre
        }, blocks: false);
        // Cabine d'ascenseur, vue en coupe : plancher (dalles à pastilles, seuil d'alu), paroi du fond (miroir, main
        // courante, platine de boutons, afficheur) et vantail de porte coulissant, vu à hauteur de plinthe.
        Def("lift_floor", 2, 2, 0, (c, w, h) =>
        {
            Color wall = new(0.36f, 0.37f, 0.41f), rubber = new(0.33f, 0.31f, 0.29f);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (x < 3 || x > w - 4) { c.Set(x, y, x == 2 || x == w - 3 ? wall.Darkened(0.45f) : x == 0 || x == w - 1 ? wall.Darkened(0.2f) : wall.Lightened(0.3f)); continue; } // parois latérales, vues par la tranche
                    float d = new Vector2((x - 15.5f) / 14f, (y - 14f) / 15f).Length();
                    var col = rubber.Lightened(Mathf.Clamp(0.22f * (1f - d), 0f, 0.22f));
                    if (x % 3 == 0 && y % 3 == 1) col = col.Lightened(0.16f);       // pastilles antidérapantes
                    if (y < 3) col = col.Darkened(0.35f - y * 0.1f);                // pied de la paroi du fond
                    if (x == 3 || x == w - 4) col = col.Darkened(0.3f);
                    c.Set(x, y, col);
                }
            c.Ellipse(15.5f, 14f, 9f, 8f, new Color(1f, 0.88f, 0.65f, 0.07f));      // halo du plafonnier
            for (int x = 3; x <= w - 4; x++)                                         // seuil rainuré
            {
                c.Set(x, h - 4, new Color(0.08f, 0.08f, 0.09f));
                for (int y = h - 3; y < h; y++) c.Set(x, y, x % 2 == 0 ? new Color(0.66f, 0.67f, 0.70f) : new Color(0.48f, 0.49f, 0.53f));
            }
        }, blocks: false, floor: true);
        Def("lift_back", 2, 1, 8, (c, w, h) =>
        {
            Color steel = new(0.56f, 0.58f, 0.62f), brass = new(0.80f, 0.63f, 0.30f);
            for (int y = 2; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var col = steel.Darkened(Rng.Hash01(x, 3, 47) * 0.08f);         // acier brossé, fil vertical
                    if (x < 2 || x > w - 3) col = steel.Darkened(0.38f);
                    if (y >= h - 4) col = col.Darkened(0.28f);                      // plinthe
                    c.Set(x, y, col);
                }
            c.HLine(0, w - 1, 2, steel.Lightened(0.3f)); c.HLine(0, w - 1, 3, steel.Darkened(0.5f));
            for (int y = 5; y <= 14; y++)                                           // miroir
                for (int x = 3; x <= 19; x++)
                {
                    float g = (y - 5) / 9f;
                    var col = new Color(0.46f - 0.14f * g, 0.57f - 0.16f * g, 0.66f - 0.16f * g);
                    if ((x + y) % 9 == 0 || (x + y) % 9 == 1 && y < 10) col = col.Lightened(0.35f);
                    c.Set(x, y, col);
                }
            c.RectOutline(2, 4, 19, 12, steel.Darkened(0.55f));
            c.HLine(3, 19, 17, brass); c.HLine(3, 19, 18, new Color(0, 0, 0, 0.45f)); // main courante
            c.Set(3, 18, brass.Darkened(0.3f)); c.Set(19, 18, brass.Darkened(0.3f));
            c.Rect(22, 3, 9, 7, new Color(0.03f, 0.03f, 0.04f));                    // afficheur d'étage
            c.RectOutline(21, 2, 11, 9, steel.Darkened(0.5f));
            c.Rect(23, 11, 7, 10, new Color(0.13f, 0.13f, 0.15f));                  // platine de boutons
            for (int i = 0; i < 4; i++)
            {
                c.Set(24, 12 + i * 2, new Color(0.75f, 0.75f, 0.72f)); c.Set(26, 12 + i * 2, new Color(0.75f, 0.75f, 0.72f));
                c.Set(28, 12 + i * 2, i == 1 ? new Color(1f, 0.7f, 0.2f) : new Color(0.75f, 0.75f, 0.72f));
            }
            c.Set(26, 20, new Color(0.9f, 0.2f, 0.15f));                            // arrêt d'urgence
        }, blocks: false);
        Def("lift_door", 1, 1, 8, (c, w, h) =>
        {
            Color steel = new(0.36f, 0.38f, 0.42f);
            for (int x = 0; x < 16; x++)
            {
                for (int y = h - 8; y < h - 6; y++) c.Set(x, y, steel.Lightened(0.25f));           // chant supérieur
                for (int y = h - 6; y < h; y++) c.Set(x, y, x % 5 == 2 ? steel.Darkened(0.25f) : steel.Darkened((y - h + 6) * 0.04f));
            }
            for (int y = h - 8; y < h; y++) { c.Set(15, y, new Color(0.05f, 0.05f, 0.06f)); c.Set(14, y, steel.Lightened(0.35f)); } // joint
            c.HLine(0, 15, h - 1, steel.Darkened(0.55f));
        }, blocks: false);
        Def("parapet", 1, 1, 9, (c, w, h) =>
        {   // muret de béton bordant la trémie
            c.Rect(0, h - 7, 16, 2, Shadow);
            Box(c, 0, 5, 16, 4, 9, new Color(0.58f, 0.58f, 0.56f), new Color(0.40f, 0.40f, 0.39f));
            c.HLine(0, 15, 5, new Color(0.7f, 0.7f, 0.68f));
        });
        Def("pillar_b", 1, 1, GameConst.WallHeight - 4, (c, w, h) =>
        {
            c.Ellipse(8, h - 3, 7, 2.5f, Shadow);
            Color con = new(0.50f, 0.50f, 0.48f);
            for (int x = 3; x <= 12; x++)
                c.VLine(x, 0, h - 4, x < 5 ? con.Lightened(0.1f) : x > 10 ? con.Darkened(0.32f) : con);
            c.HLine(3, 12, 0, con.Lightened(0.2f));
            for (int y = h - 16; y < h - 8; y++)                                   // bandes de signalisation
                for (int x = 3; x <= 12; x++)
                    c.Set(x, y, (x + y) / 3 % 2 == 0 ? new Color(0.85f, 0.68f, 0.1f) : new Color(0.1f, 0.1f, 0.1f));
            c.Rect(3, h - 4, 10, 1, con.Darkened(0.5f));
        });
        Def("bay_line", 1, 2, 0, (c, w, h) =>
        {   // place de stationnement : trait blanc usé de chaque côté
            for (int y = 1; y < h - 1; y++)
            {
                if (Rng.Hash01(0, y, 91) > 0.12f) c.Set(0, y, new Color(0.78f, 0.78f, 0.74f, 0.8f));
                if (Rng.Hash01(1, y, 91) > 0.12f) c.Set(15, y, new Color(0.78f, 0.78f, 0.74f, 0.8f));
            }
            for (int x = 6; x <= 9; x++) c.Set(x, 4, new Color(0.78f, 0.78f, 0.74f, 0.35f));
        }, blocks: false, floor: true);
        Def("park_arrow", 1, 1, 0, (c, w, h) =>
        {   // flèche de circulation peinte au sol
            var p = new Color(0.8f, 0.8f, 0.76f, 0.7f);
            c.HLine(3, 11, 8, p); c.HLine(3, 11, 7, p);
            for (int k = 0; k < 4; k++) { c.Set(12 - k, 7 - k, p); c.Set(12 - k, 8 + k, p); c.Set(13 - k, 7 - k, p); c.Set(13 - k, 8 + k, p); }
        }, blocks: false, floor: true);

        // ---------------- Enseignes au néon (accrochées en haut du mur du rez-de-chaussée, vues de face)
        Color pink = new(1f, 0.18f, 0.55f), cyan = new(0.15f, 0.9f, 1f), red = new(1f, 0.16f, 0.1f), green = new(0.3f, 1f, 0.4f),
              amber = new(1f, 0.62f, 0.1f), violet = new(0.62f, 0.32f, 1f), cream = new(1f, 0.8f, 0.55f);
        // Chaque enseigne a sa forme : pictogramme, cadre, lame verticale, guirlande d'ampoules…
        Neon("neon_0", 36, (c, w, h) =>
        {   // BAR + verre à cocktail
            Tube(c, cyan, (2, 4, 10, 4), (2, 4, 6, 9), (10, 4, 6, 9), (6, 9, 6, 14), (3, 15, 9, 15));
            Glow(c, 8, 6, red);
            Text(c, 13, 6, "BAR", pink);
            Tube(c, pink, (13, 15, 29, 15));
        });
        Neon("neon_park", 40, (c, w, h) =>
        {   // P de parking dans son caisson bleu, flèche vers l'entrée
            Color blue = new(0.2f, 0.45f, 1f), white = new(0.9f, 0.95f, 1f);
            c.Rect(3, 3, 13, 15, new Color(0.04f, 0.08f, 0.3f));
            Tube(c, blue, (3, 3, 15, 3), (3, 17, 15, 17), (3, 3, 3, 17), (15, 3, 15, 17));
            Text(c, 7, 7, "P", white);
            Tube(c, white, (19, 10, 28, 10), (28, 10, 25, 7), (28, 10, 25, 13));
        });
        Neon("neon_1", 36, (c, w, h) =>
        {   // OPEN dans son cartouche
            Tube(c, red, (4, 3, 27, 3), (4, 16, 27, 16), (2, 5, 2, 14), (29, 5, 29, 14), (3, 4, 3, 4), (28, 4, 28, 4), (3, 15, 3, 15), (28, 15, 28, 15));
            Text(c, 5, 6, "OPEN", cyan);
        });
        Neon("neon_2", 64, (c, w, h) =>
        {   // HOTEL : lame verticale en drapeau
            c.Rect(10, 2, 11, 46, new Color(0.05f, 0.05f, 0.07f));
            c.HLine(4, 10, 6, new Color(0.3f, 0.3f, 0.32f)); c.HLine(4, 10, 40, new Color(0.3f, 0.3f, 0.32f)); // pattes de fixation
            Tube(c, amber, (10, 2, 20, 2), (10, 47, 20, 47), (10, 2, 10, 47), (20, 2, 20, 47));
            for (int k = 0; k < 5; k++) Text(c, 13, 5 + k * 8, "HOTEL"[k].ToString(), red);
        });
        Neon("neon_3", 36, (c, w, h) =>
        {   // 24/7 cerné d'ampoules
            for (int x = 1; x <= 30; x += 3) { Glow(c, x, 2, amber); Glow(c, x, 17, amber); }
            for (int y = 5; y <= 14; y += 3) { Glow(c, 1, y, amber); Glow(c, 30, y, amber); }
            Text(c, 5, 6, "24/7", green);
        });
        Neon("neon_4", 36, (c, w, h) =>
        {   // DINER et sa flèche
            Text(c, 2, 3, "DINER", amber);
            Tube(c, red, (6, 14, 27, 14), (6, 14, 9, 11), (6, 14, 9, 17));
        });
        Neon("neon_5", 36, (c, w, h) =>
        {   // CLUB, étoiles et vague
            Text(c, 5, 4, "CLUB", violet);
            Tube(c, cyan, (1, 5, 1, 9), (0, 7, 2, 7), (30, 5, 30, 9), (29, 7, 31, 7));
            for (int x = 3; x < 29; x++) Glow(c, x, 14 + ((x / 3) % 2 == 0 ? 0 : 1), pink);
        });
        Neon("neon_6", 36, (c, w, h) =>
        {   // CAFE + tasse fumante
            Tube(c, cyan, (2, 9, 8, 9), (2, 9, 3, 15), (8, 9, 7, 15), (3, 15, 7, 15), (9, 10, 10, 11), (10, 11, 9, 13));
            Tube(c, cream, (4, 3, 5, 5), (5, 5, 4, 7));
            Text(c, 12, 6, "CAFE", cream);
        });
        Neon("neon_cross", 36, (c, w, h) =>
        {   // croix de pharmacie, double contour
            Tube(c, green, (13, 2, 18, 2), (13, 2, 13, 7), (18, 2, 18, 7), (8, 7, 13, 7), (18, 7, 23, 7), (8, 7, 8, 12), (23, 7, 23, 12),
                (8, 12, 13, 12), (18, 12, 23, 12), (13, 12, 13, 17), (18, 12, 18, 17), (13, 17, 18, 17));
            c.Rect(14, 4, 4, 12, green.Darkened(0.35f)); c.Rect(10, 8, 12, 4, green.Darkened(0.35f));
        });
        foreach (var d in Defs.Values)
        {
            var cv = new PixelCanvas(d.SpriteW, d.SpriteH);
            d.Draw(cv, d.SpriteW, d.SpriteH);
            SpriteAtlas.Add("p_" + d.Id, cv);
        }

        RegisterCars();
    }

    /// <summary>Lampadaire de grande ville : fût en fonte sur embase, crosse courbe, lanterne et son halo.</summary>
    private static void StreetLamp(PixelCanvas c, int h, bool working)
    {
        c.Ellipse(8, h - 3, 5, 2f, Shadow);
        Color pole = new(0.20f, 0.23f, 0.24f), hi = new(0.38f, 0.42f, 0.44f);
        c.Rect(4, h - 8, 6, 5, pole.Darkened(0.15f)); c.HLine(4, 9, h - 8, hi);          // embase
        c.Rect(5, h - 11, 4, 3, pole);
        c.VLine(6, 9, h - 11, hi); c.VLine(7, 9, h - 11, pole);                           // fût
        c.HLine(5, 8, h - 26, hi);                                                        // bague
        // Crosse : monte, puis s'avance au-dessus de la chaussée.
        c.Set(6, 8, pole); c.Set(7, 7, hi); c.Set(7, 6, pole); c.Set(8, 5, hi); c.Set(8, 4, pole);
        c.HLine(9, 13, 3, hi); c.HLine(9, 13, 4, pole);
        // Lanterne
        c.Rect(10, 5, 6, 3, new Color(0.14f, 0.15f, 0.16f));
        if (working)
        {
            c.HLine(10, 15, 8, new Color(1f, 0.93f, 0.70f));
            c.HLine(11, 14, 9, new Color(1f, 0.78f, 0.42f));
            for (int y = 10; y < 16; y++)
                for (int x = 9 - (y - 10) / 2; x <= 16 + (y - 10) / 2 && x < 16; x++)
                    if (x >= 0) c.Blend(x, y, new Color(1f, 0.75f, 0.4f, 0.16f - (y - 10) * 0.025f)); // cône de lumière
        }
        else
        {
            c.HLine(10, 15, 8, new Color(0.12f, 0.12f, 0.13f));
            c.Set(12, 9, new Color(0.5f, 0.55f, 0.6f)); c.Set(14, 10, new Color(0.5f, 0.55f, 0.6f)); // verre brisé
        }
    }
    // ---------------------------------------------------------------- véhicules (vue de dessus, capot vers le haut)

    public static readonly string[] CarIds = { "car_police", "car_taxi", "car_sedan0", "car_sedan1", "car_sedan2", "car_ambulance", "truck_flipped" };

    public static Vector2I CarSize(string id) => CarArt.Size(id);

    private static void RegisterCars()
    {
        CarArt.Register(); // véhicules en volume, 16 orientations
    }

    private static PixelCanvas Car(int w, int h, Color body, Color doors, bool police, bool taxi)
    {
        var c = new PixelCanvas(w + 4, h + 4);
        int ox = 2, oy = 2;
        c.Rect(ox - 1, oy + 1, w + 2, h + 1, new Color(0, 0, 0, 0.45f));
        c.Rect(ox, oy, w, h, body);
        c.RectOutline(ox, oy, w, h, body.Darkened(0.6f));
        // capot, pare-brise, toit, lunette arrière
        c.Rect(ox + 1, oy + 1, w - 2, 6, body.Lightened(0.08f));
        c.Rect(ox + 2, oy + 7, w - 4, 4, new Color(0.12f, 0.17f, 0.24f));
        c.HLine(ox + 3, ox + w - 4, oy + 7, new Color(0.35f, 0.45f, 0.55f));
        if (doors.A > 0) c.Rect(ox, oy + 10, w, 10, doors);
        c.Rect(ox + 2, oy + 11, w - 4, 8, police ? new Color(0.12f, 0.12f, 0.13f) : body.Lightened(0.12f));
        c.Rect(ox + 2, oy + 19, w - 4, 3, new Color(0.12f, 0.17f, 0.24f));
        c.Rect(ox + 1, oy + h - 5, w - 2, 4, body.Darkened(0.1f));
        // phares / feux
        c.Set(ox + 1, oy, new Color(0.9f, 0.9f, 0.75f)); c.Set(ox + w - 2, oy, new Color(0.9f, 0.9f, 0.75f));
        c.Set(ox + 1, oy + h - 1, new Color(0.6f, 0.05f, 0.05f)); c.Set(ox + w - 2, oy + h - 1, new Color(0.6f, 0.05f, 0.05f));
        // rétroviseurs
        c.Set(ox - 1, oy + 9, body.Darkened(0.3f)); c.Set(ox + w, oy + 9, body.Darkened(0.3f));
        if (police)
        {
            c.Rect(ox + 2, oy + 14, (w - 4) / 2, 2, new Color(0.9f, 0.1f, 0.1f));
            c.Rect(ox + 2 + (w - 4) / 2, oy + 14, (w - 4) / 2, 2, new Color(0.15f, 0.3f, 0.95f));
        }
        if (taxi) { c.Rect(ox + 4, oy + 14, w - 8, 2, new Color(0.95f, 0.95f, 0.8f)); c.Rect(ox, oy + 12, w, 1, new Color(0.1f, 0.1f, 0.1f)); }
        return c;
    }

    private static PixelCanvas Ambulance()
    {
        int w = 16, h = 34;
        var c = new PixelCanvas(w + 4, h + 4);
        int ox = 2, oy = 2;
        c.Rect(ox - 1, oy + 1, w + 2, h + 1, new Color(0, 0, 0, 0.45f));
        c.Rect(ox, oy, w, h, new Color(0.85f, 0.85f, 0.83f));
        c.RectOutline(ox, oy, w, h, new Color(0.35f, 0.35f, 0.35f));
        c.Rect(ox + 2, oy + 4, w - 4, 4, new Color(0.12f, 0.17f, 0.24f));
        c.Rect(ox + 1, oy + 10, w - 2, h - 12, new Color(0.92f, 0.92f, 0.9f));
        c.Rect(ox + 6, oy + 16, 4, 12, new Color(0.8f, 0.1f, 0.1f));
        c.Rect(ox + 2, oy + 20, 12, 4, new Color(0.8f, 0.1f, 0.1f));
        c.Rect(ox + 3, oy + 9, 4, 2, new Color(0.9f, 0.1f, 0.1f)); c.Rect(ox + 9, oy + 9, 4, 2, new Color(0.2f, 0.3f, 0.95f));
        return c;
    }

    private static PixelCanvas FlippedTruck()
    {
        int w = 22, h = 46;
        var c = new PixelCanvas(w + 4, h + 4);
        int ox = 2, oy = 2;
        c.Rect(ox - 1, oy + 2, w + 3, h + 1, new Color(0, 0, 0, 0.5f));
        // Châssis visible (camion renversé) : longerons, essieux, roues
        c.Rect(ox, oy, w, h, new Color(0.18f, 0.18f, 0.19f));
        c.Rect(ox + 5, oy + 1, 3, h - 2, new Color(0.3f, 0.29f, 0.27f));
        c.Rect(ox + w - 8, oy + 1, 3, h - 2, new Color(0.3f, 0.29f, 0.27f));
        foreach (int y in new[] { 6, 30, 38 })
        {
            c.Rect(ox + 1, oy + y, w - 2, 2, new Color(0.25f, 0.24f, 0.22f));
            c.Rect(ox, oy + y - 2, 4, 6, new Color(0.08f, 0.08f, 0.08f));
            c.Rect(ox + w - 4, oy + y - 2, 4, 6, new Color(0.08f, 0.08f, 0.08f));
        }
        c.Rect(ox + 8, oy + 14, 6, 10, new Color(0.22f, 0.22f, 0.2f)); // réservoir
        c.Ellipse(ox + 14, oy + 26, 5, 3, new Color(0.05f, 0.05f, 0.06f, 0.8f)); // flaque d'huile
        return c;
    }
}
