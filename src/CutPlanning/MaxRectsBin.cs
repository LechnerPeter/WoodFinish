using System;
using System.Collections.Generic;

namespace WoodFinish.CutPlanning;

/// <summary>
/// MaxRects free-rectangle packer for one board. Works in "inflated" space: the caller adds the kerf to the
/// bin size and to every piece, so that pieces end up at least one kerf apart yet may touch the usable edge.
/// </summary>
internal sealed class MaxRectsBin
{
    private const float Eps = 0.001f;

    private struct FreeRect
    {
        public float X, Y, W, H;
        public FreeRect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
    }

    private readonly List<FreeRect> _free = new();
    private readonly float _kerf;

    public MaxRectsBin(float inflatedWidth, float inflatedHeight, float kerf)
    {
        _kerf = kerf;
        if (inflatedWidth > Eps && inflatedHeight > Eps)
            _free.Add(new FreeRect(0, 0, inflatedWidth, inflatedHeight));
    }

    /// <summary>
    /// Finds the best spot (best short side fit, then best long side fit, then top-left) for an inflated
    /// piece of w × h, optionally turned. Scores are lower-is-better.
    /// </summary>
    public bool TryFind(float w, float h, bool canRotate, out float x, out float y, out bool rotated,
        out float shortScore, out float longScore)
    {
        x = y = shortScore = longScore = 0;
        rotated = false;
        bool found = false;

        foreach (FreeRect f in _free)
        {
            for (int o = 0; o < (canRotate && Math.Abs(w - h) > Eps ? 2 : 1); o++)
            {
                float pw = o == 0 ? w : h;
                float ph = o == 0 ? h : w;
                if (pw > f.W + Eps || ph > f.H + Eps) continue;

                float lw = Math.Abs(f.W - pw), lh = Math.Abs(f.H - ph);
                float s = Math.Min(lw, lh), l = Math.Max(lw, lh);

                bool better = !found
                    || s < shortScore - Eps
                    || (Math.Abs(s - shortScore) <= Eps && l < longScore - Eps)
                    || (Math.Abs(s - shortScore) <= Eps && Math.Abs(l - longScore) <= Eps
                        && (f.Y < y - Eps || (Math.Abs(f.Y - y) <= Eps && f.X < x - Eps)));
                if (!better) continue;

                found = true;
                x = f.X;
                y = f.Y;
                rotated = o == 1;
                shortScore = s;
                longScore = l;
            }
        }
        return found;
    }

    /// <summary>Marks an inflated rectangle as used and splits the free space around it.</summary>
    public void Place(float ux, float uy, float uw, float uh)
    {
        var next = new List<FreeRect>(_free.Count + 4);
        foreach (FreeRect f in _free)
        {
            bool apart = ux >= f.X + f.W - Eps || ux + uw <= f.X + Eps
                || uy >= f.Y + f.H - Eps || uy + uh <= f.Y + Eps;
            if (apart)
            {
                next.Add(f);
                continue;
            }
            if (ux > f.X + Eps) Add(next, f.X, f.Y, ux - f.X, f.H);
            if (ux + uw < f.X + f.W - Eps) Add(next, ux + uw, f.Y, f.X + f.W - (ux + uw), f.H);
            if (uy > f.Y + Eps) Add(next, f.X, f.Y, f.W, uy - f.Y);
            if (uy + uh < f.Y + f.H - Eps) Add(next, f.X, uy + uh, f.W, f.Y + f.H - (uy + uh));
        }

        // Drop rectangles that lie inside another one (the later of two identical ones goes).
        _free.Clear();
        for (int i = 0; i < next.Count; i++)
        {
            bool contained = false;
            for (int j = 0; j < next.Count && !contained; j++)
            {
                if (i == j) continue;
                if (Contains(next[j], next[i]) && (!Contains(next[i], next[j]) || j < i)) contained = true;
            }
            if (!contained) _free.Add(next[i]);
        }
    }

    /// <summary>Area in mm² of the largest piece-sized free rectangle left (kerf taken off again).</summary>
    public float LargestFreeArea()
    {
        float best = 0;
        foreach (FreeRect f in _free)
        {
            float w = f.W - _kerf, h = f.H - _kerf;
            if (w > 0 && h > 0) best = Math.Max(best, w * h);
        }
        return best;
    }

    private static void Add(List<FreeRect> list, float x, float y, float w, float h)
    {
        if (w > Eps && h > Eps) list.Add(new FreeRect(x, y, w, h));
    }

    private static bool Contains(FreeRect outer, FreeRect inner) =>
        inner.X >= outer.X - Eps && inner.Y >= outer.Y - Eps
        && inner.X + inner.W <= outer.X + outer.W + Eps && inner.Y + inner.H <= outer.Y + outer.H + Eps;
}
