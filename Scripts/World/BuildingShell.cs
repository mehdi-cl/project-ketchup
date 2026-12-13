using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.World;

/// <summary>
/// Extérieur d'un bâtiment, à la même échelle que l'intérieur : un étage de façade a la hauteur d'un étage visité.
/// <list type="bullet">
/// <item>Façade sud : un polygone texturé par pan de mur, accroché au sommet du vrai mur du rez-de-chaussée (portes, vitrines et
/// dégâts restent ceux du jeu) et qui monte étage par étage. La texture couvre quelques étages et se répète.</item>
/// <item>Vue de la rue, la façade est pleine tant qu'elle recouvre son propre bâtiment puis s'estompe : la tour continue hors
/// de l'écran sans cacher toute la ville derrière elle.</item>
/// <item>Vue d'un étage, la façade s'arrête sous cet étage : on voit les murs plonger vers la rue, restée en contrebas.</item>
/// <item>Toit : posé sur le dernier étage, visible dès qu'on regarde de plus haut.</item>
/// <item>Rien de tout cela n'est éclairé par les lumières 2D : nuit et clair de lune sont cuits, les fenêtres allumées restent vives.</item>
/// </list>
/// </summary>
public sealed class BuildingShell
{
    public int Id, Floors;
    /// <summary>Hauteur (px) jusqu'où la façade est dessinée vue de la rue.</summary>
    public float StreetH;

    private sealed class Face { public Polygon2D Poly; public float X0, X1, Y0, Y1, Shade = 1f; } // Y0/Y1 : pied de la façade à chaque bout (pan coupé : en biais)
    private readonly List<Face> _faces = new();
    private readonly List<Sprite2D> _roof = new();
    private int _view = -1;
    private float _alpha = -1f;
    private int _texH;

    private const int WH = GameConst.WallHeight, S = GameConst.StoreyHeight, G = GameConst.GroundWall;
    private const int In0 = 6, In1 = 9; // bande des murs dans une cellule : l'enveloppe s'arrête au nu extérieur du mur
    private const int TexStoreys = 8, FadeStoreys = 7;

    private static CanvasItemMaterial _mat;
    private static ShaderMaterial _faceMat;

    /// <summary>
    /// Façades : pleines, sauf une découpe ronde autour de chaque point à dégager (soldats, curseur). La découpe ne
    /// s'applique qu'aux façades situées devant ce point (plus au sud) : celles du fond restent intactes.
    /// </summary>
    private const string FaceShader = @"
shader_type canvas_item;
render_mode unshaded;
uniform vec4 holes[8];          // xy : position écran (0..1), z : rayon (en hauteurs d'écran, signé), w : Y monde du point
uniform int hole_count = 0;
uniform float aspect = 1.7778;
instance uniform float base_y = 0.0;
void fragment() {
    vec4 c = texture(TEXTURE, UV) * COLOR;
    float keep = 1.0;
    for (int i = 0; i < hole_count; i++) {
        if (holes[i].w > base_y + 6.0) continue;
        vec2 d = SCREEN_UV - holes[i].xy;
        d.x *= aspect;
        float r = abs(holes[i].z);
        // Rayon positif : la façade est coupée au-dessus du point (une arche), on voit la rue et tout ce qui est derrière.
        // Rayon négatif : simple découpe ronde.
        float dist = holes[i].z > 0.0 && d.y < 0.0 ? abs(d.x) : length(d);
        keep = min(keep, smoothstep(r * 0.88, r, dist));
    }
    c.a *= keep;
    COLOR = c;
}";

    /// <summary>Points à dégager pour cette image (au plus 8).</summary>
    public static void SetHoles(Vector4[] holes, int count, float aspect)
    {
        if (_faceMat == null) return;
        _faceMat.SetShaderParameter("holes", holes);
        _faceMat.SetShaderParameter("hole_count", count);
        _faceMat.SetShaderParameter("aspect", aspect);
    }

    public static List<BuildingShell> Build(CityPlan plan, LevelLayer[] levels)
    {
        _mat ??= new CanvasItemMaterial { LightMode = CanvasItemMaterial.LightModeEnum.Unshaded };
        _faceMat ??= new ShaderMaterial { Shader = new Shader { Code = FaceShader } };
        var list = new List<BuildingShell>();
        foreach (var b in plan.Buildings) list.Add(BuildOne(plan, b, levels));
        return list;
    }

