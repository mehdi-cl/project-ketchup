using System;
using Godot;

namespace Ketchup.Art;

/// <summary>
/// Sprites des personnages (soldats, zombies), décals (sang, cadavres), textures de lumière et icônes HUD.
/// Toutes les frames de personnages font 24 x 32 px (22 x 30 utiles + 1 px de marge transparente
/// pour éviter tout débordement d'UV en échantillonnage Nearest dans le shader instancié).
/// Les pieds sont à y = 30 dans la cellule.
/// </summary>
public static class CharacterArt
{
    public const int CellW = 24, CellH = 32, FeetY = 30;

    // Soldats : 2 armes (fusil, pistolet) x 5 lignes (S, SE, E, NE, N ; l'ouest = miroir) x 6 colonnes (repos, marche x4, mort)
    public const int SoldierCols = 6, SoldierRows = 10;
    // Zombies : variantes x 3 directions (S, E, N ; ouest = miroir) ; 10 colonnes
    public const int ZombieVariants = 6, ZombieDirs = 3, ZombieCols = 10;
    public const int ZWalk0 = 0, ZAttack0 = 4, ZCrawl0 = 7, ZIdle = 9;

    // Décals : cellules 24x24, 8 colonnes x 2 lignes. Ligne 0 = éclaboussures, ligne 1 = cadavres.
    public const int DecalCell = 24, DecalCols = 8, DecalRows = 2;

    public static ImageTexture SoldierAtlas { get; private set; }
    public static ImageTexture ZombieAtlas { get; private set; }
    public static ImageTexture DecalAtlas { get; private set; }
    public static ImageTexture FlashlightTex { get; private set; }
    public static ImageTexture RadialTex { get; private set; }
    public static ImageTexture SoftDotTex { get; private set; }
    public static ImageTexture SelectionRingTex { get; private set; }
    public static ImageTexture[] Portraits { get; private set; }
    public static ImageTexture BulletIcon { get; private set; }
    public static ImageTexture PlankIcon { get; private set; }
    public static ImageTexture PixelTex { get; private set; }

    private struct Style
    {
        public Color Skin, Head, Shirt, Pants, Boots, Vest;
        public bool Zombie, Helmet;
        public int Seed;
    }

    public static void Build()
    {
        BuildSoldiers();
        BuildZombies();
        BuildDecals();
        BuildLights();
        BuildHud();
    }

    // ================================================================ humanoïde générique (vue plongeante)

