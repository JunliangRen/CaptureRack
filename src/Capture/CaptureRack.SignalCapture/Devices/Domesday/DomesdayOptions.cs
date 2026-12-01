namespace CaptureRack.SignalCapture;

public static class DomesdayOptions
{
    public static int HardwareRateMsps(bool protocolV1, int output) => protocolV1 && output <= 20 ? 20 : 40;

    public static IEnumerable<(string Pattern, double Gain)> Switches()
    {
        double[] ohms = [1500, 1000, 680, 560];
        var choices = Enumerable.Range(1, 15).Select(mask =>
        {
            double conductance = 0;
            for (int i = 0; i < ohms.Length; i++)
                if ((mask & (8 >> i)) != 0) conductance += 1 / ohms[i];
            return (Pattern: Convert.ToString(mask, 2).PadLeft(4, '0'), Gain: 1 + 1 / (200 * conductance));
        });
        return choices.OrderByDescending(c => c.Gain);
    }
}
