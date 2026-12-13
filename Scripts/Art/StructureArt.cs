using System;
using Godot;

namespace Ketchup.Art;

/// <summary>
/// Sprites des structures en vue 3/4 (16 x (16 + WallHeight) px, origine au bas de la cellule).
/// Convention « pièce vue de face » :
///  - les murs E-O sont debout : dessus remonté de WallHeight (bande y 6..9) et face sud visible jusqu'à l'empreinte ;
///  - les murs N-S sont dessinés à plat sur leur empreinte (bande x 6..9), comme les murs latéraux d'une pièce vue de face :
///    leurs portes et fenêtres sont ainsi exactement là où l'on passe.
/// Les lignes FY..FY+15 du sprite sont l'empreinte au sol de la cellule.
/// </summary>
public static class StructureArt
{
    private const int W = 16;
    private const int A = 6, B = 9;                 // bande du mur (pixels inclus)
    private const int FaceTop = B + 1;              // haut de la face sud d'un mur debout
    // Gabarit courant : les sprites sont générés deux fois, pour les étages et pour le rez-de-chaussée à grande hauteur.
    private static int WH, H, FY, FaceBot, DoorTop;
    private static string _pre = "";

    private static void SetHeight(int wallHeight, string prefix)
    {
        WH = wallHeight; H = W + wallHeight;
        FY = WH;                                     // première ligne de l'empreinte au sol
        FaceBot = WH + B;                            // bas de la face sud
        DoorTop = FaceBot - Math.Min(WH - 2, 30) + 1; // haut de l'ouverture : presque toute la hauteur de l'étage, 30 px au rez-de-chaussée
        _pre = prefix;
    }

    private static void Add(string key, PixelCanvas c) => SpriteAtlas.Add(_pre + key, c);

    /// <summary>Préfixe de clé d'atlas selon l'étage : « G » pour les murs hauts du rez-de-chaussée.</summary>
    public static string Prefix(int level) => level == 0 ? "G" : "";

    // ---------- clés d'atlas
    public static string WallKey(WallMat m, int mask, StructState s) =>
        s == StructState.Destroyed ? $"w{(int)m}_rubble" : $"w{(int)m}_{mask}_{(int)s}";
    /// <summary>pair : bit 1 = porte voisine côté O (ou N), bit 2 = côté E (ou S) — portes doubles.</summary>
    public static string DoorKey(WallMat m, int orient, int st, bool exit, int pair = 0) => exit ? $"dx_{orient}_{st}_{pair}" : $"d{(int)m}_{orient}_{st}_{pair}";
    public static string WindowKey(WallMat m, int orient, StructState s, bool shop) => $"n{(int)m}_{orient}_{(int)s}_{(shop ? 1 : 0)}";
    public static string FenceKey(int orient, StructState s) => $"f_{orient}_{(int)s}";
    public static string BarsKey(int orient) => $"b_{orient}";
    public static string BarricadeKey(StructKind k, StructState s) => $"bk{(int)k}_{(int)s}";
    public static string PlanksKey(int orient, int st) => $"pl_{orient}_{st}";
    public static string ElevatorKey(WallMat m) => $"el{(int)m}";
    public static string DiagKey(WallMat m, bool up, StructState s) => $"g{(int)m}_{(up ? 1 : 0)}_{(int)s}";
    public static string ElevDoorKey(int orient, int st, int pair) => $"de_{orient}_{st}_{pair}";

    public static void Register()
    {
        SetHeight(GameConst.GroundWall, "G");
        RegisterSet();
        SetHeight(GameConst.WallHeight, "");
        RegisterSet();
    }

    private static void RegisterSet()
    {
        for (int m = 0; m < 4; m++)
        {
            var mat = (WallMat)m;
            for (int mask = 0; mask < 16; mask++)
                for (int s = 0; s < 2; s++)
                    Add(WallKey(mat, mask, (StructState)s), Wall(mat, mask, (StructState)s));
            Add(WallKey(mat, 0, StructState.Destroyed), Rubble(mat));
            for (int o = 0; o < 2; o++)
            {
                for (int st = 0; st < 4; st++)
                    for (int pair = 0; pair < 4; pair++)
                        Add(DoorKey(mat, o, st, false, pair), Door(mat, o, st, false, pair));
                for (int s = 0; s < 3; s++)
                {
                    Add(WindowKey(mat, o, (StructState)s, false), Window(mat, o, (StructState)s, false));
                    Add(WindowKey(mat, o, (StructState)s, true), Window(mat, o, (StructState)s, true));
                }
            }
            Add(ElevatorKey(mat), Elevator(mat));
            for (int s = 0; s < 2; s++)
            {
                Add(DiagKey(mat, true, (StructState)s), Diag(mat, true, (StructState)s));
                Add(DiagKey(mat, false, (StructState)s), Diag(mat, false, (StructState)s));
            }
        }
        for (int o = 0; o < 2; o++)
        {
            for (int st = 0; st < 4; st++)
                for (int pair = 0; pair < 4; pair++)
                {
                    Add(DoorKey(WallMat.Concrete, o, st, true, pair), Door(WallMat.Concrete, o, st, true, pair));
                    Add(ElevDoorKey(o, st, pair), Door(WallMat.Concrete, o, st, false, pair, true));
                }
            for (int s = 0; s < 3; s++) Add(FenceKey(o, (StructState)s), Fence(o, (StructState)s));
            Add(BarsKey(o), Bars(o));
            for (int st = 0; st < 2; st++) Add(PlanksKey(o, st), Planks(o, st));
        }
        foreach (var k in new[] { StructKind.WoodBarricade, StructKind.Sandbags, StructKind.BarbedWire })
            for (int s = 0; s < 3; s++)
                Add(BarricadeKey(k, (StructState)s), Barricade(k, (StructState)s));
    }

