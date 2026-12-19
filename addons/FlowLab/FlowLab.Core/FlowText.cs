namespace TarazedCad.Flow;

/// <summary>Numbers written the way people read them in the notes.</summary>
public static class FlowText
{
    /// <summary>"850", "25 thousand", "2.18 million".</summary>
    public static string Count(double v)
    {
        double a = Math.Abs(v);
        if (a >= 1e6) return $"{v / 1e6:0.##} million";
        if (a >= 1e4) return $"{v / 1e3:0.#} thousand";
        return $"{v:0}";
    }

    /// <summary>
    /// A number to three significant figures (or <paramref name="figures"/>), as people read a measurement: "27.1",
    /// "0.656", "240", "3.02", "1,230", "0".
    /// </summary>
    public static string Sig(double v, int figures = 3)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
        if (v == 0) return "0";
        int mag = (int)Math.Floor(Math.Log10(Math.Abs(v)));
        int decimals = figures - 1 - mag;
        double r = decimals >= 0 ? Math.Round(v, Math.Min(decimals, 15), MidpointRounding.AwayFromZero)
                                 : Math.Round(v / Math.Pow(10, -decimals), MidpointRounding.AwayFromZero) * Math.Pow(10, -decimals);
        // Rounding up past a power of ten (9.996 -> 10.0) leaves one figure too many.
        if (r != 0 && Math.Floor(Math.Log10(Math.Abs(r))) > mag && decimals > 0) decimals--;
        return decimals > 0 ? r.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture)
                            : r.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>A share of something: "35 % of it" up to twice it, then "about 500 times it".</summary>
    public static string Share(double share, string of)
    {
        if (share < 2) return $"{share * 100:0} % of {of}";
        double digits = Math.Pow(10, Math.Floor(Math.Log10(share)) - 1);
        return $"about {Math.Round(share / digits) * digits:0} times {of}";
    }
}
