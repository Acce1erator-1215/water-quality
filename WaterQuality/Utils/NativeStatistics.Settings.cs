using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Threading;

namespace WaterQuality.Utils;

internal static partial class NativeStatistics
{
    private static bool settingsSectionUnavailable;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(SearchPath)]
    private static extern int water_settings_section_v1(byte[] input, nuint length, [Out] byte[] output, nuint capacity);

    internal sealed record SettingsSection(string Name, bool InDefaultNamespace, string[] Overrides);
    internal sealed record SelectedSettingsSection([property: JsonRequired] int? Index);

    internal static SelectedSettingsSection? SelectSettingsSection(SettingsSection[] sections)
    {
        if (sections.Length > 128 || Volatile.Read(ref settingsSectionUnavailable)) return null;
        var reply = Invoke<SelectedSettingsSection>(water_settings_section_v1, sections, 256, ref settingsSectionUnavailable);
        return reply?.Index is int index && (uint)index >= sections.Length ? null : reply;
    }
}