    // ---------- palettes
    private static Color CapColor(WallMat m) => m switch
    {
        WallMat.Brick => new Color(0.55f, 0.50f, 0.46f),
        WallMat.Plaster => new Color(0.74f, 0.73f, 0.69f),
        WallMat.Concrete => new Color(0.60f, 0.60f, 0.59f),
        _ => new Color(0.64f, 0.66f, 0.70f),
    };

    /// <summary>Partie debout (mur E-O, ou poteau isolé) présente pour ce masque N=1 E=2 S=4 O=8 ?</summary>
    public static bool StandsUp(int mask) => (mask & 10) != 0 || mask == 0;

    private static Color Noisy(Color c, int x, int y, int seed, float amt)
    {
        float n = (Rng.Hash01(x, y, seed) - 0.5f) * amt;
        return new Color(c.R + n, c.G + n, c.B + n, c.A);
    }

    /// <summary>
    /// Brique d'immeuble new-yorkais : appareil à la panneresse (briques de 8 x 4, joints décalés d'un rang sur l'autre),
    /// brun-rouge sombre, joints de mortier gris discrets, chaque brique avec sa teinte — quelques-unes surcuites, presque
    /// noires, quelques-unes plus claires — et un léger relief (arête haute éclairée, bas dans l'ombre).
    /// </summary>
    public static Color Brick(int x, int y, int seed)
    {
        int row = Mathf.FloorToInt(y / 4f), ry = ((y % 4) + 4) % 4;
        int ox = x + (((row % 2) + 2) % 2) * 4 + 800;
        int bx = ox / 8, rx = ox % 8;
        if (ry == 3 || rx == 7) return new Color(0.33f, 0.30f, 0.28f);                 // mortier
        float h = Rng.Hash01(bx, row, seed + 17);
        Color b = h < 0.12f ? new Color(0.24f, 0.13f, 0.12f)                             // surcuite
                : h < 0.30f ? new Color(0.47f, 0.24f, 0.19f)                             // claire
                : h < 0.65f ? new Color(0.40f, 0.19f, 0.16f)
                : new Color(0.36f, 0.17f, 0.15f);
        float n = (Rng.Hash01(x, y, seed) - 0.5f) * 0.03f;
        float k = ry == 0 ? 1.12f : ry == 2 ? 0.90f : 1f;
        return new Color((b.R + n) * k, (b.G + n) * k, (b.B + n) * k);
    }

    private static Color FacePixel(WallMat m, int x, int y, int seed)
    {
        int ly = y - FaceTop;
        switch (m)
        {
            case WallMat.Brick:
            {
                return Brick(x, ly, seed);
            }
            case WallMat.Plaster:
                if (y >= FaceBot - 1) return new Color(0.34f, 0.30f, 0.26f); // plinthe
                return Noisy(new Color(0.62f, 0.61f, 0.56f), x, y, seed, 0.03f);
            case WallMat.Concrete:
                if (x == 0 || ly % 9 == 8) return new Color(0.36f, 0.36f, 0.36f);
                return Noisy(new Color(0.50f, 0.50f, 0.50f), x, y, seed, 0.05f);
            default: // façade de bureaux : verre sombre + meneaux
            {
                bool mull = x % 8 == 0 || ly % 9 == 4;
                return mull ? new Color(0.44f, 0.46f, 0.50f) : Noisy(new Color(0.14f, 0.19f, 0.25f), x, y, seed, 0.02f);
            }
        }
    }