    /// <summary>Ajuste façades et toit à l'étage regardé. <paramref name="alpha"/> : 1 normal, &lt;1 quand un soldat est derrière, 0 dedans.</summary>
    public void Update(int view, float alpha)
    {
        if (view == _view && alpha == _alpha) return;
        _view = view; _alpha = alpha;
        foreach (var r in _roof) r.Visible = view > Floors - 1;
        float top = GameConst.Elev(Floors - 1) + WH;
        foreach (var f in _faces)
        {
            float h = view == 0 || view >= Floors ? top : GameConst.Elev(view); // pleine hauteur : une tour est un bloc
            if (h <= G + 1 || alpha <= 0.01f) { f.Poly.Visible = false; continue; }
            f.Poly.Visible = true;
            float vb = _texH, vt = _texH - (h - G);
            f.Poly.Polygon = new[] { new Vector2(f.X0, f.Y0 - G), new Vector2(f.X1, f.Y1 - G), new Vector2(f.X1, f.Y1 - h), new Vector2(f.X0, f.Y0 - h) };
            f.Poly.UV = new[] { new Vector2(f.X0, vb), new Vector2(f.X1, vb), new Vector2(f.X1, vt), new Vector2(f.X0, vt) };
            f.Poly.Color = new Color(f.Shade, f.Shade, f.Shade, alpha);
        }
    }

    private static Color Night(float moon)
    {
        var a = GameConst.NightColor; var m = MoonBaker.MoonColor * MoonBaker.MoonEnergy;
        return new Color(a.R + m.R * moon, a.G + m.G * moon, a.B + m.B * moon);
    }

    private static BuildingShell BuildOne(CityPlan plan, BuildingInfo b, LevelLayer[] levels)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        foreach (var c in b.Cells) { x0 = Math.Min(x0, c.X); x1 = Math.Max(x1, c.X); y0 = Math.Min(y0, c.Y); y1 = Math.Max(y1, c.Y); }
        int w = x1 - x0 + 1, h = y1 - y0 + 1, pw = w * 16, ph = h * 16;
        var foot = new bool[w * h];
        foreach (var c in b.Cells) foot[(c.Y - y0) * w + c.X - x0] = true;
        bool Foot(int cx, int cy) => (uint)cx < (uint)w && (uint)cy < (uint)h && foot[cy * w + cx];

        // Pans coupés : 1 = « / », 2 = « \ » (murs extérieurs obliques du rez-de-chaussée, identiques à tous les étages).
        var dg = new byte[w * h];
        foreach (var c in b.Cells)
        {
            var sp = plan.Structs[plan.Idx(c.X, c.Y)];
            if (sp.Has && sp.Exterior && sp.Variant is StructVariant.DiagUp or StructVariant.DiagDown)
                dg[(c.Y - y0) * w + c.X - x0] = (byte)(sp.Variant == StructVariant.DiagUp ? 1 : 2);
        }

        WallMat mat = WallMat.Brick;
        foreach (var c in b.Cells)
        {
            var sp = plan.Structs[plan.Idx(c.X, c.Y)];
            if (sp.Has && sp.Exterior && sp.Kind == StructKind.Wall) { mat = sp.Mat; break; }
        }

        var shell = new BuildingShell { Id = b.Id, Floors = b.Floors };

