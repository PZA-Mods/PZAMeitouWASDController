// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Climbing, first part (2026-12-27): the pull-up over a wall of about 1.1 to 2.5 m. Pure rules, no Meitou types: the offline check and the
// fuzzer drive them.
// The idea and how a pull-up should look (hands fixed on the edge, chest over it, one knee up first, then push and stand) come from Xecular's
// climbing, with their OK; the code and the poses here are our own.
// - Find: level rays from the feet along the facing against the buildings' and rocks' triangles find the face (near upright, looked at), the
//   lowest height where it ends is the top; a ray down finds the edge exactly. There must be room for the body up the face and over the edge,
//   and a place to stand: on top (walkable), else past a thin wall on the far side.
// - The way (At): reach -> pull -> over -> stand (-> drop on the far side), the feet's place by time. A straight function of the plan and the
//   time, so every machine gets the same.
using System.Numerics;

namespace PZA.WASDControl.Meitou;

/// <summary>A pull-up. <see cref="Edge"/>: the point of the top edge in front of the climber; <see cref="Dir"/>: into the wall (X / Z, length
/// 1); <see cref="Top"/>: how far past the edge the climber stands up; <see cref="Land"/>: where the feet end (on top, or past a thin wall).</summary>
public readonly record struct ClimbPlan(Vector3 From, Vector3 Edge, Vector2 Dir, float Top, Vector3 Land, bool Over)
{
    /// <summary>The top's height above the feet.</summary>
    public float Height => Edge.Y - From.Y;
}

public enum ClimbPhase { Reach, Pull, Mantle, Stand, Drop, Done }

public static class ClimbRules
{
    /// <summary>The wall's height above the feet (world units, 10 = 1 m): under 1.1 m the jump's planned leap has it, over 2.5 m the hands do not reach.</summary>
    public const float MinTop = 11f, MaxTop = 25f;
    /// <summary>How far ahead of the feet a face is taken (1.5 m), and the feet's distance from the face while hanging.</summary>
    public const float Reach = 15f, FaceGap = 4.5f;
    /// <summary>The facing's share straight into the face (cos 50 degrees), and the most the face may lean (its normal's height).</summary>
    public const float MinFacing = 0.643f, MaxLean = 0.35f;
    /// <summary>The body: its height, half its width (for the way's rays) and the hang (the feet this far under the edge).</summary>
    public const float Body = 18f, HalfWidth = 2f, Hang = 19.5f, PullTo = 11f;
    /// <summary>The first place to stand past the edge, the deepest wall climbed over instead of onto, and the most it may drop on the far side
    /// (3 m, the ledges' safe drop).</summary>
    public const float StandIn = 4f, StandInMost = 10f, ThickMost = 25f, DropMost = 30f;
    public const float ReachSeconds = 0.40f, PullSeconds = 0.65f, MantleSeconds = 0.75f, StandSeconds = 0.45f, Gravity = 98.1f;

    public static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>The box whose triangles <see cref="Find"/> needs.</summary>
    public static (Vector3 Min, Vector3 Max) Box(Vector3 feet)
    {
        const float r = Reach + ThickMost + StandInMost + 5;
        return (feet - new Vector3(r, DropMost + 5, r), feet + new Vector3(r, MaxTop + Body + 5, r));
    }

