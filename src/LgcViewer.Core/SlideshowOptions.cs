namespace LgcViewer.Core;

public enum SlideshowTransition
{
    None,
    Fade
}

public sealed record SlideshowOptions(
    TimeSpan Interval,
    bool Loop,
    SlideshowTransition Transition,
    string? BackgroundMusicPath)
{
    public static SlideshowOptions Default { get; } = new(
        TimeSpan.FromSeconds(3),
        Loop: true,
        SlideshowTransition.Fade,
        BackgroundMusicPath: null);

    public SlideshowOptions Normalize()
    {
        var seconds = Math.Clamp(Interval.TotalSeconds, 1, 60);
        var musicPath = string.IsNullOrWhiteSpace(BackgroundMusicPath)
            ? null
            : Path.GetFullPath(BackgroundMusicPath.Trim());
        return this with
        {
            Interval = TimeSpan.FromSeconds(seconds),
            BackgroundMusicPath = musicPath
        };
    }
}
