using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.Art;

/// <summary>
/// Véhicules en volume : chaque modèle est une petite fonction 3D (u = largeur, v = longueur, capot vers v négatif,
/// z = hauteur) rendue par lancer de rayons dans la projection oblique du jeu (écran.y = monde.y − z, on voit le
/// dessus et la face sud). 16 orientations pré-rendues → les voitures peuvent être en biais, en travers,
/// à contresens, sans rotation de sprite (le pixel-art reste net et le volume reste vu du bon côté).
/// </summary>
public static class CarArt
{
    public const int Dirs = 16;

    private enum M : byte { None, Body, Trim, Glass, Roof, Head, Tail, Tire, Accent, SirenR, SirenB, Sign, Chassis, Cross, Rust }

    private sealed class Model
    {
        public float HalfW, HalfL; public int ZMax;
        public Func<float, float, float, M> Sample;
        public Color Body, Accent;
    }

    private static readonly Dictionary<string, Vector2> _offsets = new();

    /// <summary>Taille au sol (largeur, longueur) en pixels-monde — sert à réserver les cases.</summary>
    public static Vector2I Size(string id) => id switch
    {
        "car_ambulance" => new Vector2I(24, 56),
        "truck_flipped" => new Vector2I(26, 66),
        _ => new Vector2I(22, 48),
    };

    public static int DirIndex(float rot) => ((int)MathF.Round(rot / (MathF.Tau / Dirs)) % Dirs + Dirs) % Dirs;
    public static float DirAngle(int k) => k * MathF.Tau / Dirs;
    public static string Key(string id, int k) => $"{id}_{k}";
    /// <summary>Offset à donner au Sprite2D (centré) pour que le centre du véhicule au sol tombe sur sa position.</summary>
    public static Vector2 Offset(string id, int k) => _offsets.TryGetValue(Key(id, k), out var o) ? o : Vector2.Zero;

    public static void Register()
    {
        Register("car_police", Sedan(new Color(0.07f, 0.07f, 0.09f), new Color(0.88f, 0.88f, 0.9f), police: true, taxi: false));
        Register("car_taxi", Sedan(new Color(0.88f, 0.66f, 0.1f), default, police: false, taxi: true));
        Register("car_sedan0", Sedan(new Color(0.42f, 0.09f, 0.09f), default, false, false));
        Register("car_sedan1", Sedan(new Color(0.22f, 0.3f, 0.42f), default, false, false));
        Register("car_sedan2", Sedan(new Color(0.55f, 0.55f, 0.53f), default, false, false));
        Register("car_ambulance", Ambulance());
        Register("truck_flipped", FlippedTruck());
    }

    // ------------------------------------------------------------------ modèles

    private static Model Sedan(Color body, Color doors, bool police, bool taxi)
    {
        const float hw = 11, hl = 24;
        return new Model
        {
            HalfW = hw, HalfL = hl, ZMax = police || taxi ? 21 : 19, Body = body, Accent = doors,
            Sample = (u, v, z) =>
            {
                float au = MathF.Abs(u), av = MathF.Abs(v);
                if (au > hw + 1.5f || av > hl) return M.None;
                // rétroviseurs
                if (z >= 10 && z < 12 && MathF.Abs(v + 7) < 1.2f && au > hw && au <= hw + 1.5f) return M.Body;
                if (au > hw) return M.None;
                // roues (dépassent sous la caisse)
                if (z < 5 && MathF.Abs(av - 15) <= 4 && au >= 8) return M.Tire;
                if (z < 3) return M.None;
                if (z < 11)
                {
                    // caisse basse, coins arrondis, nez et coffre légèrement fuyants
                    if (au > 9 && av > 21.5f) return M.None;
                    if (z >= 9 && av > 23) return M.None;
                    if (z < 6 && av > 22.5f) return M.Trim; // pare-chocs
                    if (z >= 6 && z < 9 && av > 22.5f && au >= 5.5f && au <= 9.5f) return v < 0 ? M.Head : M.Tail;
                    if (doors.A > 0 && au > 9.2f && v > -8 && v < 12 && z < 10) return M.Accent;
                    if (taxi && au > 9.2f && z >= 7 && z < 8.5f && v > -8 && v < 12) return ((int)MathF.Floor((v + 20) / 2) & 1) == 0 ? M.Trim : M.Accent;
                    if (au > 10.3f && z < 9 && MathF.Abs(v - 2) < 0.6f) return M.Trim; // jointure de portières
                    return M.Body;
                }
                if (z < 19)
                {
                    // habitacle : pare-brise incliné vers l'arrière, lunette arrière inclinée vers l'avant
                    float t = z - 11;
                    float front = -8 + t * 1.0f, rear = 13 - t * 0.8f, side = hw - 1.2f - t * 0.3f;
                    if (v < front || v > rear || au > side) return M.None;
                    if (z >= 18) return M.Roof;
                    if (MathF.Abs(v - 2.5f) < 1f && au > side - 1.5f) return M.Body; // montant central
                    return M.Glass;
                }
                if (police && z < 21 && au <= 7 && MathF.Abs(v - 2) <= 1.5f) return u < 0 ? M.SirenR : M.SirenB;
                if (taxi && z < 21 && au <= 3.5f && MathF.Abs(v - 2) <= 1.5f) return M.Sign;
                return M.None;
            },
        };
    }

