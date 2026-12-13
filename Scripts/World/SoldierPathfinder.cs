using System;
using System.Collections.Generic;
using Godot;

namespace Ketchup.World;

/// <summary>
/// A* multi-niveaux (grille 3D) pour les soldats : 8 voisins sans coupe de coin + liaisons verticales aux escaliers.
/// Remplace AStarGrid2D, limité à un seul plan. Tableaux réutilisés (tampons « stamp ») : aucune allocation par requête.
/// Si la cible est inaccessible, renvoie le chemin vers le nœud atteint le plus proche.
/// </summary>
public sealed class SoldierPathfinder
{
    private readonly CityGrid _g;
    private readonly int[] _gScore, _came, _stamp;
    private readonly bool[] _closed;
    private int _cur;
    private const int StairCost = 25;

    public SoldierPathfinder(CityGrid g)
    {
        _g = g;
        int n = g.Plane * g.L;
        _gScore = new int[n];
        _came = new int[n];
        _stamp = new int[n];
        _closed = new bool[n];
    }

    private static readonly int[] DX = { 0, 1, 0, -1, 1, 1, -1, -1 };
    private static readonly int[] DY = { -1, 0, 1, 0, -1, 1, 1, -1 };

    private int H(int x, int y, int l, Vector3I t)
    {
        int dx = Math.Abs(x - t.X), dy = Math.Abs(y - t.Y);
        return 10 * (dx + dy) - 6 * Math.Min(dx, dy) + Math.Abs(l - t.Z) * StairCost;
    }

    /// <summary>Chemin de <paramref name="from"/> à <paramref name="to"/> ; (x, y, niveau). Les portes fermées sont franchissables.</summary>
    public bool FindPath(Vector3I from, Vector3I to, List<Vector3I> path, int maxExpanded = 40000)
    {
        path.Clear();
        var g = _g;
        if (!g.In(from.X, from.Y, from.Z) || !g.In(to.X, to.Y, to.Z)) return false;
        _cur++;
        if (_cur == int.MaxValue) { Array.Clear(_stamp); _cur = 1; }
        int start = g.Idx(from.X, from.Y, from.Z), goal = g.Idx(to.X, to.Y, to.Z);
        var open = new PriorityQueue<int, int>();
        Touch(start); _gScore[start] = 0; _came[start] = -1;
        open.Enqueue(start, H(from.X, from.Y, from.Z, to));
        int best = start, bestH = H(from.X, from.Y, from.Z, to);
        int expanded = 0;
        while (open.TryDequeue(out int c, out _))
        {
            if (_closed[c]) continue;
            _closed[c] = true;
            if (c == goal) { best = c; break; }
            if (++expanded > maxExpanded) break;
            int l = c / g.Plane, rem = c % g.Plane, x = rem % g.W, y = rem / g.W;
            int h = H(x, y, l, to);
            if (h < bestH) { bestH = h; best = c; }
            for (int k = 0; k < 8; k++)
            {
                int nx = x + DX[k], ny = y + DY[k];
                if (g.SoldierNavSolid(nx, ny, l)) continue;
                bool diag = k >= 4;
                if (diag && (g.SoldierNavSolid(nx, y, l) || g.SoldierNavSolid(x, ny, l))) continue;
                Relax(c, g.Idx(nx, ny, l), _gScore[c] + (diag ? 14 : 10), nx, ny, l, to, open);
            }
            int la = GameConst.Above(l), lb = GameConst.Below(l); // le sous-sol est rangé en fin de grille mais se trouve sous le niveau 0
            if (la >= 0 && g.HasStairUp(x, y, l) && !g.SoldierNavSolid(x, y, la)) Relax(c, g.Idx(x, y, la), _gScore[c] + StairCost, x, y, la, to, open);
            if (lb >= 0 && g.HasStairDown(x, y, l) && !g.SoldierNavSolid(x, y, lb)) Relax(c, g.Idx(x, y, lb), _gScore[c] + StairCost, x, y, lb, to, open);
        }
        for (int c = best; c != -1; c = _came[c])
        {
            int l = c / g.Plane, rem = c % g.Plane;
            path.Add(new Vector3I(rem % g.W, rem / g.W, l));
        }
        path.Reverse();
        return best == goal;
    }

    private void Touch(int i)
    {
        if (_stamp[i] == _cur) return;
        _stamp[i] = _cur;
        _gScore[i] = int.MaxValue;
        _closed[i] = false;
    }

    private void Relax(int from, int n, int ng, int x, int y, int l, Vector3I to, PriorityQueue<int, int> open)
    {
        Touch(n);
        if (_closed[n] || ng >= _gScore[n]) return;
        _gScore[n] = ng;
        _came[n] = from;
        open.Enqueue(n, ng + H(x, y, l, to));
    }
}