    /// <summary>
    /// Personnage d'environ 27 px (casque à pieds) dans une cellule 24 x 32 (22 x 30 utiles, sol à y = 29 local).
    /// dir : 0 S (face), 1 SE, 2 E (profil), 3 NE, 4 N (dos). pose : 0 repos, 1 marche, 2 attaque, 3 rampe.
    /// weapon : 0 fusil, 1 pistolet silencieux, -1 aucun (zombie).
    /// </summary>
    private static void DrawHuman(PixelCanvas c, int ox, int oy, int dir, int frame, Style st, int pose, int weapon)
    {
        void S(int x, int y, Color col) => c.Set(ox + x, oy + y, col);
        void R(int x, int y, int w, int h, Color col) => c.Rect(ox + x, oy + y, w, h, col);
        void L(int x0, int y0, int x1, int y1, Color col) => c.Line(ox + x0, oy + y0, ox + x1, oy + y1, col);
        void L2(int x0, int y0, int x1, int y1, Color col) { L(x0, y0, x1, y1, col); L(x0 + 1, y0, x1 + 1, y1, col); }
        void E(float cx, float cy, float rx, float ry, Color col) => c.Ellipse(ox + cx, oy + cy, rx, ry, col);

        Color outline = new(0.05f, 0.05f, 0.06f);
        Color shirtD = st.Shirt.Darkened(0.3f), shirtL = st.Shirt.Lightened(0.12f);
        Color pantsD = st.Pants.Darkened(0.3f), skinD = st.Skin.Darkened(0.25f);
        Color gun = new(0.09f, 0.09f, 0.1f), gunHi = new(0.36f, 0.36f, 0.38f), gunMid = new(0.2f, 0.2f, 0.22f);
        Color vestD = st.Vest.Darkened(0.3f);
        Color blood = new(0.38f, 0.04f, 0.03f);
        bool z = st.Zombie;
        bool front = dir == 0, f3 = dir == 1, side = dir == 2, b3 = dir == 3, back = dir == 4;

        if (pose == 3) { DrawCrawler(c, ox, oy, dir, frame, st); return; }

        int[] stepA = { 0, 1, 0, -1 };
        int ph = pose == 1 ? stepA[frame % 4] : 0;
        int bob = pose == 1 && frame % 2 == 1 ? 1 : 0;
        int hunch = z ? 1 : 0;
        int lean = z && (side || f3 || b3) ? 1 : 0;
        int ty = 9 + bob + hunch;   // haut du torse
        int hip = 18 + bob;

        // ---------- jambes
        if (side || f3 || b3)
        {
            int spread = pose == 1 ? ph * (z ? 2 : 3) : 0;
            int lx = side ? 10 : 10;
            L2(lx - 1, hip, lx - 1 - spread, 26, pantsD);
            R(lx - 2 - spread, 27, 4, 2, st.Boots.Darkened(0.25f));
            L2(lx + 1, hip, lx + 1 + spread, 26, st.Pants);
            R(lx + spread, 27, 4, 2, st.Boots);
        }
        else
        {
            int lb = ph > 0 ? 1 : 0, rb = ph < 0 ? 1 : 0;
            R(7, hip, 3, 27 - hip - lb, st.Pants); R(12, hip, 3, 27 - hip - rb, st.Pants);
            c.VLine(ox + 9, oy + hip + 1, oy + 26 - lb, pantsD); c.VLine(ox + 14, oy + hip + 1, oy + 26 - rb, pantsD);
            R(7, 27 - lb, 3, 2, st.Boots); R(12, 27 - rb, 3, 2, st.Boots);
            R(7, hip, 8, 2, st.Pants);
        }

        // ---------- arme derrière le corps (vues de dos)
        if (!z && weapon == 0)
        {
            if (back) { L(15, ty + 7, 16, ty - 6, gun); S(16, ty - 6, gunHi); }
            if (b3) { L(12, ty + 8, 20, ty - 1, gun); L(13, ty + 8, 21, ty - 1, gunMid); }
        }

        // ---------- torse
        int tx0 = side ? 8 + lean : 7 + lean, tx1 = side ? 13 + lean : 14 + lean;
        for (int y = ty; y <= hip; y++)
        {
            int ex = y <= ty + 1 && !side ? 1 : 0; // épaules
            for (int x = tx0 - ex; x <= tx1 + ex; x++)
                S(x, y, x >= tx1 + ex - 1 ? shirtD : x == tx0 - ex ? shirtL : st.Shirt);
        }
        c.HLine(ox + tx0, ox + tx1, oy + hip - 1, z ? st.Pants.Darkened(0.2f) : new Color(0.14f, 0.12f, 0.1f)); // ceinture

        if (!z)
        {
            if (back || b3)
            {
                int px0 = back ? 8 : 7, px1 = back ? 13 : 11; // sac à dos
                R(px0, ty + 1, px1 - px0 + 1, 7, st.Vest.Darkened(0.1f));
                c.RectOutline(ox + px0, oy + ty + 1, px1 - px0 + 1, 7, vestD);
                c.HLine(ox + px0, ox + px1, oy + ty + 3, vestD);
            }
            else
            {
                R(tx0 + 1, ty + 1, tx1 - tx0 - 1, 6, st.Vest); // gilet porte-plaques
                for (int x = tx0 + 1; x < tx1; x += 2) R(x, ty + 5, 1, 2, vestD);
                if (!side) { S(tx0 + 1, ty, vestD); S(tx1 - 1, ty, vestD); }
            }
        }
        else
        {
            var rng = new Rng(st.Seed + dir * 7 + frame);
            for (int k = 0; k < 4; k++) S(rng.Range(tx0, tx1), ty + rng.Range(1, 8), blood);
            S(tx1, hip - 1, new Color(0, 0, 0, 0)); S(tx0 + 2, hip, new Color(0, 0, 0, 0)); // vêtements déchirés
            if (st.Seed % 2 == 0 && !back) R(tx0 + 2, ty + 3, 2, 2, st.Skin.Darkened(0.1f));
        }

        // ---------- bras et arme devant
        if (!z && weapon == 0)
        {
            if (front)
            {
                L2(10, ty + 3, 10, ty + 13, gun); S(10, ty + 14, gunHi); S(11, ty + 14, gunHi); R(12, ty + 8, 1, 2, gunMid);
                L2(5, ty + 1, 7, ty + 6, st.Shirt); R(8, ty + 7, 2, 2, st.Skin);
                L2(14, ty + 1, 13, ty + 4, shirtD); R(12, ty + 4, 2, 2, st.Skin);
            }
            else if (f3)
            {
                L(9, ty + 3, 20, ty + 9, gun); L(9, ty + 4, 19, ty + 10, gunMid); S(20, ty + 9, gunHi);
                L2(6, ty + 1, 9, ty + 5, shirtD); S(11, ty + 5, st.Skin);
                L2(13, ty + 1, 15, ty + 6, st.Shirt); R(16, ty + 6, 2, 2, st.Skin);
            }
            else if (side)
            {
                L(6, ty + 4, 21, ty + 4, gun); L(7, ty + 5, 17, ty + 5, gunMid); R(13, ty + 6, 2, 2, gun);
                S(21, ty + 4, gunHi); S(11, ty + 3, gun);
                L2(9, ty + 1, 11, ty + 5, shirtD); S(12, ty + 5, st.Skin);
                L2(11, ty + 1, 15, ty + 3, st.Shirt); R(17, ty + 5, 2, 1, st.Skin);
            }
            else if (b3) { L2(13, ty + 1, 17, ty + 2, st.Shirt); R(18, ty + 1, 2, 2, st.Skin); }
            else { R(5, ty + 1, 2, 6, st.Shirt); R(15, ty + 1, 2, 6, shirtD); }
        }
        else if (!z)
        {
            // Pistolet silencieux tenu à deux mains, bras tendus
            if (front)
            {
                L2(5, ty + 1, 8, ty + 7, st.Shirt); L2(15, ty + 1, 12, ty + 7, shirtD);
                R(10, ty + 7, 2, 2, st.Skin); R(10, ty + 9, 2, 2, gun); R(10, ty + 11, 2, 1, gunMid);
            }
            else if (f3)
            {
                L2(8, ty + 1, 15, ty + 6, shirtD); L2(12, ty + 1, 16, ty + 5, st.Shirt);
                R(17, ty + 6, 2, 2, st.Skin); L(19, ty + 7, 21, ty + 8, gun); S(21, ty + 8, gunMid);
            }
            else if (side)
            {
                L2(10, ty + 1, 16, ty + 3, shirtD); L2(11, ty + 2, 16, ty + 4, st.Shirt);
                R(17, ty + 3, 2, 2, st.Skin); R(19, ty + 2, 1, 2, gun); L(19, ty + 2, 21, ty + 2, gunMid);
            }
            else if (b3) { L2(13, ty + 1, 18, ty - 1, st.Shirt); S(20, ty - 2, st.Skin); S(21, ty - 3, gun); }
            else { R(5, ty + 1, 2, 5, st.Shirt); R(15, ty + 1, 2, 5, shirtD); }
        }
        else
        {
            // Zombie : bras tendus vers l'avant ; attaque : levés, en avant, rabattus
            int ay = pose == 2 ? new[] { -5, -1, 4 }[frame % 3] : (frame % 2 == 0 ? 0 : 1);
            int ax = pose == 2 && frame % 3 == 1 ? 2 : 0;
            if (front)
            {
                L2(5, ty + 1, 6, ty + 6 + ay, st.Shirt); L2(14, ty + 1, 14, ty + 6 - ay / 2, shirtD);
                R(6, ty + 7 + ay, 2, 2, st.Skin); R(14, ty + 7 - ay / 2, 2, 2, st.Skin);
            }
            else if (f3 || side)
            {
                int hx = Math.Min(18 + ax + lean, 20);
                L2(10 + lean, ty + 1, hx - 1, ty + 3 + ay, shirtD); L2(11 + lean, ty + 2, hx, ty + 4 + ay, st.Shirt);
                R(hx, ty + 3 + ay, 2, 2, st.Skin);
            }
            else if (b3) { L2(13, ty + 1, 16 + ax, ty + 1 + ay, st.Shirt); R(18 + ax / 2, ty + ay, 2, 2, st.Skin); }
            else { R(5, ty + 1, 2, 6 + ay / 2, st.Shirt); R(15, ty + 1, 2, 6 - ay / 2, shirtD); }
        }

        // ---------- tête
        int hcx = side ? 11 + lean * 2 : (f3 || b3) ? 11 + lean : 11;
        int hcy = 5 + bob + hunch * 2;
        R(hcx - 1, hcy + 3, 2, 2, skinD); // cou
        E(hcx, hcy, 3.2f, 3.6f, st.Skin);
        if (st.Helmet)
        {
            E(hcx + (side ? -0.5f : 0), hcy - 1.2f, 3.9f, 3.1f, st.Head);
            c.HLine(ox + hcx - 4, ox + hcx + 3, oy + hcy + 1, st.Head.Darkened(0.35f));
            S(hcx - 2, hcy - 3, st.Head.Lightened(0.25f));
            if (back || b3) R(hcx - 3, hcy - 2, 7, 4, st.Head);
        }
        else
        {
            if (st.Seed % 3 != 2) E(hcx, hcy - 1.6f, 3.3f, 2.4f, st.Head); // cheveux (une variante chauve)
            if (back || b3) E(hcx, hcy - 0.5f, 3.2f, 3.2f, st.Head);
        }
        Color eye = z ? new Color(0.85f, 0.85f, 0.7f) : new Color(0.08f, 0.06f, 0.05f);
        if (front) { S(hcx - 1, hcy + 1, eye); S(hcx + 1, hcy + 1, eye); S(hcx, hcy + 3, z ? blood : skinD); }
        else if (f3) { S(hcx + 1, hcy + 1, eye); S(hcx + 3, hcy + 2, skinD); if (z) S(hcx + 1, hcy + 3, blood); }
        else if (side) { S(hcx + 2, hcy + 1, eye); S(hcx + 3, hcy + 2, st.Skin); S(hcx - 2, hcy + 1, skinD); }

        c.Outline(ox, oy, 22, 30, outline);
        Shadow(c, ox + 11, oy + 29, 6f, 1.6f);
    }

