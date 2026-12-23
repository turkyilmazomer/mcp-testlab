namespace McpSentinel.Evaluation.Regression;

/// <summary>Small, dependency-free statistics used by regression analysis (docs/EVALUATION-SPEC.md §11).</summary>
public static class Statistics
{
    /// <summary>
    /// Two-sided Fisher's exact test for the 2×2 table [[a, b], [c, d]] (rows: baseline/current, columns: pass/fail).
    /// Sums the probabilities of all tables with the same margins that are no more likely than the observed one.
    /// </summary>
    public static double FisherExactTwoSided(int a, int b, int c, int d)
    {
        var row1 = a + b;
        var col1 = a + c;
        var n = a + b + c + d;
        var observed = HypergeometricLog(a, row1, col1, n);
        var min = Math.Max(0, row1 + col1 - n);
        var max = Math.Min(row1, col1);
        double p = 0;
        for (var x = min; x <= max; x++)
        {
            var lp = HypergeometricLog(x, row1, col1, n);
            if (lp <= observed + 1e-7) p += Math.Exp(lp);
        }

        return Math.Min(1, p);
    }

    /// <summary>Mann–Whitney U test, normal approximation with tie correction; two-sided p-value.</summary>
    public static double MannWhitneyTwoSided(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        int n1 = x.Count, n2 = y.Count;
        if (n1 == 0 || n2 == 0) return 1;
        var all = x.Select(v => (v, g: 0)).Concat(y.Select(v => (v, g: 1))).OrderBy(t => t.v).ToList();
        var ranks = new double[all.Count];
        double tieTerm = 0;
        for (var i = 0; i < all.Count;)
        {
            var j = i;
            while (j + 1 < all.Count && all[j + 1].v.Equals(all[i].v)) j++;
            var rank = (i + j + 2) / 2.0;
            for (var k = i; k <= j; k++) ranks[k] = rank;
            var t = j - i + 1;
            tieTerm += (double)t * t * t - t;
            i = j + 1;
        }

        var r1 = all.Select((t, i) => t.g == 0 ? ranks[i] : 0).Sum();
        var u1 = r1 - n1 * (n1 + 1) / 2.0;
        var mean = n1 * n2 / 2.0;
        var n = n1 + n2;
        var variance = n1 * n2 / 12.0 * (n + 1 - tieTerm / (n * (n - 1.0)));
        if (variance <= 0) return 1;
        var z = (Math.Abs(u1 - mean) - 0.5) / Math.Sqrt(variance);
        return Math.Min(1, 2 * NormalUpperTail(Math.Max(0, z)));
    }

    /// <summary>Total-variation distance between two categorical distributions given as samples.</summary>
    public static double TotalVariation<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) where T : notnull
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        var pa = a.GroupBy(v => v).ToDictionary(g => g.Key, g => (double)g.Count() / a.Count);
        var pb = b.GroupBy(v => v).ToDictionary(g => g.Key, g => (double)g.Count() / b.Count);
        return 0.5 * pa.Keys.Union(pb.Keys).Sum(k => Math.Abs(pa.GetValueOrDefault(k) - pb.GetValueOrDefault(k)));
    }

    public static double Median(IReadOnlyList<double> values)
    {
        var s = values.Order().ToList();
        if (s.Count == 0) return double.NaN;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    private static double HypergeometricLog(int x, int row1, int col1, int n) =>
        LogChoose(col1, x) + LogChoose(n - col1, row1 - x) - LogChoose(n, row1);

    private static double LogChoose(int n, int k) => LogFactorial(n) - LogFactorial(k) - LogFactorial(n - k);

    private static double LogFactorial(int n)
    {
        double s = 0;
        for (var i = 2; i <= n; i++) s += Math.Log(i);
        return s;
    }

    /// <summary>P(Z &gt; z) for the standard normal (Abramowitz–Stegun 7.1.26 via erfc; |error| &lt; 1.5e-7).</summary>
    private static double NormalUpperTail(double z) => 0.5 * Erfc(z / Math.Sqrt(2));

    private static double Erfc(double x)
    {
        var t = 1 / (1 + 0.3275911 * x);
        var poly = t * (0.254829592 + t * (-0.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429))));
        return poly * Math.Exp(-x * x);
    }
}
