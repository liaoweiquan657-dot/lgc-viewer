namespace LgcViewer.Core;

public static class DpiZoomMath
{
    public static double RenderScaleForDisplayPercent(double displayPercent, double dpiScale)
    {
        ValidateDpiScale(dpiScale);
        if (!double.IsFinite(displayPercent) || displayPercent <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(displayPercent));
        }

        return displayPercent / 100.0 / dpiScale;
    }

    public static double DisplayPercentForRenderScale(double renderScale, double dpiScale)
    {
        ValidateDpiScale(dpiScale);
        if (!double.IsFinite(renderScale) || renderScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(renderScale));
        }

        return renderScale * dpiScale * 100.0;
    }

    private static void ValidateDpiScale(double dpiScale)
    {
        if (!double.IsFinite(dpiScale) || dpiScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpiScale));
        }
    }
}
