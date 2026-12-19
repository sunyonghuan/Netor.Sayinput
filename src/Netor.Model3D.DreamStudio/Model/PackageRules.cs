namespace Netor.Model3D.DreamStudio.Model;

internal static class PackageRules
{
    public static readonly string[] Dimensions = [.. BodyCatalog.All.Select(spec => spec.Key)];
    public static readonly string[] Channels = ["wave", "smile", "blink", "brow", "jaw", "spread", "round",
        "press", "bow", "listen", "hop"];

    public static (double Min, double Max) Range(string key)
    {
        // 旧工作台用总腿长查询两段的公共范围；包校验不接受这个联动键。
        if (!BodyCatalog.TryGet(key == "legLength" ? "thighLength" : key, out var spec))
            throw new InvalidDataException($"body.{key}");
        return (spec.Min, spec.Max);
    }

    public static void Require(bool valid, string field)
    {
        if (!valid) throw new InvalidDataException(field);
    }

    private static void Entries<T>(T[] entries, string path, Func<T, string> id, int limit) where T : class
    {
        Require(entries.Length <= limit, path);
        var ids = new HashSet<string>();
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i] ?? throw new InvalidDataException($"{path}[{i}]");
            string key = id(entry);
            Require(!string.IsNullOrWhiteSpace(key) && key.Length <= 80 && !key.Any(char.IsControl) && ids.Add(key),
                $"{path}[{i}].id: {key}");
        }
    }

    private static bool ValidName(string? name) => name == null ||
        name.Length <= 80 && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    public static void Validate(StudioPackage pack)
    {
        Require(pack.SchemaVersion == 1, $"schemaVersion: {pack.SchemaVersion}");
        Require(pack.Rig == "q-v1", $"rig: {pack.Rig}");
        Entries(pack.Characters, "characters", c => c.Id, 64);
        Entries(pack.Parts, "parts", p => p.Id, 512);
        Entries(pack.Outfits, "outfits", o => o.Id, 128);
        Entries(pack.Clips, "clips", c => c.Id, 128);
        Require(pack.Characters.Any(c => c.Id == pack.StartCharacter), $"startCharacter: {pack.StartCharacter}");
        for (int i = 0; i < pack.Parts.Length; i++)
        {
            var part = pack.Parts[i];
            string path = $"parts[{i}] ({part.Id})";
            Require(ValidName(part.Name), path + ".name");
            Require(Wardrobe.Supports(part), $"{path}.slots / shape: {part.Shape}");
            Require(part.Color.Length == 7 && part.Color[0] == '#' && part.Color.Skip(1).All(char.IsAsciiHexDigit), $"{path}.color");
            Require(part.Width is null || part.Shape == "sleeve" && part.Width is >= .20 and <= .75, $"{path}.width");
            Require(part.Pleats is null || part.Shape is "pleatedSkirt" or "shortSkirt" or "dress" && part.Pleats is >= 4 and <= 32, $"{path}.pleats");
        }
        for (int i = 0; i < pack.Characters.Length; i++)
        {
            var character = pack.Characters[i];
            string path = $"characters[{i}] ({character.Id})";
            Require(character.Name != null && ValidName(character.Name), path + ".name");
            foreach (var (key, value) in character.Body ?? [])
            {
                string field = $"characters[{i}].body.{key} ({character.Id})";
                Require(BodyCatalog.TryGet(key, out var spec), field);
                Require(double.IsFinite(value) && value >= spec.Min && value <= spec.Max,
                    $"{field} [{spec.Min}–{spec.Max}]");
            }
            Wardrobe.Bind(pack.Parts, character.Wear, $"characters[{i}].wear");
        }
        for (int i = 0; i < pack.Outfits.Length; i++)
        {
            Require(ValidName(pack.Outfits[i].Name), $"outfits[{i}].name");
            Wardrobe.Bind(pack.Parts, pack.Outfits[i].Wear, $"outfits[{i}].wear");
        }
        foreach (var clip in pack.Clips) ValidateClip(clip);
    }

    public static void ValidateClip(Clip clip)
    {
        string path = $"clips ({clip.Id})";
        Require(ValidName(clip.Name), path + ".name");
        Require(clip.DurationMs is > 0 and <= 600_000, path + ".durationMs");
        Entries(clip.Tracks, path + ".tracks", track => track.Channel, Channels.Length);
        Require(clip.Tracks.Length > 0, path + ".tracks");
        foreach (var track in clip.Tracks)
        {
            string field = $"{path}.tracks ({track.Channel})";
            Require(Channels.Contains(track.Channel), field + ".channel");
            Require(track.Keys.Length is >= 2 and <= 4096, field + ".keys");
            double last = -1;
            for (int i = 0; i < track.Keys.Length; i++)
            {
                var key = track.Keys[i];
                Require(key is [_, >= 0 and <= 1] && key[0] == Math.Truncate(key[0]) && key[0] > last &&
                    key[0] <= clip.DurationMs && (i != 0 || key[0] == 0), $"{field}.keys[{i}]");
                last = key[0];
            }
            Require(last == clip.DurationMs, field + ".keys / durationMs");
        }
    }
}
