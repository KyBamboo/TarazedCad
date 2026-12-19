namespace TarazedCad.Flow;

/// <summary>Colours for speed and pressure pictures: "turbo", dark blue (low) through green to dark red (high).</summary>
public static class FlowColors
{
    // The Turbo colour table, 64 steps.
    private const string Table = "30123b351e58392a733d358b4040a2424bb54456c74661d6466be34776ee4680f6458afc4294ff3d9efe37a8fa2fb2f427bee920c7df1bd0d518d7ca18dec01ae4b620eaac2aefa135f39443f78752fa7a61fc6c71fe5f80ff538fff499cfe40a9fb39b4f836bef434c8ef34d2e935dbe236e3db38ebd339f1cb3af6c33afaba39fcb136fea732fe9b2dfe9029fc8423f9751df56918f15d13ec530fe7490ce14109da3907d23105ca2a04c12302b71d02ac1701a11201950d018808027a0403";
    private static readonly byte[] T = Enumerable.Range(0, Table.Length / 2).Select(i => Convert.ToByte(Table.Substring(2 * i, 2), 16)).ToArray();

    /// <summary>The colour at x in 0..1 (outside is clamped), as bytes.</summary>
    public static (byte R, byte G, byte B) Turbo(double x)
    {
        int n = T.Length / 3;
        double p = Math.Clamp(double.IsNaN(x) ? 0 : x, 0, 1) * (n - 1);
        int i = Math.Min((int)p, n - 2);
        double t = p - i;
        byte L(int c) => (byte)Math.Round(T[3 * i + c] * (1 - t) + T[3 * (i + 1) + c] * t);
        return (L(0), L(1), L(2));
    }
}