    /// <summary>Ombre au sol sous le personnage (uniquement sur les pixels encore vides).</summary>
    private static void Shadow(PixelCanvas c, float cx, float cy, float rx, float ry)
    {
        for (int y = (int)(cy - ry - 1); y <= (int)(cy + ry + 1); y++)
            for (int x = (int)(cx - rx - 1); x <= (int)(cx + rx + 1); x++)
            {
                float dx = (x + 0.5f - cx) / rx, dy = (y + 0.5f - cy) / ry;
                if (dx * dx + dy * dy > 1f || !c.In(x, y) || c.Get(x, y).A > 0f) continue;
                c.Set(x, y, new Color(0, 0, 0, 0.45f));
            }
    }

    /// <summary>Zombie rampant. dir : 0 vers le bas, 1 vers la droite, 2 vers le haut.</summary>
    private static void DrawCrawler(PixelCanvas c, int ox, int oy, int dir, int frame, Style st)
    {
        void R(int x, int y, int w, int h, Color col) => c.Rect(ox + x, oy + y, w, h, col);
        void L(int x0, int y0, int x1, int y1, Color col) => c.Line(ox + x0, oy + y0, ox + x1, oy + y1, col);
        int dy = frame % 2;
        if (dir == 1)
        {
            R(1, 24, 8, 3, st.Pants); R(8, 23, 7, 4, st.Shirt);
            c.Ellipse(ox + 17, oy + 24, 2.8f, 2.6f, st.Skin); c.Ellipse(ox + 16.5f, oy + 23, 2.4f, 1.6f, st.Head);
            L(14, 23, 20, 21 + dy, st.Skin); L(13, 26, 19, 27 - dy, st.Skin);
        }
        else
        {
            bool down = dir == 0;
            R(8, 17, 6, 8, st.Shirt);
            R(9, down ? 12 : 25, 4, 5, st.Pants);
            float hy = down ? 27 : 15;
            c.Ellipse(ox + 11, oy + hy, 3f, 2.6f, st.Skin);
            if (!down) c.Ellipse(ox + 11, oy + hy, 3f, 2.6f, st.Head);
            int ay = down ? 1 : -1;
            L(8, down ? 24 : 18, 5, (down ? 27 : 15) + dy * ay, st.Skin);
            L(13, down ? 24 : 18, 17, (down ? 27 : 15) - dy * ay, st.Skin);
        }
        c.Outline(ox, oy, 22, 30, new Color(0.05f, 0.05f, 0.06f));
        Shadow(c, ox + 11, oy + 27, 8f, 2f);
    }