    private static Model Ambulance()
    {
        const float hw = 12, hl = 28;
        return new Model
        {
            HalfW = hw, HalfL = hl, ZMax = 28, Body = new Color(0.9f, 0.9f, 0.88f), Accent = new Color(0.82f, 0.1f, 0.1f),
            Sample = (u, v, z) =>
            {
                float au = MathF.Abs(u), av = MathF.Abs(v);
                if (au > hw || av > hl) return M.None;
                if (z < 5 && (MathF.Abs(v + 19) <= 4 || MathF.Abs(v - 18) <= 4) && au >= 9) return M.Tire;
                if (z < 3) return M.None;
                if (v < -10)
                {
                    // cabine
                    if (au > 10 && v < -26) return M.None;
                    if (z < 12)
                    {
                        if (z < 6 && v < -27) return M.Trim;
                        if (z >= 7 && z < 10 && v < -27 && au >= 6 && au <= 10.5f) return M.Head;
                        return M.Body;
                    }
                    float t = z - 12;
                    if (z >= 20 || v < -22 + t * 0.9f) return M.None;
                    return z >= 19 ? M.Roof : M.Glass;
                }
                // cellule sanitaire (caisson)
                if (z >= 25)
                {
                    if (z < 27 && v < -7 && au <= 9) return u < 0 ? M.SirenR : M.SirenB;
                    return M.None;
                }
                if (z >= 24)
                {
                    float cv = v - 9;
                    if ((au <= 1.8f && MathF.Abs(cv) <= 7) || (MathF.Abs(cv) <= 1.8f && au <= 7)) return M.Cross;
                    return M.Roof;
                }
                if (z >= 11 && z < 14) return M.Accent; // bande rouge
                if (z >= 7 && z < 10 && v > 27 && au >= 7) return M.Tail;
                if (v > 27.3f && au < 0.6f && z > 5) return M.Trim; // portes arrière
                if (z >= 15 && z < 21 && au > 11.3f && v > -6 && v < 4) return M.Glass;
                return M.Body;
            },
        };
    }

    private static Model FlippedTruck()
    {
        const float hw = 13, hl = 33;
        return new Model
        {
            HalfW = hw, HalfL = hl, ZMax = 22, Body = new Color(0.62f, 0.64f, 0.66f), Accent = new Color(0.2f, 0.35f, 0.55f),
            Sample = (u, v, z) =>
            {
                float au = MathF.Abs(u), av = MathF.Abs(v);
                if (au > hw || av > hl) return M.None;
                // camion sur le toit : caisse et cabine au sol, châssis et roues en l'air
                if (v < -16)
                {
                    if (au > 11 || v < -32) return M.None;
                    if (z < 12) return z < 4 ? M.Glass : (z > 9 ? M.Trim : M.Accent);
                }
                else if (z < 14)
                {
                    if (z >= 5 && z < 7 && au > 12.3f) return M.Rust;
                    return M.Body;
                }
                // châssis
                int[] axles = { -24, 14, 24 };
                foreach (int a in axles)
                {
                    if (MathF.Abs(v - a) <= 4.2f && au >= 8 && z < 21) return M.Tire;
                    if (MathF.Abs(v - a) <= 1 && au < 8 && z < 16) return M.Chassis;
                }
                if (z < 17 && au >= 4 && au <= 7 && v > -31 && v < 32) return M.Chassis;
                if (z < 18 && v > -8 && v < 3 && u < -7 && u > -11) return M.Trim; // réservoir
                return M.None;
            },
        };
    }

    // ------------------------------------------------------------------ rendu

    private static Color Mat(Model m, M k, float u, float v, float z)
    {
        switch (k)
        {
            case M.Body: return m.Body;
            case M.Roof: return m.Body.Lightened(0.06f);
            case M.Trim: return new Color(0.13f, 0.13f, 0.14f);
            case M.Glass:
                // reflet du ciel nocturne : bande claire en diagonale
                float g = ((int)(u * 0.7f + v * 0.5f + z * 0.6f) & 7) == 0 ? 0.16f : 0f;
                return new Color(0.11f + g, 0.16f + g, 0.24f + g * 1.2f);
            case M.Head: return new Color(1f, 0.97f, 0.82f);
            case M.Tail: return new Color(0.85f, 0.08f, 0.06f);
            case M.Tire: return new Color(0.06f, 0.06f, 0.065f);
            case M.Accent: return m.Accent;
            case M.SirenR: return new Color(1f, 0.15f, 0.12f);
            case M.SirenB: return new Color(0.2f, 0.4f, 1f);
            case M.Sign: return new Color(1f, 0.92f, 0.6f);
            case M.Chassis: return new Color(0.2f, 0.19f, 0.18f);
            case M.Cross: return new Color(0.85f, 0.08f, 0.08f);
            case M.Rust: return new Color(0.42f, 0.24f, 0.14f);
        }
        return default;
    }

