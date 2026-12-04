namespace SpektraLab.Core.Model;

public sealed record CustomLensCorrection
{
    public bool Active { get; init; }
    public double DistortionK1 { get; init; }
    public double VignettingK1 { get; init; }
    public double TcaR { get; init; }
    public double TcaB { get; init; }
}

public sealed record DecodeSettings
{
    public RawHeadroom Headroom { get; init; } = RawHeadroom.Compatible16;
    public bool TemperatureAsShot { get; init; } = true;
    public bool TintAsShot { get; init; } = true;
    public double Temperature { get; init; } = 5500.0;
    public double Tint { get; init; }
    public bool LensCorrection { get; init; } = true;
    public string? LensProfileId { get; init; }
    public CustomLensCorrection CustomLens { get; init; } = new();

    public bool ValueEquals(DecodeSettings? other)
    {
        if (other is null) return false;
        return Headroom == other.Headroom &&
               TemperatureAsShot == other.TemperatureAsShot &&
               TintAsShot == other.TintAsShot &&
               Math.Abs(Temperature - other.Temperature) < 1e-4 &&
               Math.Abs(Tint - other.Tint) < 1e-4 &&
               LensCorrection == other.LensCorrection &&
               string.Equals(LensProfileId, other.LensProfileId, StringComparison.Ordinal) &&
               CustomLens == other.CustomLens;
    }
}