    // ================================================================ soldats

    private static void BuildSoldiers()
    {
        var c = new PixelCanvas(SoldierCols * CellW, SoldierRows * CellH);
        var st = new Style
        {
            Skin = new Color(0.78f, 0.6f, 0.45f),
            Head = new Color(0.34f, 0.37f, 0.25f),
            Shirt = new Color(0.40f, 0.43f, 0.29f),
            Pants = new Color(0.35f, 0.37f, 0.26f),
            Boots = new Color(0.12f, 0.11f, 0.1f),
            Vest = new Color(0.26f, 0.28f, 0.2f),
            Helmet = true,
        };
        for (int w = 0; w < 2; w++)
            for (int d = 0; d < 5; d++)
            {
                int row = w * 5 + d;
                DrawHuman(c, 1, row * CellH + 1, d, 0, st, 0, w);
                for (int f = 0; f < 4; f++) DrawHuman(c, (1 + f) * CellW + 1, row * CellH + 1, d, f, st, 1, w);
                DrawCorpse(c, 5 * CellW + 1, row * CellH + 19, st, d);
            }
        SoldierAtlas = c.ToTexture();
    }

    private static void DrawCorpse(PixelCanvas c, int ox, int oy, Style st, int seed)
    {
        c.Ellipse(ox + 11, oy + 6, 10, 4, new Color(0.3f, 0.02f, 0.02f, 0.85f));
        c.Rect(ox + 5, oy + 3, 8, 5, st.Shirt);
        if (st.Vest.A > 0) c.Rect(ox + 6, oy + 4, 6, 3, st.Vest);
        c.Rect(ox + 13, oy + 4, 6, 3, st.Pants);
        c.Rect(ox + 19, oy + 4, 2, 3, st.Boots);
        c.Disc(ox + 3, oy + 5, 2.6f, st.Helmet ? st.Head : st.Skin);
        c.Line(ox + 7, oy + 3, ox + 10, oy + seed % 2, st.Shirt.Darkened(0.2f));
        c.Outline(ox - 1, oy - 2, 24, 12, new Color(0.04f, 0.04f, 0.05f));
    }

