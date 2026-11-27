namespace Netor.Sayinput.Domain.Models;

public sealed record RuntimeReport(bool IsReady, IReadOnlyList<MissingAsset> Missing)
{
    public static readonly RuntimeReport Ready = new(true, Array.Empty<MissingAsset>());
}