    /// <summary>
    /// The pull-up in front of <paramref name="feet"/>, or null and why: "bad" (a broken reading), "no_wall", "low", "too_high", "slanted"
    /// (not upright), "facing" (not looked at), "no_edge", "no_room" (something over the edge or the climber), "no_stand" (nowhere to stand).
    /// <paramref name="ground"/>: the walkable height at (x, z) near y; <paramref name="stand"/>: real floor there.
    /// </summary>
    public static ClimbPlan? Find(Vector3 feet, Vector2 facing, IReadOnlyList<Vector3> triangles, Func<float, float, float, float> ground,
        Func<float, float, float, bool> stand, out string why)
    {
        why = "bad";
        float len = facing.Length();
        if (!Finite(feet) || !float.IsFinite(len) || len < 1e-4f) return null;
        var f = facing / len;

        // the face: the nearest hit at shin to chest height
        float face = float.PositiveInfinity;
        Vector3 normal = default;
        for (float h = 5; h <= MinTop - 1; h += 2.5f)
            if (Ray(feet + new Vector3(0, h, 0), new Vector3(f.X, 0, f.Y), Reach, triangles, out var n) is { } d && d < face) (face, normal) = (d, n);
        if (float.IsPositiveInfinity(face)) { why = "no_wall"; return null; }
        if (MathF.Abs(normal.Y) > MaxLean) { why = "slanted"; return null; }
        var into = -new Vector2(normal.X, normal.Z);
        into /= into.Length();
        if (Vector2.Dot(into, f) < 0) into = -into;   // any winding
        float straight = Vector2.Dot(into, f);
        if (straight < MinFacing) { why = "facing"; return null; }

        // along the wall's own normal from here on
        var dir = new Vector3(into.X, 0, into.Y);
        float gap = face * straight;
        float topH = float.NaN;
        for (float h = MinTop - 1; h <= MaxTop + 1; h += 1)
        {
            if (Ray(feet + new Vector3(0, h, 0), dir, gap + 3, triangles, out _) is not null) continue;
            topH = h;
            break;
        }
        if (float.IsNaN(topH)) { why = "too_high"; return null; }
        if (topH <= MinTop - 1) { why = "low"; return null; }

        // the edge: the highest level point just past the face, by rays down
        float edgeY = float.NaN;
        foreach (float past in new[] { 0.3f, 0.8f, 1.5f, 3f })
        {
            var a = feet + dir * (gap + past) + new Vector3(0, topH + 0.5f, 0);
            if (Ray(a, -Vector3.UnitY, 3f, triangles, out var n) is { } d && MathF.Abs(n.Y) > 0.7f && !(a.Y - d <= edgeY)) edgeY = a.Y - d;
        }
        if (!float.IsFinite(edgeY)) { why = "no_edge"; return null; }
        float height = edgeY - feet.Y;
        if (height < MinTop) { why = "low"; return null; }
        if (height > MaxTop) { why = "too_high"; return null; }
        var edge = feet + dir * gap;
        edge.Y = edgeY;

        // room: up the face where the body hangs, and in over the edge
        var side = new Vector3(-dir.Z, 0, dir.X) * HalfWidth;
        var hang = edge - dir * MathF.Min(FaceGap, gap);
        foreach (var s in new[] { Vector3.Zero, side, -side })
        {
            var low = (hang + s) with { Y = feet.Y + 5 };
            if (Ray(low, Vector3.UnitY, edgeY + 8 - low.Y, triangles, out _) is not null) { why = "no_room"; return null; }
        }

        float Clear(float to, float from, float up)   // how far in the body's way is free at a height, up to `to`
        {
            float free = to;
            foreach (var s in new[] { Vector3.Zero, side, -side })
                if (Ray((hang + s) with { Y = edgeY + up }, dir, to - from, triangles, out _) is { } d) free = MathF.Min(free, d + from);
            return free;
        }
        float back = -MathF.Min(FaceGap, gap);   // the rays start where the body hangs
        float kneel = MathF.Min(Clear(StandInMost + 2, back, 2.5f), Clear(StandInMost + 2, back, 8f));
        if (kneel < StandIn) { why = "no_room"; return null; }
        float tall = MathF.Min(kneel, Clear(StandInMost + 2, back, Body - 1));

        for (float d = StandIn; d <= StandInMost && d + 1 <= tall; d += 1)
        {
            var p = edge + dir * d;
            float y = ground(p.X, p.Z, edgeY + 2);
            if (!float.IsFinite(y) || MathF.Abs(y - edgeY) > 3 || !stand(p.X, p.Z, y)) continue;
            why = "";
            return new ClimbPlan(feet, edge, into, d, p with { Y = y }, false);
        }

        // over a thin wall: where its top ends, and floor below on the far side
        float thick = float.NaN;
        for (float d = 1; d <= ThickMost; d += 1)
        {
            if (Ray(edge + dir * d + new Vector3(0, 1.5f, 0), -Vector3.UnitY, 4f, triangles, out _) is not null) continue;
            thick = d;
            break;
        }
        if (!float.IsFinite(thick)) { why = "no_stand"; return null; }
        float across = thick + 6;
        if (MathF.Min(Clear(across + 2, back, 2.5f), MathF.Min(Clear(across + 2, back, 8f), Clear(across + 2, back, Body - 1))) < across + 1) { why = "no_room"; return null; }
        for (float d = thick + 3.5f; d <= across; d += 1)
        {
            var p = edge + dir * d;
            float y = ground(p.X, p.Z, edgeY);
            if (!float.IsFinite(y) || y > edgeY || edgeY - y > DropMost || !stand(p.X, p.Z, y)) continue;
            // nothing between the top and the floor there
            if (Ray(p with { Y = edgeY + 1 }, -Vector3.UnitY, MathF.Max(0, edgeY - y - 2), triangles, out _) is not null) continue;
            why = "";
            return new ClimbPlan(feet, edge, into, MathF.Max(1, thick - 0.5f), p with { Y = y }, true);
        }
        why = "no_stand";
        return null;
    }