    // ================================================================ zombies

    private static Style ZombieStyle(int v)
    {
        Color[] shirts = { new(0.55f, 0.53f, 0.46f), new(0.45f, 0.13f, 0.11f), new(0.22f, 0.3f, 0.45f), new(0.38f, 0.27f, 0.17f), new(0.52f, 0.62f, 0.64f), new(0.16f, 0.19f, 0.3f) };
        Color[] pants = { new(0.2f, 0.22f, 0.3f), new(0.28f, 0.24f, 0.2f), new(0.3f, 0.3f, 0.3f), new(0.18f, 0.2f, 0.26f), new(0.52f, 0.62f, 0.64f), new(0.14f, 0.16f, 0.24f) };
        Color[] skins = { new(0.55f, 0.6f, 0.48f), new(0.62f, 0.58f, 0.5f), new(0.47f, 0.45f, 0.38f) };
        Color[] hair = { new(0.15f, 0.12f, 0.1f), new(0.35f, 0.3f, 0.22f), new(0.25f, 0.25f, 0.25f) };
        return new Style
        {
            Skin = skins[v % 3], Head = hair[(v + 1) % 3], Shirt = shirts[v % shirts.Length], Pants = pants[v % pants.Length],
            Boots = new Color(0.12f, 0.1f, 0.09f), Vest = new Color(0, 0, 0, 0), Zombie = true, Seed = v * 31 + v,
        };
    }