    private static bool Emissive(M k) => k is M.Head or M.Tail or M.SirenR or M.SirenB or M.Sign;

    private static void Register(string id, Model m)
    {
        float r = MathF.Sqrt(m.HalfW * m.HalfW + (m.HalfL + 1) * (m.HalfL + 1)) + 2;
        int R = (int)MathF.Ceiling(r);
        int w = 2 * R + 4, cx = R + 2, cy = R + m.ZMax + 2, h = cy + R + 4;
        for (int k = 0; k < Dirs; k++)
        {
            float a = DirAngle(k), ca = MathF.Cos(a), sa = MathF.Sin(a);
            // monde = R(a)·local ; local = R(−a)·monde
            M At(float x, float y, float z, out float u, out float v)
            {
                u = x * ca + y * sa; v = -x * sa + y * ca;
                return m.Sample(u, v, z);
            }
            var c = new PixelCanvas(w, h);
            var top = new bool[w * h];
            for (int sy = 0; sy < h; sy++)
                for (int sx = 0; sx < w; sx++)
                {
                    float x = sx - cx + 0.5f;
                    bool hit = false;
                    for (int zi = m.ZMax; zi >= 0 && !hit; zi--)
                    {
                        float z = zi + 0.5f, y = sy - cy + 0.5f + zi;
                        var mk = At(x, y, z, out float u, out float v);
                        if (mk == M.None) continue;
                        hit = true;
                        var col = Mat(m, mk, u, v, z);
                        float light;
                        bool isTop = At(x, y, z + 1, out _, out _) == M.None;
                        if (isTop) light = 1f;
                        else
                        {
                            // face verticale : on cherche la normale (dans le repère du véhicule) la plus tournée vers la caméra
                            float best = -9, nx = 0, ny = 1;
                            for (int d = 0; d < 4; d++)
                            {
                                float lu = d == 0 ? 1 : d == 1 ? -1 : 0, lv = d == 2 ? 1 : d == 3 ? -1 : 0;
                                float wx = lu * ca - lv * sa, wy = lu * sa + lv * ca;
                                if (m.Sample(u + lu * 1.2f, v + lv * 1.2f, z) != M.None) continue;
                                if (wy > best) { best = wy; nx = wx; ny = wy; }
                            }
                            light = 0.58f + 0.2f * Math.Max(0, ny) - 0.1f * nx;
                        }
                        // un peu plus sombre vers le bas de la caisse (occlusion du sol)
                        light *= 0.82f + 0.18f * Math.Min(1f, z / 8f);
                        if (Emissive(mk)) light = Math.Max(light, 0.95f);
                        c.Set(sx, sy, new Color(col.R * light, col.G * light, col.B * light, 1f));
                        top[sy * w + sx] = isTop && mk != M.Glass;
                    }
                    if (!hit)
                    {
                        // ombre portée au sol (légèrement décalée vers le bas-droite)
                        float y0 = sy - cy + 0.5f;
                        if (At(x - 2, y0 - 2, 4, out _, out _) != M.None || At(x - 1, y0 - 1, 1, out _, out _) != M.None)
                            c.Set(sx, sy, new Color(0, 0, 0, 0.5f));
                    }
                }
            // liseré clair sur l'arête dessus/côté, contour sombre
            var src = (byte[])c.Data.Clone();
            for (int sy = 0; sy < h; sy++)
                for (int sx = 0; sx < w; sx++)
                {
                    int i = (sy * w + sx) * 4;
                    if (src[i + 3] < 255) continue;
                    if (top[sy * w + sx] && sy + 1 < h && !top[(sy + 1) * w + sx] && src[i + 4 * w + 3] == 255)
                        c.Set(sx, sy, c.Get(sx, sy).Lightened(0.18f));
                    bool edge = false;
                    for (int d = 0; d < 4 && !edge; d++)
                    {
                        int nx = sx + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = sy + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h || src[(ny * w + nx) * 4 + 3] < 255) edge = true;
                    }
                    if (edge) c.Set(sx, sy, c.Get(sx, sy).Darkened(0.45f));
                }
            SpriteAtlas.Add(Key(id, k), c);
            _offsets[Key(id, k)] = new Vector2(w / 2f - cx, h / 2f - cy);
        }
    }
}
