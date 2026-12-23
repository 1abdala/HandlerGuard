namespace HandlerGuard.Core.Simulation;

/// <summary>Position (mm) and tilt (radians about the X axis) of a device.</summary>
public readonly record struct DevicePose(double X, double Y, double Z, double Tilt = 0);

/// <summary>
/// Kinematics of the mechanisms that are not gantry axes: the test contactor, the sort gate, the output bins and a dropped device.
/// Pure functions of time/progress, in machine millimetres. The hardware drawn by the 3D scene (frontend/src/scenes/layout.ts)
/// is built around the same dimensions.
/// </summary>
public static class HandlerMechanics
{
    /// <summary>The arm is fully raised this long after a device was placed; nothing else at the station moves before that.</summary>
    public const double ArmClearSeconds = 0.4;

    /// <summary>The arm needs this long to rise from the sort gate.</summary>
    public const double GateClearSeconds = 0.3;

    /// <summary>Half the thickness of a device plus a hair, so a resting device touches the surface without sinking into it.</summary>
    public const double DeviceRest = 1.6;

    // ----- sort gate -----

    public const double GateTiltRad = 0.42;
    public const double GatePivotZ = 16.4;

    /// <summary>Distance from the pivot axis to the upper surface of the flap.</summary>
    public const double GateSurfaceOffset = 5;

    /// <summary>Distance from the middle of the flap to its lower edge.</summary>
    public const double GateHalfLength = 32;

    // The three phases of the sort step, as fractions of its duration: tilt, slide down the flap, drop into the bin.
    private const double TiltEnd = 1.0 / 3;
    private const double SlideEnd = 2.0 / 3;

    // ----- bins -----

    public const double BinFloorZ = -8;

    /// <summary>Wider than a device with its leads (20 mm), so neighbours never touch.</summary>
    public const double BinPitch = 22;
    public const double BinLayerHeight = 4.2;
    public const int BinCellsPerLayer = 9;
    public const int BinCapacity = 2 * BinCellsPerLayer;

    // ----- dropped devices -----

    public const double DeckZ = -55;
    public const double FallSeconds = 0.3;

    /// <summary>
    /// Contactor position during the test step: <c>Slide</c> 0 = parked behind the socket, 1 = above it; <c>Press</c> 0 = plunger up,
    /// 1 = pressing the device into the socket. It leaves its park position only after the arm is clear and is back before the step ends.
    /// </summary>
    public static (double Slide, double Press) Contactor(double elapsed, double duration)
    {
        var p = Math.Clamp(elapsed / duration, 0, 1);
        var clear = Math.Min(ArmClearSeconds / duration, 0.2);
        var slide = p < 0.5 ? Ramp(p, clear, 0.35) : 1 - Ramp(p, 0.85, 1);
        var press = p < 0.5 ? Ramp(p, 0.35, 0.45) : 1 - Ramp(p, 0.8, 0.85);
        return (slide, press);
    }

    /// <summary>True once the flap has tilted: from here on the device moves by gravity and cannot stop half-way.</summary>
    public static bool IsSliding(double progress) => progress >= TiltEnd - 1e-9 && progress < 1;

    /// <summary>Flap angle (positive tilts towards the pass bin).</summary>
    public static double GateAngle(double progress, bool pass) => (pass ? 1 : -1) * GateTiltRad * Ramp(progress, 0, TiltEnd);

    /// <summary>A device on its way from the arm to its place in the bin: it rests on the flap, slides to the edge and drops in.</summary>
    public static DevicePose Sorting(double progress, bool pass, double gateX, DevicePose target)
    {
        var dir = pass ? 1 : -1;
        var angle = GateTiltRad * Ramp(progress, 0, TiltEnd);
        var u = Ramp(progress, TiltEnd, SlideEnd);
        var along = GateHalfLength * u * u;
        var normal = GateSurfaceOffset + DeviceRest;
        var y = dir * ((along * Math.Cos(angle)) + (normal * Math.Sin(angle)));
        var z = GatePivotZ + (normal * Math.Cos(angle)) - (along * Math.Sin(angle));
        var f = Ramp(progress, SlideEnd, 1);
        if (f <= 0)
        {
            return new DevicePose(gateX, y, z, dir * angle);
        }

        var across = 1 - ((1 - f) * (1 - f));
        return new DevicePose(
            gateX + ((target.X - gateX) * across),
            y + ((target.Y - y) * across),
            z + ((target.Z - z) * f * f),
            dir * angle * (1 - f));
    }

    /// <summary>Place of the n-th device in a bin: the row farthest from the gate fills first, so no device passes through another.</summary>
    public static DevicePose BinCell(int index, bool pass, double gateX, double binOffsetY)
    {
        var dir = pass ? 1 : -1;
        var i = Math.Max(0, index) % BinCapacity;
        var cell = i % BinCellsPerLayer;
        var column = (cell % 3) switch { 0 => -1, 1 => 1, _ => 0 };
        var row = 1 - (cell / 3);
        return new DevicePose(
            gateX + (column * BinPitch),
            dir * (binOffsetY + (row * BinPitch)),
            BinFloorZ + DeviceRest + (i / BinCellsPerLayer * BinLayerHeight));
    }

    /// <summary>A dropped device keeps some of the arm's speed and falls onto the free deck between two stations.</summary>
    public static DevicePose Falling(double secondsSinceDrop, DevicePose from, double landX, double landY)
    {
        var u = Math.Clamp(secondsSinceDrop / FallSeconds, 0, 1);
        return new DevicePose(
            from.X + ((landX - from.X) * u),
            from.Y + ((landY - from.Y) * u),
            from.Z + ((DeckZ + DeviceRest - from.Z) * u * u));
    }

    private static double Ramp(double v, double from, double to) => Math.Clamp((v - from) / (to - from), 0, 1);
}
