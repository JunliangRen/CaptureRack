using CaptureRack.DeckLink;

namespace CaptureRack.Monitoring.Video;

public readonly record struct VideoScopeDisplaySize(double WaveformWidth, double WaveformHeight, double VectorSide, double Scale)
{
    public static VideoScopeDisplaySize? FromLayout(double waveWidth, double waveHeight, double vectorWidth, double vectorHeight, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0) return null;
        bool hasWave = waveWidth > 0 && double.IsFinite(waveWidth) && waveHeight > 0 && double.IsFinite(waveHeight);
        double vectorSide = Math.Min(vectorWidth, vectorHeight);
        bool hasVector = vectorSide > 0 && double.IsFinite(vectorSide);
        if (!hasWave && !hasVector) return null;

        return new VideoScopeDisplaySize(hasWave ? waveWidth : VideoScopes.WaveformWidth / scale,
            hasWave ? waveHeight : VideoScopes.WaveformHeight / scale,
            hasVector ? vectorSide : VideoScopes.VectorSize / scale, scale);
    }
}
