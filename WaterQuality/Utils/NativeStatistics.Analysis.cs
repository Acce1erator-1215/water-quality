using System;
using System.Runtime.InteropServices;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static volatile bool analysisDensityUnavailable;
    private static volatile bool analysisTeamUnavailable;
    private static volatile bool analysisPositionsUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_winrate_positions_v1([In] byte[] rated, nuint count,
        nuint steps, uint ranked, [Out] double[] output);

    internal static double[]? WinratePositions(byte[] rated, int steps, bool ranked)
    {
        if (analysisPositionsUnavailable || rated.Length is < 1 or > 128 || steps < rated.Length - 1 || steps >= 128)
            return null;
        var positions = new double[rated.Length];
        try
        {
            if (water_winrate_positions_v1(rated, (nuint)rated.Length, (nuint)steps, ranked ? 1u : 0u, positions) != 0)
                return null;
            for (int i = 0; i < positions.Length; i++)
                if (rated[i] == 0 ? positions[i] != -1 : !double.IsFinite(positions[i]) || positions[i] < 0 || positions[i] > steps)
                    return null;
            return positions;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            analysisPositionsUnavailable = true;
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TeamMetrics
    {
        public double Mean;
        public double Median;
        public double MeanDamage;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_analysis_team_v1([In] double[] rates, nuint rateCount,
        [In] double[] damage, nuint damageCount, out TeamMetrics output);

    internal static (double? Mean, double? Median, double? MeanDamage)? AnalysisTeam(double[] rates, double[] damage)
    {
        if (analysisTeamUnavailable || rates.Length > 128 || damage.Length > 128) return null;
        try
        {
            if (water_analysis_team_v1(rates, (nuint)rates.Length, damage, (nuint)damage.Length, out var result) != 0)
                return null;
            if (rates.Length == 0 ? result.Mean != -1 || result.Median != -1 :
                result.Mean is not (>= 0 and <= 1) || result.Median is not (>= 0 and <= 1)) return null;
            if (damage.Length == 0 ? result.MeanDamage != -1 :
                !double.IsFinite(result.MeanDamage) || result.MeanDamage < 0) return null;
            return (rates.Length == 0 ? null : result.Mean, rates.Length == 0 ? null : result.Median,
                damage.Length == 0 ? null : result.MeanDamage);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            analysisTeamUnavailable = true;
            return null;
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_winrate_density_v1([In] double[] rates, nuint count,
        [In] double[] grid, nuint steps, double sigma, [Out] double[] output, nuint capacity);

    internal static bool TryWinrateDensity(double[] rates, double[] grid, double sigma, double[] output)
    {
        if (analysisDensityUnavailable || rates.Length is < 1 or > 128 ||
            grid.Length is < 1 or > 256 || output.Length != grid.Length ||
            ReferenceEquals(output, rates) || ReferenceEquals(output, grid)) return false;
        try
        {
            if (water_winrate_density_v1(rates, (nuint)rates.Length, grid, (nuint)grid.Length,
                sigma, output, (nuint)output.Length) != 0) return false;
            foreach (double value in output)
                if (!double.IsFinite(value) || value < 0) return false;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            analysisDensityUnavailable = true;
            return false;
        }
    }
}