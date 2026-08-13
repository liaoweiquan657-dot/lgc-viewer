namespace LgcViewer.Core;

public readonly record struct SlideshowStep(int Index, bool Advanced, bool Wrapped);

public static class SlideshowNavigator
{
    public static SlideshowStep Next(int currentIndex, int itemCount, bool loop)
    {
        if (itemCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itemCount), "A slideshow requires at least one item.");
        }

        if (currentIndex < 0 || currentIndex >= itemCount)
        {
            throw new ArgumentOutOfRangeException(nameof(currentIndex));
        }

        if (currentIndex + 1 < itemCount)
        {
            return new SlideshowStep(currentIndex + 1, Advanced: true, Wrapped: false);
        }

        if (loop && itemCount > 1)
        {
            return new SlideshowStep(0, Advanced: true, Wrapped: true);
        }

        return new SlideshowStep(currentIndex, Advanced: false, Wrapped: false);
    }
}