    /// <summary>The nearest hit along a ray (either side of a triangle): its distance and the triangle's unit normal, or null.</summary>
    public static float? Ray(Vector3 from, Vector3 dir, float length, IReadOnlyList<Vector3> triangles, out Vector3 normal)
    {
        normal = default;
        float best = float.PositiveInfinity;
        if (!(length > 0)) return null;
        for (int i = 0; i + 2 < triangles.Count; i += 3)
        {
            var p0 = triangles[i];
            var e1 = triangles[i + 1] - p0;
            var e2 = triangles[i + 2] - p0;
            var pv = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, pv);
            if (!float.IsFinite(det) || MathF.Abs(det) < 1e-9f) continue;
            float inv = 1f / det;
            var tv = from - p0;
            float u = Vector3.Dot(tv, pv) * inv;
            if (!(u >= -1e-5f && u <= 1 + 1e-5f)) continue;
            var qv = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(dir, qv) * inv;
            if (!(v >= -1e-5f && u + v <= 1 + 1e-5f)) continue;
            float t = Vector3.Dot(e2, qv) * inv;
            if (!(t >= 0 && t <= length && t < best)) continue;
            var n = Vector3.Cross(e1, e2);
            float nl = n.Length();
            if (!float.IsFinite(nl) || nl < 1e-9f) continue;
            (best, normal) = (t, n / nl);
        }
        return float.IsPositiveInfinity(best) ? null : best;
    }

    #region The way

    public static float DropSeconds(in ClimbPlan p) => p.Over ? MathF.Sqrt(2 * MathF.Max(0, p.Edge.Y - p.Land.Y) / Gravity) : 0;
    public static float Seconds(in ClimbPlan p) => ReachSeconds + PullSeconds + MantleSeconds + StandSeconds + DropSeconds(p);

    /// <summary>The phase at a time and how far through it (0 to 1).</summary>
    public static (ClimbPhase Phase, float Share) PhaseAt(in ClimbPlan p, float t)
    {
        if (!(t > 0)) return (ClimbPhase.Reach, 0);
        if (t < ReachSeconds) return (ClimbPhase.Reach, t / ReachSeconds);
        t -= ReachSeconds;
        if (t < PullSeconds) return (ClimbPhase.Pull, t / PullSeconds);
        t -= PullSeconds;
        if (t < MantleSeconds) return (ClimbPhase.Mantle, t / MantleSeconds);
        t -= MantleSeconds;
        if (t < StandSeconds) return (ClimbPhase.Stand, t / StandSeconds);
        t -= StandSeconds;
        float drop = DropSeconds(p);
        return t < drop ? (ClimbPhase.Drop, t / drop) : (ClimbPhase.Done, 1);
    }

    public static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    static float Mix(float a, float b, float s) => a + (b - a) * s;

    /// <summary>Where the feet hang, over the edge's height (never under the ground the climber came from).</summary>
    public static float HangY(in ClimbPlan p) => MathF.Max(p.From.Y, p.Edge.Y - Hang);

    /// <summary>The feet's place at a time.</summary>
    public static Vector3 At(in ClimbPlan p, float t)
    {
        var (phase, u) = PhaseAt(p, t);
        var dir = new Vector3(p.Dir.X, 0, p.Dir.Y);
        float hang = HangY(p), pull = MathF.Max(hang, p.Edge.Y - PullTo), top = p.Edge.Y;
        var edge = p.Edge;
        Vector3 Past(float along, float y) => (edge + dir * along) with { Y = y };
        switch (phase)
        {
            case ClimbPhase.Reach:
            {
                var to = Past(-FaceGap, hang);
                var at = Vector3.Lerp(p.From, to, Smooth(u));
                at.Y = Mix(p.From.Y, hang, Smooth((u - 0.35f) / 0.65f));   // the dip first, then the hop
                return at;
            }
            case ClimbPhase.Pull: return Past(Mix(-FaceGap, -3.2f, Smooth(u)), Mix(hang, pull, Smooth(u)));
            case ClimbPhase.Mantle: return Past(Mix(-3.2f, 1f, Smooth((u - 0.33f) / 0.67f)), Mix(pull, top, Smooth(u / 0.8f)));
            case ClimbPhase.Stand: return Past(Mix(1f, p.Top, Smooth(u)), p.Over ? top : Mix(top, p.Land.Y, Smooth(u)));
            case ClimbPhase.Drop:
                var off = Vector3.Lerp(Past(p.Top, top), p.Land, u);
                off.Y = MathF.Max(p.Land.Y, top - (top - p.Land.Y) * u * u);
                return off;
            default: return p.Land;
        }
    }

    /// <summary>A hit before the body is over the edge lets go; later the climb is finished.</summary>
    public static bool HitLetsGo(in ClimbPlan p, float t) => PhaseAt(p, t) is (ClimbPhase.Reach or ClimbPhase.Pull, _) or (ClimbPhase.Mantle, < 0.4f);

    /// <summary>The way down after letting go: from <paramref name="at"/> back to where the climb began.</summary>
    public static Vector3 Fall(Vector3 at, Vector3 back, float t, out bool landed)
    {
        float h = MathF.Max(0, at.Y - back.Y), whole = MathF.Max(0.15f, MathF.Sqrt(2 * h / Gravity));
        landed = !(t < whole);
        if (landed) return back;
        var p = Vector3.Lerp(at, back, t / whole);
        p.Y = at.Y - h * (t / whole) * (t / whole);
        return p;
    }

    #endregion
}
