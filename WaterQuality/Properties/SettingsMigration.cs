using System;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace WaterQuality.Properties;

internal static class SettingsMigration
{
    internal static bool Run()
    {
        try
        {
            var path = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            if (!File.Exists(path)) return true;
            var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            if (!Migrate(doc)) return true;

            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Keep section elements on separate lines for the .NET configuration reader.
                doc.Save(temp);
                File.Replace(temp, path, path + ".bak");
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ConfigurationErrorsException)
        {
            System.Windows.MessageBox.Show("無法讀取或移轉設定，請檢查設定檔後再試。\\n" + ex.Message, "水質檢測器");
            return false;
        }
    }

    internal static bool Migrate(XDocument doc)
    {
        var group = doc.Root?.Element("userSettings");
        var current = typeof(Settings).FullName!;
        if (group == null || group.Element(current) != null) return false;

        // A user.config contains only overrides. Preserve every value, including explicit opt-outs.
        var previous = group.Elements().Where(e => e.Name.Namespace == XNamespace.None &&
            e.Name.LocalName.EndsWith(".Properties.Settings", StringComparison.Ordinal) &&
            e.Elements("setting").Any(s => (string?)s.Attribute("name") is
                nameof(Settings.SettingsUpgradeDone) or nameof(Settings.GamePath) or nameof(Settings.RecordEncounters)))
            .Take(2).ToArray();
        if (previous.Length != 1) return false;
        var oldName = previous[0].Name.LocalName;
        previous[0].Name = current;
        var declaration = doc.Root?.Element("configSections")?.Elements("sectionGroup")
            .FirstOrDefault(g => (string?)g.Attribute("name") == "userSettings");
        declaration?.Elements("section").FirstOrDefault(s => (string?)s.Attribute("name") == oldName)
            ?.SetAttributeValue("name", current);
        return true;
    }
}
