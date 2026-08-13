namespace LgcViewer.Core;

public static class CyclicImageNavigator
{
    public static bool CanNavigate(int itemCount) => itemCount > 1;

    public static int Move(int currentIndex, int itemCount, int delta)
    {
        if (itemCount <= 0)
        {
            return -1;
        }

        if (currentIndex < 0 || currentIndex >= itemCount)
        {
            throw new ArgumentOutOfRangeException(nameof(currentIndex));
        }

        if (itemCount == 1)
        {
            return 0;
        }

        var wrapped = ((long)currentIndex + delta) % itemCount;
        if (wrapped < 0)
        {
            wrapped += itemCount;
        }

        return (int)wrapped;
    }
}
