using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Ketchup.Horde;

/// <summary>
/// Flow Field global multi-étages (champ de vecteurs) pour des milliers de zombies.
/// Graphe = grille 3D (niveau, y, x) : 8 voisins par plan + arêtes verticales aux escaliers.
/// Un Dijkstra multi-sources pondéré par les coûts de la grille (sol 1, fenêtres, portes, barricades, murs = franchissables
/// "en les cassant", vide/mobilier = 255 infranchissable) produit un champ d'intégration, puis une direction par cellule :
/// 0..7 = directions planes, <see cref="Up"/> / <see cref="Down"/> = prendre l'escalier. Lecture en O(1) par zombie.
/// Calcul sur un thread de fond à partir d'un instantané des coûts ; échange atomique sur le thread principal.
/// </summary>
public sealed class FlowField
{
    public const int Unreachable = int.MaxValue;
    public const byte NoDir = 255, Up = 8, Down = 9;
    public const int StairCost = 30;

    public static readonly int[] DX = { 0, 1, 1, 1, 0, -1, -1, -1 };
    public static readonly int[] DY = { -1, -1, 0, 1, 1, 1, 0, -1 };

    public readonly int W, H, L, Plane;
    public int[] Dist { get; private set; }
    public byte[] Dir { get; private set; }
    public bool Ready { get; private set; }
    public int Generation { get; private set; }
    public double LastComputeMs { get; private set; }

    private Task<(int[] dist, byte[] dir, double ms)> _job;
    private readonly byte[] _stairs, _link;

    public FlowField(int w, int h, int levels, byte[] stairUp, byte[] baseLink)
    {
        W = w; H = h; L = levels; Plane = w * h;
        _stairs = stairUp; // escaliers fixes : partagé en lecture seule
        _link = baseLink;  // liaisons sous-sol / rez-de-chaussée (rampes, cage, cabine)
        Dist = new int[Plane * L];
        Dir = new byte[Plane * L];
        Array.Fill(Dist, Unreachable);
        Array.Fill(Dir, NoDir);
    }

    public bool Busy => _job != null && !_job.IsCompleted;

    /// <summary>Lance un recalcul si aucun n'est en cours. Retourne faux si occupé (redemander plus tard).</summary>
    public bool Request(byte[] cost, List<int> targets)
    {
        if (Busy) return false;
        var snap = (byte[])cost.Clone();
        var tg = targets.ToArray();
        int w = W, h = H, l = L;
        var stairs = _stairs; var link = _link;
        _job = Task.Run(() => Compute(w, h, l, snap, stairs, link, tg));
        return true;
    }

    /// <summary>À appeler chaque frame : échange les tableaux quand le calcul de fond est terminé.</summary>
    public void Poll()
    {
        if (_job == null || !_job.IsCompleted) return;
        if (_job.IsCompletedSuccessfully)
        {
            var (d, dir, ms) = _job.Result;
            Dist = d; Dir = dir;
            LastComputeMs = ms;
            Ready = true;
            Generation++;
        }
        _job = null;
    }

    /// <summary>Calcul synchrone (utilisé au démarrage).</summary>
    public void ComputeNow(byte[] cost, List<int> targets)
    {
        var (d, dir, ms) = Compute(W, H, L, (byte[])cost.Clone(), _stairs, _link, targets.ToArray());
        Dist = d; Dir = dir; LastComputeMs = ms; Ready = true; Generation++;
    }

    private static (int[], byte[], double) Compute(int w, int h, int levels, byte[] cost, byte[] stairs, byte[] link, int[] targets)
    {
        // Le sous-sol est rangé en fin de grille mais se trouve sous le niveau 0 : ses liaisons passent par « link ».
        int B = levels > GameConst.Basement ? GameConst.Basement : -1;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int plane = w * h, n = plane * levels;
        var dist = new int[n];
        var dir = new byte[n];
        Array.Fill(dist, Unreachable);
        Array.Fill(dir, NoDir);
        var pq = new PriorityQueue<int, int>(plane / 2);
        foreach (int t in targets)
        {
            if ((uint)t >= (uint)n) continue;
            dist[t] = 0;
            pq.Enqueue(t, 0);
        }
        while (pq.TryDequeue(out int c, out int d))
        {
            if (d > dist[c]) continue;
            int l = c / plane, rem = c - l * plane, cx = rem % w, cy = rem / w, lo = l * plane;
            for (int k = 0; k < 8; k++)
            {
                int nx = cx + DX[k], ny = cy + DY[k];
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                int ni = lo + ny * w + nx;
                byte cc = cost[ni];
                if (cc == 255) continue;
                bool diag = (k & 1) == 1;
                if (diag && (cost[lo + cy * w + nx] > 1 || cost[lo + ny * w + cx] > 1)) continue; // pas de coupe de coin
                int nd = d + cc * (diag ? 14 : 10);
                if (nd < dist[ni]) { dist[ni] = nd; pq.Enqueue(ni, nd); }
            }
            // arêtes verticales (escaliers)
            if (l == B) { if (link[rem] != 0) Vertical(rem, d, cost, dist, pq); continue; }
            if (l + 1 < levels && l + 1 != B && stairs[c] != 0) Vertical(c + plane, d, cost, dist, pq);
            if (l > 0 && stairs[c - plane] != 0) Vertical(c - plane, d, cost, dist, pq);
            if (l == 0 && B > 0 && link[rem] != 0) Vertical(B * plane + rem, d, cost, dist, pq);
        }
        for (int c = 0; c < n; c++)
        {
            if (dist[c] == Unreachable || dist[c] == 0) continue;
            int l = c / plane, rem = c - l * plane, cx = rem % w, cy = rem / w, lo = l * plane;
            int best = dist[c]; byte bd = NoDir;
            for (int k = 0; k < 8; k++)
            {
                int nx = cx + DX[k], ny = cy + DY[k];
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                if ((k & 1) == 1 && (cost[lo + cy * w + nx] > 1 || cost[lo + ny * w + cx] > 1)) continue;
                int v = dist[lo + ny * w + nx];
                if (v < best) { best = v; bd = (byte)k; }
            }
            if (l == B) { if (link[rem] != 0 && dist[rem] < best) { best = dist[rem]; bd = Up; } dir[c] = bd; continue; }
            if (l + 1 < levels && l + 1 != B && stairs[c] != 0 && dist[c + plane] < best) { best = dist[c + plane]; bd = Up; }
            if (l > 0 && stairs[c - plane] != 0 && dist[c - plane] < best) { best = dist[c - plane]; bd = Down; }
            if (l == 0 && B > 0 && link[rem] != 0 && dist[B * plane + rem] < best) { best = dist[B * plane + rem]; bd = Down; }
            dir[c] = bd;
        }
        return (dist, dir, sw.Elapsed.TotalMilliseconds);
    }

    private static void Vertical(int ni, int d, byte[] cost, int[] dist, PriorityQueue<int, int> pq)
    {
        byte cc = cost[ni];
        if (cc == 255) return;
        int nd = d + StairCost + cc * 10;
        if (nd < dist[ni]) { dist[ni] = nd; pq.Enqueue(ni, nd); }
    }
}
