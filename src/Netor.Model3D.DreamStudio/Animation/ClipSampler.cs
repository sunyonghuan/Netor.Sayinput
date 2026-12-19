using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Animation;

internal static class ClipSampler
{
    public static double Sample(Track track, double time)
    {
        var keys = track.Keys;
        if (time <= 0) return keys[0][1];
        if (time >= keys[^1][0]) return keys[^1][1];
        int lo = 0, hi = keys.Length - 1;
        while (hi > lo + 1)
        {
            int mid = (lo + hi) / 2;
            if (keys[mid][0] > time) hi = mid;
            else lo = mid;
        }
        double t = (time - keys[lo][0]) / (keys[hi][0] - keys[lo][0]);
        return double.Lerp(keys[lo][1], keys[hi][1], t);
    }

    public static Clip SetKey(Clip clip, string channel, int ms, double value)
    {
        var track = clip.Tracks.FirstOrDefault(t => t.Channel == channel);
        var keys = track?.Keys ?? [[0, 0], [clip.DurationMs, 0]];
        var changed = new Track(channel, keys.Where(k => k[0] != ms).Append([ms, value]).OrderBy(k => k[0]).ToArray());
        Clip candidate = clip with
        {
            Tracks = track == null ? [.. clip.Tracks, changed] : clip.Tracks.Select(t => t == track ? changed : t).ToArray()
        };
        PackageRules.ValidateClip(candidate);
        return candidate;
    }

    public static Clip MoveKey(Clip clip, string channel, int from, int? to)
    {
        var track = clip.Tracks.Single(t => t.Channel == channel);
        var key = track.Keys.FirstOrDefault(k => k[0] == from);
        PackageRules.Require(key != null && from > 0 && from < clip.DurationMs, $"{channel}: 0 < {from} < {clip.DurationMs}");
        var keys = track.Keys.Where(k => k != key);
        if (to is int target) keys = keys.Append([target, key![1]]);
        var changed = new Track(channel, keys.OrderBy(k => k[0]).ToArray());
        var candidate = clip with { Tracks = clip.Tracks.Select(t => t == track ? changed : t).ToArray() };
        PackageRules.ValidateClip(candidate);
        return candidate;
    }

    public static Clip Resize(Clip clip, int duration)
    {
        var tracks = clip.Tracks.Select(t => t with { Keys = [.. t.Keys[..^1], [duration, t.Keys[^1][1]]] }).ToArray();
        var candidate = clip with { DurationMs = duration, Tracks = tracks };
        PackageRules.ValidateClip(candidate);
        return candidate;
    }
}