    /// <summary>Mur debout sur [x0, x1] : bande du dessus + face sud jusqu'à l'empreinte, ombre de contact.</summary>
    private static void DrawStandUp(PixelCanvas c, WallMat m, int x0, int x1, bool openL, bool openR, int seed)
    {
        Color cap = CapColor(m), hi = cap.Lightened(0.22f), edge = cap.Darkened(0.45f);
        for (int x = x0; x <= x1; x++)
        {
            for (int y = A; y <= B; y++)
            {
                var col = Noisy(cap, x, y, seed, 0.05f);
                if (y == A || (x == x0 && openL)) col = hi;
                if (y == B || (x == x1 && openR)) col = edge;
                c.Set(x, y, col);
            }
            for (int y = FaceTop; y <= FaceBot; y++)
            {
                var col = FacePixel(m, x, y, seed);
                if (y == FaceTop) col = cap.Darkened(0.55f);
                else if (x == x0 && openL) col = col.Lightened(0.1f);
                else if (x == x1 && openR) col = col.Darkened(0.3f);
                if (y >= FaceBot - 2) col = col.Darkened(0.12f * (y - FaceBot + 3)); // pied du mur plus sombre
                c.Set(x, y, col);
            }
            c.Blend(x, FaceBot + 1, new Color(0, 0, 0, 0.4f));
            c.Blend(x, FaceBot + 2, new Color(0, 0, 0, 0.18f));
        }
    }