    private static void BuildZombies()
    {
        var c = new PixelCanvas(ZombieCols * CellW, ZombieVariants * ZombieDirs * CellH);
        int[] dirMap = { 0, 2, 4 }; // S, E, N
        for (int v = 0; v < ZombieVariants; v++)
        {
            var st = ZombieStyle(v);
            for (int d = 0; d < ZombieDirs; d++)
            {
                int row = v * ZombieDirs + d;
                int oy = row * CellH + 1;
                for (int f = 0; f < 4; f++) DrawHuman(c, (ZWalk0 + f) * CellW + 1, oy, dirMap[d], f, st, 1, -1);
                for (int f = 0; f < 3; f++) DrawHuman(c, (ZAttack0 + f) * CellW + 1, oy, dirMap[d], f, st, 2, -1);
                for (int f = 0; f < 2; f++) DrawHuman(c, (ZCrawl0 + f) * CellW + 1, oy, d, f, st, 3, -1);
                DrawHuman(c, ZIdle * CellW + 1, oy, dirMap[d], 1, st, 0, -1);
            }
        }
        ZombieAtlas = c.ToTexture();
    }

    // ================================================================ décals

    private static void BuildDecals()
    {
        var c = new PixelCanvas(DecalCols * DecalCell, DecalRows * DecalCell);
        var rng = new Rng(4242);
        for (int i = 0; i < DecalCols; i++)
        {
            int ox = i * DecalCell, oy = 0;
            Color blood = new(0.32f + rng.Range(-0.05f, 0.05f), 0.02f, 0.02f, 0.9f);
            int blobs = i < 4 ? 3 : 6;
            float spread = i < 4 ? 3f : 6f;
            for (int k = 0; k < blobs; k++)
                c.Disc(ox + 12 + rng.Signed() * spread, oy + 12 + rng.Signed() * spread, rng.Range(1.2f, i < 4 ? 2.6f : 4.2f), blood);
            for (int k = 0; k < 8; k++)
                c.Set(ox + 12 + (int)(rng.Signed() * 10), oy + 12 + (int)(rng.Signed() * 10), blood.Darkened(0.2f));
        }
        for (int i = 0; i < DecalCols; i++)
        {
            int ox = i * DecalCell, oy = DecalCell;
            if (i < ZombieVariants)
            {
                var st = ZombieStyle(i);
                DrawCorpse(c, ox + 1, oy + 8, st, i);
            }
            else
            {
                c.Ellipse(ox + 12, oy + 12, 10, 7, new Color(0.25f, 0.02f, 0.02f, 0.8f)); // grande mare
                c.Ellipse(ox + 10, oy + 11, 6, 4, new Color(0.33f, 0.03f, 0.03f, 0.9f));
            }
        }
        DecalAtlas = c.ToTexture();
    }

    // ================================================================ lumières

    private static void BuildLights()
    {
        // Cône de lampe torche : texture lisse 512x512, la lumière est au centre et le cône pointe vers +X.
        const int S = 512;
        var img = new byte[S * S * 4];
        float half = Mathf.DegToRad(27f), soft = Mathf.DegToRad(10f);
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float dx = x + 0.5f - S / 2f, dy = y + 0.5f - S / 2f;
                float r = Mathf.Sqrt(dx * dx + dy * dy) / (S / 2f);
                float ang = Mathf.Abs(Mathf.Atan2(dy, dx));
                float cone = Mathf.SmoothStep(half + soft, half - soft, ang);
                float radial = Mathf.Clamp(1f - r, 0f, 1f);
                radial = Mathf.Pow(radial, 1.25f) * Mathf.SmoothStep(0f, 0.06f, r + 0.02f);
                float core = 1f + 0.35f * Mathf.Clamp(1f - ang / half, 0f, 1f);
                float glow = Mathf.Exp(-Mathf.Pow(r * (S / 2f) / 26f, 2f)) * 0.55f;
                float v = Mathf.Clamp(Mathf.Max(cone * radial * core, glow), 0f, 1f);
                int i = (y * S + x) * 4;
                byte b = (byte)(v * 255);
                img[i] = b; img[i + 1] = b; img[i + 2] = b; img[i + 3] = b;
            }
        FlashlightTex = ImageTexture.CreateFromImage(Image.CreateFromData(S, S, false, Image.Format.Rgba8, img));

