namespace Netor.Model3D.DreamStudio.Model;

internal readonly record struct BodySpec(string Key, BodyGroup Group, double Min, double Max, double Step)
{
    public double Default => 1d;
}