    /// <summary>Mur N-S à plat sur l'empreinte, rangées [y0, y1] : dessus clair, arête droite sombre et ombre au sol.</summary>
    private static void DrawFlat(PixelCanvas c, WallMat m, int y0, int y1, bool openTop, bool openBottom, int seed)
    {
        Color cap = CapColor(m), hi = cap.Lightened(0.22f), edge = cap.Darkened(0.45f);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = A; x <= B; x++)
            {
                var col = Noisy(cap, x, y, seed, 0.05f);
                if (x == A || (y == y0 && openTop)) col = hi;
                if (x == B) col = edge;
                if (y == y1 && openBottom) col = FacePixel(m, x, FaceTop + 3, seed).Darkened(0.2f); // petit bout de face
                c.Set(x, y, col);
            }
            c.Blend(B + 1, y, new Color(0, 0, 0, 0.35f));
            c.Blend(A - 1, y, new Color(0, 0, 0, 0.15f));
        }
        if (openBottom) for (int x = A - 1; x <= B + 1; x++) c.Blend(x, y1 + 1, new Color(0, 0, 0, 0.35f));
    }

    private static void DrawWallShape(PixelCanvas c, WallMat m, int mask, int seed)
    {
        bool n = (mask & 1) != 0, e = (mask & 2) != 0, s = (mask & 4) != 0, w = (mask & 8) != 0;
        if (n || s)
            DrawFlat(c, m, n ? FY : FY + A, s ? FY + 15 : FY + B, !n, !s, seed);
        if (StandsUp(mask))
            DrawStandUp(c, m, w ? 0 : A, e ? W - 1 : B, !w, !e, seed);
    }

    /// <summary>Fissures et éclats limités aux pixels déjà peints.</summary>
    private static void Damage(PixelCanvas c, int y0, int y1, int seed)
    {
        var before = (byte[])c.Data.Clone();
        var rng = new Rng(seed);
        var dark = new Color(0.08f, 0.07f, 0.07f);
        for (int k = 0; k < 5; k++) c.Crack(rng.Range(2, 13), rng.Range(y0, y1), rng.Range(5, 9), dark, rng, 0, y0, W - 1, y1);
        for (int k = 0; k < 4; k++) c.Rect(rng.Range(1, 12), rng.Range(y0 + 1, Mathf.Max(y0 + 2, y1 - 2)), 2, 2, new Color(0.05f, 0.04f, 0.04f));
        // Les pixels vides ou semi-transparents (ombres) d'origine sont restaurés : les dégâts restent sur le mur.
        for (int i = 0; i < W * H; i++)
            if (before[i * 4 + 3] < 200)
                for (int b = 0; b < 4; b++) c.Data[i * 4 + b] = before[i * 4 + b];
        for (int k = 0; k < 6; k++)
        {
            int x = rng.Range(0, 15), y = rng.Range(y0, y1);
            if (before[(y * W + x) * 4 + 3] == 255) c.Set(x, y, new Color(0, 0, 0, 0));
        }
    }

    private static PixelCanvas Wall(WallMat m, int mask, StructState s)
    {
        var c = new PixelCanvas(W, H);
        int seed = (int)m * 977 + mask * 31 + (int)s * 7;
        DrawWallShape(c, m, mask, seed);
        if (s == StructState.Damaged) Damage(c, 0, H - 1, seed + 1);
        return c;
    }

    /// <summary>
    /// Mur en diagonale : il traverse la cellule d'un coin à l'autre. up : « / » (monte vers la droite). Le pied du mur
    /// suit la diagonale du sol (tassée par l'inclinaison de la vue), la face descend jusqu'à lui, le chapeau la coiffe.
    /// </summary>
    private static PixelCanvas Diag(WallMat m, bool up, StructState s)
    {
        var c = new PixelCanvas(W, H);
        int seed = (int)m * 613 + (up ? 5 : 9) + (int)s;
        float rise = 15 * GameConst.Tilt;
        Color cap = CapColor(m), hi = cap.Lightened(0.22f), edge = cap.Darkened(0.45f);
        for (int x = 0; x < W; x++)
        {
            int k = up ? x : W - 1 - x;
            int yb = FY + 15 - Mathf.RoundToInt(k * rise / 15f);
            int top = yb - WH;
            for (int y = Math.Max(0, top - 4); y < top; y++)
                c.Set(x, y, y == top - 4 ? hi : y == top - 1 ? edge : Noisy(cap, x, y, seed, 0.05f));
            for (int y = Math.Max(0, top); y <= yb; y++)
            {
                var col = FacePixel(m, x, FaceTop + (y - top), seed);
                col = up ? col.Darkened(0.16f) : col.Lightened(0.05f); // un pan dans l'ombre, l'autre accroche la lumière
                if (y == top) col = cap.Darkened(0.55f);
                if (y >= yb - 2) col = col.Darkened(0.12f * (y - yb + 3));
                c.Set(x, y, col);
            }
            if (yb + 1 < H) c.Blend(x, yb + 1, new Color(0, 0, 0, 0.4f));
            if (yb + 2 < H) c.Blend(x, yb + 2, new Color(0, 0, 0, 0.18f));
        }
        if (s == StructState.Damaged) Damage(c, 0, H - 1, seed + 1);
        return c;
    }

    private static PixelCanvas Rubble(WallMat m)
    {
        var c = new PixelCanvas(W, H);
        var rng = new Rng((int)m * 13 + 5);
        Color a = m == WallMat.Brick ? new Color(0.50f, 0.24f, 0.18f) : CapColor(m).Darkened(0.2f);
        Color b = CapColor(m).Darkened(0.35f);
        c.Ellipse(8, FY + 9, 7.5f, 4f, new Color(0.10f, 0.09f, 0.08f, 0.75f));
        for (int k = 0; k < 24; k++)
        {
            int x = rng.Range(1, 13), y = rng.Range(FY + 4, FY + 12);
            c.Rect(x, y, rng.Range(1, 3), rng.Range(1, 2), rng.Chance(0.6f) ? a.Lightened(rng.Range(-0.1f, 0.15f)) : b);
        }
        c.Rect(A, FY + 3, 4, 4, CapColor(m).Darkened(0.25f)); // moignon du poteau
        c.HLine(A, B, FY + 3, CapColor(m));
        return c;
    }

    /// <summary>Porte. st : 0 fermée, 1 fermée endommagée, 2 ouverte, 3 détruite. orient 0 = mur E-O (debout), 1 = mur N-S (à plat).
    /// pair : portes doubles (bit 1 = voisine O/N, bit 2 = voisine E/S).</summary>
    private static PixelCanvas Door(WallMat m, int orient, int st, bool exit, int pair, bool elev = false)
    {
        var c = new PixelCanvas(W, H);
        int seed = (int)m * 131 + orient * 17 + st * 3 + pair;
        Color wood = exit ? new Color(0.62f, 0.14f, 0.12f) : new Color(0.50f, 0.33f, 0.19f);
        Color woodDark = wood.Darkened(0.45f), frameC = new Color(0.22f, 0.18f, 0.15f);
        Color knob = new(0.85f, 0.8f, 0.45f);
        if (elev) { wood = new Color(0.60f, 0.63f, 0.67f); woodDark = wood.Darkened(0.4f); frameC = new Color(0.20f, 0.21f, 0.24f); knob = wood; } // portes palières en inox
        bool pA = (pair & 1) != 0, pB = (pair & 2) != 0;
        var rng = new Rng(seed);
        if (orient == 0)
        {
            DrawStandUp(c, m, 0, W - 1, false, false, seed);
            int ol = pA ? 0 : 2, or = pB ? W - 1 : W - 3;
            // Chambranle
            if (!pA) c.VLine(ol - 1, DoorTop - 1, FaceBot, frameC);
            if (!pB) c.VLine(or + 1, DoorTop - 1, FaceBot, frameC);
            c.HLine(ol, or, DoorTop - 1, frameC);
            if (exit) { c.Rect(5, FaceTop + 1, 6, 2, new Color(0.1f, 0.75f, 0.3f)); c.HLine(6, 9, FaceTop + 1, new Color(0.8f, 1f, 0.85f)); }
            bool glass = m == WallMat.Office && !exit && !elev; // immeubles vitrés : portes en verre à cadre d'aluminium
            if (glass)
            {
                Color alu = new(0.66f, 0.69f, 0.73f);
                if (!pA) c.VLine(ol - 1, DoorTop - 1, FaceBot, alu.Darkened(0.3f));
                if (!pB) c.VLine(or + 1, DoorTop - 1, FaceBot, alu.Darkened(0.3f));
                c.HLine(ol, or, DoorTop - 1, alu.Darkened(0.3f));
                for (int y = DoorTop; y <= FaceBot + (st >= 2 ? 2 : 0); y++)
                    for (int x = ol; x <= or; x++) c.Set(x, y, new Color(0, 0, 0, 0));
                if (st <= 1)
                {
                    int dh = FaceBot - DoorTop + 1;
                    for (int y = DoorTop; y <= FaceBot; y++)
                        for (int x = ol; x <= or; x++)
                        {
                            bool sheen = (x + (y - DoorTop)) % 9 < 2;
                            c.Set(x, y, sheen ? new Color(0.78f, 0.92f, 1f, 0.55f) : new Color(0.35f, 0.62f, 0.74f, 0.34f));
                        }
                    c.RectOutline(ol, DoorTop, or - ol + 1, dh, alu);
                    c.HLine(ol, or, FaceBot, alu.Darkened(0.35f));                           // plinthe
                    int bar = DoorTop + dh * 55 / 100;
                    c.HLine(ol + 1, or - 1, bar, alu.Lightened(0.2f));                       // barre de poussée
                    c.HLine(ol + 1, or - 1, bar + 1, alu.Darkened(0.4f));
                    if (pA) c.VLine(0, DoorTop, FaceBot, alu.Darkened(0.2f));
                    if (st == 1)
                        for (int k = 0; k < 4; k++) c.Line(rng.Range(ol, or), rng.Range(DoorTop, FaceBot), rng.Range(ol, or), rng.Range(DoorTop, FaceBot), new Color(0.9f, 0.97f, 1f, 0.8f)); // fêlures
                }
                else
                {
                    for (int x = ol; x <= or; x++) c.Set(x, DoorTop, new Color(0, 0, 0, 0.45f));
                    if (st == 2)
                    {
                        int hx = pB && !pA ? ol : pA ? or : ol;
                        c.VLine(hx, DoorTop + 1, FaceBot, alu);
                        c.VLine(hx == or ? hx - 1 : hx + 1, DoorTop + 1, FaceBot, new Color(0.6f, 0.85f, 0.95f, 0.45f));
                    }
                    else
                        for (int k = 0; k < 7; k++) c.Set(rng.Range(ol, or), rng.Range(FaceBot - 1, FaceBot + 3), new Color(0.75f, 0.92f, 1f, 0.8f)); // éclats au sol
                }
            }
            else if (st <= 1)
            {
                c.Rect(ol, DoorTop, or - ol + 1, FaceBot - DoorTop + 1, wood);
                c.RectOutline(ol + 1, DoorTop + 2, or - ol - 1, 5, woodDark.Lightened(0.15f));
                c.RectOutline(ol + 1, DoorTop + 9, or - ol - 1, FaceBot - DoorTop - 10, woodDark.Lightened(0.15f));
                if (pA) c.VLine(0, DoorTop, FaceBot, woodDark); // jointure des deux battants
                int kx = pA ? ol + 2 : pB ? or - 2 : or - 2;
                c.Set(kx, (DoorTop + FaceBot) / 2 + 2, knob);
                for (int x = ol; x <= or; x++) c.Blend(x, FaceBot, new Color(0, 0, 0, 0.3f));
                if (st == 1) Damage(c, DoorTop, FaceBot, seed);
            }
            else
            {
                // Ouverture : on voit le sol à travers.
                for (int y = DoorTop; y <= FaceBot + 2; y++)
                    for (int x = ol; x <= or; x++) c.Set(x, y, new Color(0, 0, 0, 0));
                for (int x = ol; x <= or; x++) c.Set(x, DoorTop, new Color(0, 0, 0, 0.45f)); // ombre du linteau
                if (st == 2)
                {
                    // Battant ouvert vers l'intérieur, vu par la tranche contre le chambranle
                    int hx = pB && !pA ? ol : pA ? or - 1 : ol;
                    c.Rect(hx, DoorTop + 1, 2, FaceBot - DoorTop, woodDark);
                    c.VLine(hx, DoorTop + 1, FaceBot, wood);
                }
                else
                {
                    for (int k = 0; k < 5; k++) c.Line(rng.Range(ol, or), rng.Range(FaceBot - 2, FaceBot + 3), rng.Range(ol, or), rng.Range(FaceBot - 2, FaceBot + 3), wood.Darkened(rng.Range(0f, 0.3f)));
                    c.Rect(ol, DoorTop + 2, 1, 4, woodDark); c.Rect(or, DoorTop + 5, 1, 3, woodDark); // gonds arrachés
                    Damage(c, FaceTop, DoorTop, seed + 3);
                }
            }
        }
        else
        {
            // Porte dans un mur N-S : à plat sur l'empreinte, montants en cap aux extrémités.
            int y0 = pA ? FY : FY + 2, y1 = pB ? FY + 15 : FY + 13;
            if (!pA) DrawFlat(c, m, FY, FY + 1, false, false, seed);
            if (!pB) DrawFlat(c, m, FY + 14, FY + 15, false, false, seed);
            if (st <= 1)
            {
                for (int y = y0; y <= y1; y++)
                {
                    c.HLine(A, B, y, wood);
                    c.Set(B, y, woodDark);
                    c.Set(A, y, wood.Lightened(0.15f));
                    c.Blend(B + 1, y, new Color(0, 0, 0, 0.35f));
                }
                if (pA) c.HLine(A, B, FY, woodDark);
                c.Set(A + 1, (y0 + y1) / 2, knob);
                if (exit) c.Rect(A + 1, y0 + 2, 2, 2, new Color(0.1f, 0.75f, 0.3f));
                if (st == 1) Damage(c, y0, y1, seed);
            }
            else if (st == 2)
            {
                // Battant pivoté à 90° : couché vers l'est contre le montant nord
                int hy = pA && !pB ? y1 - 1 : y0;
                c.Rect(B + 1, hy, 6, 2, wood);
                c.HLine(B + 1, W - 1, hy + 1, woodDark);
                c.HLine(B + 1, W - 1, hy + 2, new Color(0, 0, 0, 0.3f));
            }
            else
            {
                for (int k = 0; k < 5; k++) c.Line(rng.Range(3, 12), rng.Range(y0, y1), rng.Range(3, 12), rng.Range(y0, y1), wood.Darkened(0.3f));
            }
        }
        return c;
    }

    private static PixelCanvas Window(WallMat m, int orient, StructState s, bool shop)
    {
        var c = new PixelCanvas(W, H);
        int seed = (int)m * 71 + orient * 13 + (int)s + (shop ? 50 : 0);
        Color glass = new(0.32f, 0.44f, 0.54f);
        Color frame = new(0.22f, 0.22f, 0.25f);
        var rng = new Rng(seed);
        if (orient == 0)
        {
            DrawStandUp(c, m, 0, W - 1, false, false, seed);
            c.HLine(1, 14, A + 1, s != StructState.Destroyed ? glass.Lightened(0.4f) : new Color(0.08f, 0.08f, 0.09f));
            int top = shop ? FaceTop + 2 : FaceTop + 3, bot = shop ? FaceBot - 1 : FaceBot - 6;
            c.Rect(1, top, 14, bot - top + 1, frame);
            for (int y = top + 1; y < bot; y++)
                for (int x = 2; x < 14; x++)
                {
                    if (s == StructState.Destroyed)
                    {
                        bool shard = (y == top + 1 && Rng.Hash01(x, 1, seed) > 0.5f) || (x == 2 && Rng.Hash01(y, 2, seed) > 0.6f);
                        c.Set(x, y, shard ? glass.Lightened(0.2f) : new Color(0.03f, 0.03f, 0.04f));
                    }
                    else
                    {
                        float hl = (x - y + 40) % 9 == 0 ? 0.25f : 0f;
                        float grad = (y - top) / (float)(bot - top) * 0.15f;
                        c.Set(x, y, glass.Lightened(hl).Darkened(grad));
                    }
                }
            if (s != StructState.Destroyed) { c.VLine(8, top + 1, bot - 1, frame); if (!shop) c.HLine(2, 13, (top + bot) / 2, frame); }
            if (!shop) { c.HLine(0, 15, bot + 1, CapColor(m).Lightened(0.15f)); c.HLine(0, 15, bot + 2, new Color(0, 0, 0, 0.3f)); }
            if (s == StructState.Damaged)
                for (int k = 0; k < 4; k++) c.Crack(rng.Range(3, 12), rng.Range(top + 1, bot - 1), 5, new Color(0.85f, 0.9f, 0.95f, 0.8f), rng, 2, top + 1, 13, bot - 1);
        }
        else
        {
            DrawFlat(c, m, FY, FY + 1, false, false, seed);
            DrawFlat(c, m, FY + 14, FY + 15, false, false, seed);
            for (int y = FY + 2; y <= FY + 13; y++)
            {
                c.Set(A, y, frame); c.Set(B, y, frame);
                bool broken = s == StructState.Destroyed;
                c.Set(A + 1, y, broken ? new Color(0.05f, 0.05f, 0.06f) : glass.Lightened(0.35f));
                c.Set(A + 2, y, broken ? new Color(0.05f, 0.05f, 0.06f) : glass);
                c.Blend(B + 1, y, new Color(0, 0, 0, 0.3f));
            }
            if (s == StructState.Destroyed) { c.Set(A + 1, FY + 4, glass.Lightened(0.3f)); c.Set(A + 2, FY + 10, glass.Lightened(0.3f)); }
            if (s == StructState.Damaged) { c.Set(A + 1, FY + 6, Colors.White); c.Set(A + 2, FY + 9, Colors.White); }
        }
        return c;
    }

    private static PixelCanvas Elevator(WallMat m)
    {
        var c = new PixelCanvas(W, H);
        DrawStandUp(c, m, 0, W - 1, false, false, 77);
        Color steel = new(0.62f, 0.64f, 0.68f);
        c.Rect(2, DoorTop - 1, 12, FaceBot - DoorTop + 2, steel.Darkened(0.55f));
        c.Rect(3, DoorTop, 10, FaceBot - DoorTop + 1, steel);
        c.VLine(8, DoorTop, FaceBot, steel.Darkened(0.45f));
        c.VLine(3, DoorTop, FaceBot, steel.Lightened(0.2f));
        c.Set(7, FaceTop + 1, new Color(1f, 0.6f, 0.2f)); c.Set(8, FaceTop + 1, new Color(1f, 0.6f, 0.2f));
        return c;
    }

    private static PixelCanvas Fence(int orient, StructState s)
    {
        var c = new PixelCanvas(W, H);
        Color post = new(0.45f, 0.46f, 0.48f), mesh = new(0.62f, 0.64f, 0.68f, 0.6f);
        const int fh = 13; // hauteur du grillage
        int bot = FY + 9, top = bot - fh;
        if (s == StructState.Destroyed)
        {
            for (int y = bot - 4; y <= bot + 1; y++)
                for (int x = 0; x < W; x++)
                    if ((x + y) % 3 == 0) c.Set(x, y, mesh.Darkened(0.2f));
            return c;
        }
        if (orient == 0)
        {
            c.VLine(0, top, bot, post); c.VLine(15, top, bot, post);
            c.HLine(0, 15, top, post);
            for (int y = top + 1; y <= bot - 1; y++)
                for (int x = 1; x < 15; x++)
                    if ((x + y) % 4 == 0 || (x - y + 64) % 4 == 0)
                    {
                        if (s == StructState.Damaged && x > 4 && x < 11 && y > top + 5) continue;
                        c.Blend(x, y, mesh);
                    }
            c.HLine(0, 15, bot + 1, new Color(0, 0, 0, 0.3f));
        }
        else
        {
            for (int y = FY; y <= FY + 15; y++)
            {
                if (s == StructState.Damaged && y > FY + 5 && y < FY + 11) continue;
                c.Blend(7, y, mesh); c.Blend(8, y, mesh.Darkened(0.2f));
                c.Blend(9, y, new Color(0, 0, 0, 0.2f));
            }
            c.Rect(7, FY, 2, 2, post); c.Rect(7, FY + 8, 2, 2, post);
        }
        return c;
    }

    private static PixelCanvas Bars(int orient)
    {
        var c = new PixelCanvas(W, H);
        Color bar = new(0.55f, 0.57f, 0.60f);
        if (orient == 0)
        {
            c.HLine(0, 15, A, bar.Lightened(0.1f));
            c.HLine(0, 15, A + 1, bar.Darkened(0.3f));
            c.HLine(0, 15, FaceBot, bar.Darkened(0.3f));
            for (int x = 1; x < 16; x += 3) { c.VLine(x, A, FaceBot, bar); c.VLine(x + 1, A + 1, FaceBot, bar.Darkened(0.4f)); }
            c.HLine(0, 15, FaceBot + 1, new Color(0, 0, 0, 0.3f));
        }
        else
        {
            for (int y = FY; y <= FY + 15; y++) { c.Set(7, y, y % 3 == 0 ? bar.Lightened(0.2f) : bar.Darkened(0.3f)); c.Set(8, y, bar.Darkened(0.5f)); c.Blend(9, y, new Color(0, 0, 0, 0.25f)); }
        }
        return c;
    }

    private static PixelCanvas Planks(int orient, int st)
    {
        var c = new PixelCanvas(W, H);
        Color wood = new(0.58f, 0.42f, 0.24f), dark = new(0.33f, 0.22f, 0.12f), nail = new(0.75f, 0.75f, 0.75f);
        if (orient == 0)
        {
            void Board(int y, int tilt)
            {
                for (int x = 0; x < W; x++)
                {
                    int yy = y + (tilt * x) / 16;
                    c.Set(x, yy, wood); c.Set(x, yy + 1, wood.Darkened(0.15f)); c.Set(x, yy + 2, dark);
                }
                c.Set(1, y + 1, nail); c.Set(14, y + 1 + tilt, nail);
            }
            Board(FaceTop + 4, 1);
            if (st == 0) Board((FaceTop + FaceBot) / 2, -2);
            Board(FaceBot - 5, 0);
        }
        else
        {
            for (int k = 0; k < (st == 0 ? 3 : 2); k++)
            {
                int y = FY + 3 + k * 4;
                c.Rect(3, y, 10, 2, wood); c.HLine(3, 12, y + 2, dark);
                c.Set(4, y, nail); c.Set(11, y, nail);
            }
        }
        return c;
    }

    /// <summary>Barricades posées au sol : dessinées sur l'ancien gabarit 16 x 28 puis recalées sur l'empreinte.</summary>
    private static PixelCanvas Barricade(StructKind k, StructState s)
    {
        var legacy = BarricadeLegacy(k, s);
        var c = new PixelCanvas(W, H);
        c.Blit(legacy, 0, 0, W, 28, 0, H - 28);
        return c;
    }

    private static PixelCanvas BarricadeLegacy(StructKind k, StructState s)
    {
        var c = new PixelCanvas(W, 28);
        var rng = new Rng((int)k * 37 + (int)s);
        c.Ellipse(8, 25, 8, 2.5f, new Color(0, 0, 0, 0.4f));
        switch (k)
        {
            case StructKind.WoodBarricade:
            {
                Color wood = new(0.50f, 0.35f, 0.2f), dark = new(0.28f, 0.18f, 0.1f);
                if (s == StructState.Destroyed)
                {
                    for (int i = 0; i < 6; i++) c.Line(rng.Range(0, 15), rng.Range(19, 26), rng.Range(0, 15), rng.Range(19, 26), wood.Darkened(rng.Range(0f, 0.3f)));
                    break;
                }
                c.Rect(1, 10, 2, 15, dark); c.Rect(13, 10, 2, 15, dark); // montants
                int boards = s == StructState.Intact ? 4 : 2;
                for (int i = 0; i < boards; i++)
                {
                    int y = 11 + i * 3 + (s == StructState.Damaged ? i * 2 : 0);
                    c.Rect(0, y, 16, 2, wood.Lightened(i % 2 * 0.06f)); c.HLine(0, 15, y + 2, dark);
                    c.Set(2, y, new Color(0.7f, 0.7f, 0.7f)); c.Set(13, y, new Color(0.7f, 0.7f, 0.7f));
                }
                c.Line(1, 11, 14, 23, wood.Darkened(0.1f)); // contreventement en X
                if (s == StructState.Intact) c.Line(14, 11, 1, 23, wood.Darkened(0.15f));
                break;
            }
            case StructKind.Sandbags:
            {
                Color bag = new(0.48f, 0.43f, 0.30f), dark = new(0.30f, 0.26f, 0.17f);
                if (s == StructState.Destroyed)
                {
                    c.Ellipse(8, 23, 7, 3, bag.Darkened(0.25f));
                    c.Ellipse(5, 22, 3, 2, bag.Darkened(0.1f));
                    break;
                }
                int rows = s == StructState.Intact ? 3 : 2;
                for (int r = 0; r < rows; r++)
                {
                    int y = 23 - r * 4;
                    int off = r % 2 == 0 ? 0 : 3;
                    for (int x = -off; x < 16; x += 6)
                    {
                        c.Ellipse(x + 3, y, 3.2f, 2.2f, bag.Lightened(r * 0.05f));
                        c.HLine(x + 1, x + 5, y + 2, dark);
                    }
                }
                if (s == StructState.Damaged) c.Ellipse(11, 25, 3, 1.5f, bag.Darkened(0.2f));
                break;
            }
            default: // barbelés
            {
                Color wire = new(0.55f, 0.56f, 0.58f), post = new(0.3f, 0.25f, 0.2f);
                if (s != StructState.Destroyed) { c.VLine(1, 13, 25, post); c.VLine(14, 13, 25, post); }
                int loops = s == StructState.Intact ? 3 : s == StructState.Damaged ? 2 : 1;
                for (int l = 0; l < loops; l++)
                {
                    int cy = s == StructState.Destroyed ? 23 : 19;
                    for (int a = 0; a < 40; a++)
                    {
                        float t = a / 40f * Mathf.Tau * 2;
                        int x = (int)(l * 5 + a * 0.4f) % 16;
                        int y = cy + (int)(Mathf.Sin(t + l) * (s == StructState.Destroyed ? 1.5f : 4f));
                        c.Set(x, y, wire.Darkened(l * 0.1f));
                        if (a % 5 == 0) c.Set(x, y - 1, wire.Lightened(0.2f));
                    }
                }
                break;
            }
        }
        return c;
    }
}