        // ---------- masque du toit, au pixel : l'emprise, rognée jusqu'au nu extérieur des murs
        var mask = new bool[pw * ph];
        for (int py = 0; py < ph; py++)
            for (int px = 0; px < pw; px++)
            {
                int cx = px >> 4, cy = py >> 4, lx = px & 15, ly = py & 15;
                if (!foot[cy * w + cx]) continue;
                int d = dg[cy * w + cx];
                if (d == 1) { if (Foot(cx + 1, cy + 1) ? lx + ly < 15 : lx + ly > 16) continue; mask[py * pw + px] = true; continue; }
                if (d == 2) { if (Foot(cx - 1, cy + 1) ? lx - ly > 1 : ly - lx > 1) continue; mask[py * pw + px] = true; continue; }
                // Cellule d'angle au bout d'un pan coupé : le toit file en biais de la pointe de la diagonale jusqu'au nu
                // du mur droit, au lieu de faire un décrochement.
                bool joined = false, keepPx = true;
                for (int q = 0; q < 4 && !joined; q++)
                {
                    int ex = (q & 1) == 0 ? 1 : -1, ey = (q & 2) == 0 ? 1 : -1;   // l'angle rogné est du côté (−ex, −ey)
                    if (Foot(cx - ex, cy) || Foot(cx, cy - ey)) continue;
                    float u = ex > 0 ? lx : 15 - lx, v = ey > 0 ? ly : 15 - ly;
                    if ((uint)(cx + ex) < (uint)w && (uint)(cy - ey) < (uint)h && dg[(cy - ey) * w + cx + ex] != 0) { joined = true; keepPx = u >= 16f - 0.625f * (v + 1); }
                    else if ((uint)(cx - ex) < (uint)w && (uint)(cy + ey) < (uint)h && dg[(cy + ey) * w + cx - ex] != 0) { joined = true; keepPx = v >= 16f - 0.625f * (u + 1); }
                }
                if (joined) { mask[py * pw + px] = keepPx; continue; }
                int sx = lx < In0 ? -1 : lx > In1 ? 1 : 0, sy = ly < In0 ? -1 : ly > In1 ? 1 : 0;
                if (sx != 0 && !Foot(cx + sx, cy)) continue;
                if (sy != 0 && !Foot(cx, cy + sy)) continue;
                if (sx != 0 && sy != 0 && !Foot(cx + sx, cy + sy)) continue;
                mask[py * pw + px] = true;
            }
        bool M(int px, int py) => (uint)px < (uint)pw && (uint)py < (uint)ph && mask[py * pw + px];

        // ---------- toit
        var roof = new Color[pw * ph];
        Color baseC = mat switch
        {
            WallMat.Brick => new Color(0.30f, 0.27f, 0.26f),
            WallMat.Concrete => new Color(0.40f, 0.40f, 0.39f),
            WallMat.Office => new Color(0.33f, 0.36f, 0.41f),
            _ => new Color(0.42f, 0.38f, 0.33f),
        };
        Color parapet = mat switch
        {
            WallMat.Brick => new Color(0.56f, 0.44f, 0.38f),
            WallMat.Office => new Color(0.60f, 0.63f, 0.68f),
            _ => new Color(0.62f, 0.62f, 0.60f),
        };
        Color nRoof = Night(0.62f), nPar = Night(0.9f), nFace = Night(MoonBaker.FaceGain);
        for (int py = 0; py < ph; py++)
            for (int px = 0; px < pw; px++)
            {
                if (!mask[py * pw + px]) continue;
                int edge = 9;
                for (int d = 1; d <= 4 && edge == 9; d++)
                    if (!M(px - d, py) || !M(px + d, py) || !M(px, py - d) || !M(px, py + d) || !M(px - d, py - d) || !M(px + d, py + d) || !M(px - d, py + d) || !M(px + d, py - d)) edge = d;
                float n = (Rng.Hash01(px + x0 * 16, py + y0 * 16, 911) - 0.5f) * 0.06f;
                Color col;
                if (edge <= 2) col = (edge == 1 ? parapet : parapet.Lightened(0.12f)) * nPar;
                else
                {
                    col = new Color(baseC.R + n, baseC.G + n, baseC.B + n);
                    bool seam = mat == WallMat.Office ? (px % 16 == 0 || py % 16 == 0) : mat == WallMat.Brick ? px % 24 == 11 : (px % 32 == 0 || py % 32 == 0);
                    if (seam) col = col.Darkened(0.16f);
                    // ombre du parapet côté lune (sud-ouest) : la lune est basse, l'acrotère projette vers le nord-est
                    if (edge <= 4 && (!M(px - edge, py) || !M(px, py + edge) || !M(px - edge, py + edge))) col = col.Darkened(0.35f);
                    col *= nRoof;
                }
                col.A = 1f;
                roof[py * pw + px] = col;
            }

