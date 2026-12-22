// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// The close views' ceiling for "ground" (0.13.8; players 2026-12-05 to 12-20: "the camera zooms up to the gate when you pass under it", in the
// over-the-shoulder view and in first person). 0.11.5 and 0.13.5 left overhead gates and decks out of the mod's own eye clearance only. Meitou
// runs its clearance after ours (GameLoop.KeepEyeAboveGround): CameraRig.EyeGroundAt takes map features up to 10 m over the eye
// (KenshiCamera.FeatureRayLift) and the highest building floor with no limit, so it lifted the eye onto the gate again. Both read the rig's two
// public hooks, CameraRig.Features and CameraRig.Floors. Those are wrapped here: while a close view is drawn, a surface higher than the cap over
// the character's feet is no ground, for our clearance and for Meitou's. A house dug into a hillside (Squin's trader: floor 418, hill 541) did the
// same with the terrain: Meitou answers with the sunken floor (CameraRig.BasementFloors) only inside the walls, and the over-the-shoulder eye
// stands just past them. So that hook is wrapped too: while the walker is on a floor under the terrain, terrain over the cap is no ground. In the Normal view the hooks answer exactly as the game set them.
using System.Numerics;
using Meitou.Game.Host.Cameras;

namespace PZA.WASDControl.Meitou;

public static class CameraCap
{
    /// <summary>First person: how far above the feet a surface may be and still lift the eye (1 m; the eye is at about 1.6 m, so a lintel, a
    /// roof or a deck over the walker never counts; a step or a kerb under the eye does).</summary>
    public const float FirstLift = 10;
    /// <summary>A cap not renewed for this long (ms) is off: the Normal view, a conversation, Photo Mode, WASD off.</summary>
    public const long HoldMs = 200;

    static float s_cap = float.PositiveInfinity;
    static long s_at;
    static Func<float, float, float, float?>? s_features;
    static Func<float, float, float?>? s_floors, s_basement, s_ownBasement;
    static float s_sunkenFeet = float.NaN;

    /// <summary>The highest surface that counts as ground in a view (pure: the check).</summary>
    public static float Top(View view, float feetY, float shoulderHeight) =>
        view == View.First ? feetY + FirstLift : feetY + shoulderHeight + Views.FeatureLift;

    /// <summary>Headless test runs only (TestHook "cap off"): no cap, for the 0.13.6 picture in the same run.</summary>
    public static bool TestOff;

    /// <summary>The floor the eye keeps to at a point: Meitou's own sunken floor, else the walker's own height where they stand on a sunken floor
    /// and the terrain there is over the cap, else none (pure: the check). <paramref name="sunkenFeet"/> is NaN when they are not in one.</summary>
    public static float? Sunken(float? own, float terrain, float sunkenFeet, float cap) =>
        own ?? (!float.IsNaN(sunkenFeet) && terrain > cap ? sunkenFeet : null);

    static float Now() => !TestOff && Environment.TickCount64 - s_at < HoldMs ? s_cap : float.PositiveInfinity;

    /// <summary>Each frame of a close view, before the eye is placed: the cap set, the rig's hooks wrapped (again when the game set new ones).</summary>
    public static float Frame(CameraRig rig, View view, Vector3 feet, float shoulderHeight)
    {
        float feetY = feet.Y, feetX = feet.X, feetZ = feet.Z;
        s_cap = Top(view, feetY, shoulderHeight);
        s_at = Environment.TickCount64;
        if (rig.Features is { } features && !ReferenceEquals(features, s_features))
        {
            s_features = (x, z, top) => features(x, z, MathF.Min(top, Now()));
            rig.Features = s_features;
            Counters.Add("view.cap_features");
        }
        if (rig.Floors is { } floors && !ReferenceEquals(floors, s_floors))
        {
            s_floors = (x, z) =>
            {
                var floor = floors(x, z);
                if (!(floor > Now())) return floor;
                Counters.Add("view.overhead_floor_ignored");
                return null;
            };
            rig.Floors = s_floors;
            Counters.Add("view.cap_floors");
        }
        if (rig.BasementFloors is { } basement && !ReferenceEquals(basement, s_basement) && Access.Terrain(rig) is { } terrain)
        {
            s_ownBasement = basement;
            s_basement = (x, z) =>
            {
                var own = basement(x, z);
                float cap = Now();
                if (own is not null || float.IsNaN(s_sunkenFeet) || float.IsPositiveInfinity(cap)) return own;
                var floor = Sunken(own, terrain(x, z), s_sunkenFeet, cap);
                if (floor is not null) Counters.Add("view.overhead_terrain_ignored");
                return floor;
            };
            rig.BasementFloors = s_basement;
            Counters.Add("view.cap_basement");
        }
        s_sunkenFeet = s_ownBasement?.Invoke(feetX, feetZ) is not null ? feetY : float.NaN;
        return s_cap;
    }

    /// <summary>The cap off at once (the check).</summary>
    public static void Off() => s_at = long.MinValue / 2;
}