        const int R = 256;
        var rad = new byte[R * R * 4];
        for (int y = 0; y < R; y++)
            for (int x = 0; x < R; x++)
            {
                float dx = x + 0.5f - R / 2f, dy = y + 0.5f - R / 2f;
                float r = Mathf.Sqrt(dx * dx + dy * dy) / (R / 2f);
                float v = Mathf.Clamp(1f - r, 0f, 1f);
                v = v * v * (3 - 2 * v);
                int i = (y * R + x) * 4;
                byte b = (byte)(v * 255);
                rad[i] = b; rad[i + 1] = b; rad[i + 2] = b; rad[i + 3] = b;
            }
        RadialTex = ImageTexture.CreateFromImage(Image.CreateFromData(R, R, false, Image.Format.Rgba8, rad));

        var dot = new PixelCanvas(8, 8);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                float d = new Vector2(x - 3.5f, y - 3.5f).Length() / 4f;
                dot.Set(x, y, new Color(1, 1, 1, Mathf.Clamp(1 - d, 0, 1)));
            }
        SoftDotTex = dot.ToTexture();

        var ring = new PixelCanvas(16, 8);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 16; x++)
            {
                float ex = (x + 0.5f - 8) / 7.5f, ey = (y + 0.5f - 4) / 3.5f;
                float d = ex * ex + ey * ey;
                if (d <= 1f && d >= 0.55f) ring.Set(x, y, new Color(0.35f, 1f, 0.45f, 0.95f));
            }
        SelectionRingTex = ring.ToTexture();
    }

    // ================================================================ HUD

    private static void BuildHud()
    {
        Portraits = new ImageTexture[4];
        Color[] skins = { new(0.78f, 0.6f, 0.45f), new(0.55f, 0.38f, 0.26f), new(0.85f, 0.68f, 0.55f), new(0.4f, 0.28f, 0.2f) };
        for (int i = 0; i < 4; i++)
        {
            var c = new PixelCanvas(20, 20);
            c.Rect(0, 0, 20, 20, new Color(0.12f, 0.14f, 0.12f));
            c.Rect(3, 15, 14, 5, new Color(0.36f, 0.39f, 0.26f));          // épaules
            c.Ellipse(10, 11, 5, 6, skins[i]);                              // visage
            c.Ellipse(10, 6, 7, 4.5f, new Color(0.33f, 0.37f, 0.24f));      // casque
            c.HLine(3, 16, 8, new Color(0.22f, 0.25f, 0.16f));
            c.Set(8, 11, new Color(0.1f, 0.08f, 0.06f)); c.Set(12, 11, new Color(0.1f, 0.08f, 0.06f));
            c.HLine(9, 11, 14, skins[i].Darkened(0.35f));
            if (i == 1) c.Rect(6, 9, 8, 2, new Color(0.1f, 0.1f, 0.1f));     // lunettes
            if (i == 2) c.HLine(7, 13, 15, new Color(0.35f, 0.25f, 0.15f));  // barbe
            c.RectOutline(0, 0, 20, 20, new Color(0.45f, 0.45f, 0.4f));
            Portraits[i] = c.ToTexture();
        }
        var b = new PixelCanvas(3, 7);
        b.Rect(0, 2, 3, 5, new Color(0.8f, 0.62f, 0.2f));
        b.Rect(0, 0, 3, 2, new Color(0.7f, 0.7f, 0.68f));
        b.Set(1, 0, new Color(0.9f, 0.9f, 0.88f));
        BulletIcon = b.ToTexture();

        var p = new PixelCanvas(10, 8);
        for (int i = 0; i < 3; i++) { p.Rect(0, i * 3, 10, 2, new Color(0.6f, 0.43f, 0.25f)); p.HLine(0, 9, i * 3 + 2, new Color(0.3f, 0.2f, 0.1f)); }
        PlankIcon = p.ToTexture();

        var px = new PixelCanvas(1, 1);
        px.Set(0, 0, Colors.White);
        PixelTex = px.ToTexture();
    }
}