        // Équipements de toiture : climatiseurs, lanterneaux, édicule d'escalier, balises des tours.
        var rng = new Rng(plan.Seed * 31 + b.Id * 7919);
        bool Clear(int rx, int ry, int rw, int rh)
        {
            for (int y = ry - 4; y < ry + rh + 4; y += 2)
                for (int x = rx - 4; x < rx + rw + 4; x += 2)
                    if (!M(x, y) || roof[y * pw + x].A > 1.5f) return false;
            return true;
        }
        void Put(int x, int y, Color c, float moon = 0.8f, bool emissive = false)
        {
            if (!M(x, y)) return;
            if (!emissive) c *= Night(moon);
            c.A = 2f; // marqueur « occupé », ramené à 1 à l'écriture
            roof[y * pw + x] = c;
        }
        void Box(int rx, int ry, int rw, int rh, int front, Color top, Color face)
        {
            for (int y = 0; y < rh + 3; y++)
                for (int x = 0; x < rw + 3; x++)
                {
                    int qx = rx + 2 + x, qy = ry - 3 + y; // ombre portée vers le nord-est
                    if (M(qx, qy) && roof[qy * pw + qx].A < 1.5f) { var c = roof[qy * pw + qx]; roof[qy * pw + qx] = new Color(c.R * 0.55f, c.G * 0.55f, c.B * 0.6f, 1f); }
                }
            for (int y = 0; y < rh; y++)
                for (int x = 0; x < rw; x++)
                {
                    bool f = y >= rh - front;
                    var c = f ? face : top;
                    if (x == 0 || (!f && y == 0)) c = c.Lightened(0.15f);
                    if (x == rw - 1) c = c.Darkened(0.25f);
                    Put(rx + x, ry + y, c, f ? MoonBaker.FaceGain : 0.8f);
                }
        }
        if (b.Stairs.X >= 0 && b.Floors > 1)
        {
            int rx = (b.Stairs.X - x0) * 16 - 2, ry = (b.Stairs.Y - y0) * 16 - 6;
            if (Clear(rx, ry, 20, 20))
            {
                Box(rx, ry, 20, 20, 9, parapet.Darkened(0.25f), parapet.Darkened(0.05f));
                for (int y = 0; y < 7; y++) for (int x = 0; x < 5; x++) Put(rx + 8 + x, ry + 13 + y, new Color(0.20f, 0.17f, 0.15f));
            }
        }
        int tries = b.Cells.Count / 5;
        for (int k = 0; k < tries; k++)
        {
            int kind = rng.Next(5);
            int rw = kind switch { 0 or 1 => 12, 2 => 18, 3 => 7, _ => 14 }, rh = kind switch { 0 or 1 => 10, 2 => 12, 3 => 7, _ => 10 };
            int rx = rng.Range(6, Math.Max(6, pw - rw - 6)), ry = rng.Range(6, Math.Max(6, ph - rh - 6));
            if (!Clear(rx, ry, rw, rh)) continue;
            switch (kind)
            {
                case 0: case 1: // climatiseur
                    Box(rx, ry, rw, rh, 4, new Color(0.62f, 0.64f, 0.65f), new Color(0.40f, 0.42f, 0.44f));
                    for (int a = 0; a < 20; a++)
                    {
                        float t = a / 20f * Mathf.Tau;
                        Put(rx + 6 + (int)MathF.Round(MathF.Cos(t) * 3f), ry + 3 + (int)MathF.Round(MathF.Sin(t) * 2f), new Color(0.25f, 0.26f, 0.28f));
                    }
                    break;
                case 2: // lanterneau, parfois éclairé par en dessous
                {
                    bool lit = rng.Chance(0.2f);
                    for (int y = 0; y < rh; y++)
                        for (int x = 0; x < rw; x++)
                        {
                            bool fr = x == 0 || y == 0 || x == rw - 1 || y == rh - 1 || x == rw / 2;
                            if (fr) Put(rx + x, ry + y, new Color(0.55f, 0.56f, 0.58f));
                            else if (lit) Put(rx + x, ry + y, new Color(0.95f, 0.78f, 0.42f) * (0.75f + 0.25f * Rng.Hash01(x, y, b.Id)), 0, true);
                            else Put(rx + x, ry + y, new Color(0.20f, 0.30f, 0.42f).Lightened((x + y) % 7 == 0 ? 0.25f : 0f));
                        }
                    break;
                }
                case 3: // bouche de ventilation
                    Box(rx, ry, rw, rh, 3, new Color(0.50f, 0.50f, 0.50f), new Color(0.32f, 0.32f, 0.33f));
                    break;
                default: // gaine technique
                    Box(rx, ry, rw, rh, 5, new Color(0.46f, 0.44f, 0.42f), new Color(0.30f, 0.29f, 0.28f));
                    for (int x = 2; x < rw - 2; x += 3) Put(rx + x, ry + rh - 3, new Color(0.15f, 0.15f, 0.16f));
                    break;
            }
        }
        if (b.Floors >= 10) // balises rouges aux angles des tours
            for (int k = 0; k < 4; k++)
            {
                int cxp = (k & 1) == 0 ? In0 + 5 : pw - In0 - 7, cyp = (k & 2) == 0 ? In0 + 5 : ph - In0 - 7;
                for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++) Put(cxp + x, cyp + y, new Color(1f, 0.18f, 0.12f), 0, true);
            }

        // ---------- toit : une tranche par rangée de cellules, posée sur le dernier étage (triée en Y avec lui)
        var rdata = new byte[pw * ph * 4];
        for (int i = 0; i < pw * ph; i++)
        {
            if (!mask[i]) continue;
            var c = roof[i];
            rdata[i * 4] = (byte)(Math.Clamp(c.R, 0f, 1f) * 255f); rdata[i * 4 + 1] = (byte)(Math.Clamp(c.G, 0f, 1f) * 255f);
            rdata[i * 4 + 2] = (byte)(Math.Clamp(c.B, 0f, 1f) * 255f); rdata[i * 4 + 3] = 255;
        }
        var roofTex = ImageTexture.CreateFromImage(Image.CreateFromData(pw, ph, false, Image.Format.Rgba8, rdata));
        var top = levels[b.Floors - 1].Entities;
        for (int r = 0; r < h; r++)
        {
            var sp = new Sprite2D
            {
                Name = $"Roof{b.Id}_{r}",
                Texture = roofTex,
                RegionEnabled = true,
                RegionRect = new Rect2(0, r * 16, pw, 16),
                Centered = false,
                // Demi-pixel : après les murs de la rangée (dont le toit couvre le chapeau), avant tout ce qui est plus au sud.
                Position = new Vector2(x0 * 16, (y0 + r + 1) * 16 + 0.5f),
                Offset = new Vector2(0, -16.5f - WH * GameConst.Up),
                Material = _mat,
                Visible = false,
            };
            top.AddChild(sp);
            shell._roof.Add(sp);
        }

        // ---------- façade : texture de quelques étages, répétée verticalement
        int th = TexStoreys * S;
        shell._texH = th;
        var fdata = new byte[pw * th * 4];
        for (int row = 0; row < th; row++)
            for (int px = 0; px < pw; px++)
            {
                var c = FacePixel(mat, px + x0 * 16, th - 1 - row, b.Id, out bool emissive);
                // Pleines et lisibles : une façade est un mur éclairé par la ville, pas un aplat noir.
                if (!emissive) c = new Color(c.R * nFace.R * 1.9f + 0.02f, c.G * nFace.G * 1.75f + 0.022f, c.B * nFace.B * 1.35f + 0.03f);
                int i = (row * pw + px) * 4;
                fdata[i] = (byte)(Math.Clamp(c.R, 0f, 1f) * 255f); fdata[i + 1] = (byte)(Math.Clamp(c.G, 0f, 1f) * 255f);
                fdata[i + 2] = (byte)(Math.Clamp(c.B, 0f, 1f) * 255f); fdata[i + 3] = 255;
            }
        var faceTex = ImageTexture.CreateFromImage(Image.CreateFromData(pw, th, false, Image.Format.Rgba8, fdata));
        float street = 0;
        for (int r = 0; r < h; r++)
        {
            int py = r * 16 + In1;
            bool Run(int qx) => mask[py * pw + qx] && !M(qx, py + 1) && dg[r * w + (qx >> 4)] == 0;
            // Pans coupés tournés vers le sud : une façade en biais par cellule, dans la continuité des façades droites.
            for (int cx = 0; cx < w; cx++)
            {
                int d = dg[r * w + cx];
                if (d == 0 || Foot(d == 1 ? cx + 1 : cx - 1, r + 1)) continue;
                var dp = new Polygon2D
                {
                    Name = $"FaceD{b.Id}_{r}_{cx}",
                    Texture = faceTex,
                    TextureRepeat = CanvasItem.TextureRepeatEnum.Enabled,
                    Material = _faceMat,
                    Position = new Vector2(x0 * 16, (y0 + r + 1) * 16 + 0.5f),
                    Scale = new Vector2(1, GameConst.Up),
                    Visible = false,
                };
                dp.SetInstanceShaderParameter("base_y", (y0 + r + 1) * 16f);
                levels[0].Entities.AddChild(dp);
                shell._faces.Add(d == 1
                    ? new Face { Poly = dp, X0 = cx * 16, X1 = cx * 16 + 16, Y0 = -0.5f, Y1 = -0.5f - 16f * GameConst.Tilt, Shade = 0.72f }    // « / » : regarde le sud-est, à l'ombre
                    : new Face { Poly = dp, X0 = cx * 16, X1 = cx * 16 + 16, Y0 = -0.5f - 16f * GameConst.Tilt, Y1 = -0.5f, Shade = 1.18f }); // « \ » : regarde le sud-ouest, vers la lune
            }
            for (int px = 0; px < pw; px++)
            {
                if (!Run(px)) continue;
                int start = px;
                while (px + 1 < pw && Run(px + 1)) px++;
                var poly = new Polygon2D
                {
                    Name = $"Face{b.Id}_{r}_{start}",
                    Texture = faceTex,
                    TextureRepeat = CanvasItem.TextureRepeatEnum.Enabled,
                    Material = _faceMat,
                    Position = new Vector2(x0 * 16, (y0 + r + 1) * 16 + 0.5f),
                    Scale = new Vector2(1, GameConst.Up), // debout : pas tassée par l'inclinaison de la vue
                    Visible = false,
                };
                poly.SetInstanceShaderParameter("base_y", (y0 + r + 1) * 16f);
                levels[0].Entities.AddChild(poly);
                var f = new Face { Poly = poly, X0 = start, X1 = px + 1, Y0 = In1 - 15.5f, Y1 = In1 - 15.5f };
                shell._faces.Add(f);
                street = Math.Max(street, (GameConst.Elev(b.Floors - 1) + WH) * GameConst.Up); // profondeur de sol que la façade recouvre
            }
        }
        shell.StreetH = street;
        return shell;
    }

    /// <summary>Pixel de façade. wx : colonne monde (px), above : hauteur au-dessus du mur du rez-de-chaussée.</summary>
    private static Color FacePixel(WallMat mat, int wx, int above, int id, out bool emissive)
    {
        emissive = false;
        int storey = above / S;               // 0 = premier étage
        int ly = S - 1 - above % S;           // 0 en haut de l'étage
        int cell = wx >> 4, lx = wx & 15;
        float n = (Rng.Hash01(wx, above, 37) - 0.5f) * 0.04f;

        if (mat == WallMat.Office)
        {
            // Mur-rideau : grands vitrages d'une trame (16 px) sur toute la hauteur d'étage, fins meneaux d'aluminium,
            // nez de dalle discret. Chaque vitrage a sa teinte, le ciel s'y reflète en dégradé et les tours d'en face
            // y dessinent de larges plages claires.
            var (glass, frame) = (id % 4) switch
            {
                1 => (new Color(0.07f, 0.26f, 0.27f), new Color(0.30f, 0.38f, 0.38f)),   // vert d'eau
                2 => (new Color(0.30f, 0.21f, 0.10f), new Color(0.40f, 0.33f, 0.24f)),   // bronze doré
                3 => (new Color(0.13f, 0.17f, 0.25f), new Color(0.34f, 0.37f, 0.42f)),   // acier bleuté
                _ => (new Color(0.10f, 0.18f, 0.27f), new Color(0.33f, 0.38f, 0.46f)),   // bleu
            };
            if (ly == 0) return frame.Lightened(0.25f);                                // nez de dalle (arête éclairée)
            if (ly == 1) return frame.Darkened(0.25f);
            if (lx == 0) return frame;                                                 // meneau
            if (lx == 15) return frame.Darkened(0.35f);
            float lit = Rng.Hash01(cell, storey, id * 13 + 5);
            bool floorLit = Rng.Hash01(storey, id, 77) < 0.07f;                        // un plateau entier resté allumé
            if (lit < (floorLit ? 0.55f : 0.06f))
            {
                emissive = true;
                var c = (lit * 100f) % 1f < 0.3f ? new Color(0.78f, 0.90f, 1f) : new Color(1f, 0.86f, 0.55f);
                float body = ly > S - 9 ? 0.55f : ly < 6 ? 1f : 0.82f;                 // plafonnier en haut, mobilier en bas
                if (ly > S - 9 && Rng.Hash01(wx / 3, storey, id + 4) < 0.4f) body = 0.3f;   // silhouettes de bureaux
                return c * body * (0.85f + 0.15f * Rng.Hash01(cell, storey, id + 1));
            }
            if (ly >= S - 4) return glass.Darkened(0.45f);                             // allège opaque
            float pane = (Rng.Hash01(cell, storey, id * 7 + 2) - 0.5f) * 0.05f;        // teinte propre à chaque vitrage
            float sky = (1f - (ly - 2) / (float)(S - 6)) * 0.16f + 0.05f;                      // ciel reflété : plus clair en haut
            float refl = Mathf.SmoothStep(0.45f, 0.75f, Rng.Noise2D(wx / 60f, above / 90f, id * 3 + 1)) * 0.10f;
            float streak = (lx + ly * 2 + cell * 5) % 23 < 2 ? 0.07f : 0f;             // reflet en biais
            float v = pane + sky + refl + streak + n * 0.5f;
            return new Color(glass.R + v * 0.85f, glass.G + v, glass.B + v * 1.05f);
        }
        // Une fenêtre haute par cellule et par étage, comme celles du rez-de-chaussée.
        if (lx >= 3 && lx <= 12 && ly >= 6 && ly <= 21)
        {
            if (lx == 3 || lx == 12 || ly == 6 || ly == 21 || lx == 8 || ly == 13) return new Color(0.23f, 0.22f, 0.24f);
            float lit = Rng.Hash01(cell, storey, id * 17 + 3);
            if (lit < 0.07f)
            {
                emissive = true;
                var c = lit < 0.015f ? new Color(0.70f, 0.85f, 1f) : new Color(1f, 0.80f, 0.42f);
                bool curtain = lit > 0.035f && (lx < 6 || lx > 10);
                return c * (curtain ? 0.55f : 0.9f) * (0.85f + 0.15f * Rng.Hash01(wx, above, id));
            }
            if (lit > 0.9f && Rng.Hash01(wx / 2, above / 2, id + 9) > 0.4f) return new Color(0.04f, 0.04f, 0.05f); // vitre brisée
            return new Color(0.16f, 0.22f, 0.30f).Lightened((lx - ly + 32) % 9 == 0 ? 0.22f : 0f).Darkened((ly - 6) / 15f * 0.15f);
        }
        if ((ly == 22 || ly == 23) && lx >= 2 && lx <= 13) return ly == 22 ? new Color(0.68f, 0.66f, 0.62f) : new Color(0.25f, 0.22f, 0.20f); // appui
        if (ly <= 1) return mat == WallMat.Brick ? new Color(0.50f, 0.42f, 0.38f) : new Color(0.40f, 0.40f, 0.40f);                          // bandeau d'étage

        switch (mat)
        {
            case WallMat.Brick:
            {
                return Ketchup.Art.StructureArt.Brick(wx, -above, id);
            }
            case WallMat.Concrete:
                if (lx == 0) return new Color(0.36f, 0.36f, 0.36f);
                return new Color(0.50f + n, 0.50f + n, 0.50f + n);
            default:
                return new Color(0.64f + n, 0.62f + n, 0.56f + n);
        }
    }
}
