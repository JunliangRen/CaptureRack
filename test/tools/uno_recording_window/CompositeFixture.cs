internal static class CompositeFixture
{
    internal static short[] Generate(bool pal)
    {
        const int rate = 20_000_000;
        double halfLine = pal ? 640 : rate * 1001d / (30_000 * 1050);
        int rows = pal ? 625 : 525, pulses = pal ? 5 : 6;
        var samples = new short[(int)(halfLine * rows * 8)];
        Array.Fill(samples, (short)3500);
        for (int half = 0; half < rows * 8; half++)
        {
            int local = half % rows;
            bool vertical = local < 3 * pulses;
            if (!vertical && half % 2 != 0) continue;
            int start = (int)Math.Round(half * halfLine);
            int width = vertical ? local / pulses == 1 ? (int)halfLine - 94 : 47 : 94;
            Array.Fill(samples, (short)-4000, start, width);
            if (!vertical && start + 1200 < samples.Length)
                Array.Fill(samples, (short)(12000 + 8 * local), start + 210, 990);
        }
        return samples;
    }
}
