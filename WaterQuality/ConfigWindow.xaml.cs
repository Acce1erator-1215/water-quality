using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows;
using System.Windows.Forms;
using WaterQuality.Models;
using WaterQuality.Utils;
using Microsoft.Win32;

namespace WaterQuality
{
    partial class ConfigWindow : Window
    {
        private sealed record ColorPreset(string Title, string Hex, Brush Brush);
        private bool syncingBackgroundPreset;
        private string[]? installedFonts;
        private string gamePathDraft = "";

        private void LoadSettings()
        {
            var settings = Properties.Settings.Default;
            SetGamePathDraft(settings.GamePath);
            AutomaticUpdates.IsChecked = settings.AutomaticUpdates;
            try { AutoStartWithGame.IsChecked = GameStartup.IsEnabled; }
            catch (Exception ex) when (GameStartup.IsConfigurationError(ex))
            {
                LogUtils.WriteError("Read automatic game startup", ex);
                AutoStartWithGame.IsEnabled = false;
            }
            ComboBoxServer.SelectedValue = settings.Server;
            ChkBoxSecondaryServerEnabled.IsChecked = settings.SecondaryServerEnabled;
            ComboBoxSecondaryServer.SelectedValue = settings.SecondaryServer;
            ComboBoxInterfaceLanguage.ItemsSource = LanguageExt.InterfaceOptions();
            ComboBoxInterfaceLanguage.SelectedValue = settings.Language;
            ComboBoxShipNameLanguage.ItemsSource = LanguageExt.InterfaceOptions(shipNames: true);
            ComboBoxShipNameLanguage.SelectedValue = settings.ShipNameLanguage;
            ShortShipNames.IsChecked = settings.ShortShipNames;
            ComboBoxInterfaceLanguage.SelectionChanged += (_, _) => PreviewShipNames();
            ComboBoxShipNameLanguage.SelectionChanged += (_, _) => PreviewShipNames();
            ShortShipNames.Click += (_, _) => PreviewShipNames();
            PreviewShipNames();
            ComboBoxAPIType.SelectedValue = settings.APITypeSelection;
            ComboBoxColorStyle.SelectedIndex = settings.ColorStyle;
            AutoRecordEncounters.IsChecked = settings.RecordEncounters;
            ChkBoxShowClanBattleStar.IsChecked = settings.ShowClanBattleStar;
            ChkBoxDeveloperMode.IsChecked = settings.DeveloperMode;
            ChkBoxShowDevastatingStrikes.IsChecked = settings.ShowDevastatingStrikes;
            SliderPlayerColumnFontSize.Value = settings.PlayerColumnFontSize;
            SliderStatisticsColumnFontSize.Value = settings.StatisticsColumnFontSize;
            CustomFontEnabled.IsChecked = settings.UseCustomFont;
            ShowAllFonts.IsChecked = !Appearance.FeaturedFonts.Contains(settings.CustomFont, StringComparer.OrdinalIgnoreCase);
            SetFontChoices(settings.CustomFont);
            BackgroundPresets.ItemsSource = Appearance.BackgroundPresets.Select(preset =>
            {
                Appearance.TryColor(preset.Hex, out var color);
                return new ColorPreset((string)FindResource(preset.NameKey), preset.Hex, new SolidColorBrush(color));
            }).ToArray();
            BackgroundColorEnabled.IsChecked = settings.UseBackgroundColor;
            BackgroundColorText.Text = settings.BackgroundColor;
            BackgroundImageEnabled.IsChecked = settings.UseBackgroundImage;
            BackgroundImageFile.Text = settings.BackgroundImagePath;
            ImageOpacity.Value = settings.BackgroundImageOpacity;
            GlassEnabled.IsChecked = settings.UseGlass;
            GlassAmount.Value = settings.GlassTransparency;
        }

        private int SaveSettings()
        {
            var settings = Properties.Settings.Default;
            string gamePath = gamePathDraft.Trim().Trim('"').Trim();
            bool gamePathChanged = !string.Equals(gamePath, settings.GamePath, StringComparison.OrdinalIgnoreCase);
            bool autoStart = AutoStartWithGame.IsChecked == true;
            if (autoStart && !GameStartup.IsGameFolder(gamePath))
            {
                ShowAppearanceError("AutoStartGameFolderRequired", ComboBoxGamePath);
                return -2;
            }

            if (gamePathChanged && gamePath.Length > 0 && !File.Exists(Path.Combine(gamePath, "WorldOfWarships.exe")) &&
                System.Windows.MessageBox.Show(this, (string)FindResource("MsgBoxGamePathErrorConfirmation"),
                    (string)FindResource("MsgBoxConfirmation"), MessageBoxButton.YesNo, MessageBoxImage.Exclamation) != MessageBoxResult.Yes)
                return -2;

            if (BackgroundColorEnabled.IsChecked == true && !Appearance.TryColor(BackgroundColorText.Text, out _))
            {
                ShowAppearanceError("InvalidBackgroundColor", BackgroundColorText);
                return -2;
            }

            string imagePath = BackgroundImageFile.Text.Trim().Trim('"');
            if (BackgroundImageEnabled.IsChecked == true && Appearance.ReadImage(imagePath) == null)
            {
                ShowAppearanceError("InvalidBackgroundImage", BackgroundImageFile);
                return -2;
            }

            settings.AutomaticUpdates = AutomaticUpdates.IsChecked == true;
            settings.UseCustomFont = CustomFontEnabled.IsChecked == true;
            settings.CustomFont = FontChoice.SelectedItem as string ?? settings.CustomFont;
            settings.UseBackgroundColor = BackgroundColorEnabled.IsChecked == true;
            settings.BackgroundColor = BackgroundColorText.Text.Trim();
            settings.UseBackgroundImage = BackgroundImageEnabled.IsChecked == true;
            settings.BackgroundImagePath = imagePath;
            settings.BackgroundImageOpacity = ImageOpacity.Value;
            settings.UseGlass = GlassEnabled.IsChecked == true;
            settings.GlassTransparency = GlassAmount.Value;
            if (gamePathChanged) settings.GamePath = gamePath;
            settings.Server = ComboBoxServer.SelectedValue as string ?? settings.Server;
            settings.SecondaryServerEnabled = ChkBoxSecondaryServerEnabled.IsChecked == true;
            settings.SecondaryServer = ComboBoxSecondaryServer.SelectedValue as string ?? settings.SecondaryServer;
            settings.Language = ComboBoxInterfaceLanguage.SelectedValue as string ?? settings.Language;
            settings.ShipNameLanguage = ComboBoxShipNameLanguage.SelectedValue as string ?? settings.ShipNameLanguage;
            settings.ShortShipNames = ShortShipNames.IsChecked == true;
            settings.APITypeSelection = ComboBoxAPIType.SelectedValue as string ?? settings.APITypeSelection;
            settings.ColorStyle = ComboBoxColorStyle.SelectedIndex;
            settings.RecordEncounters = AutoRecordEncounters.IsChecked == true;
            settings.ShowClanBattleStar = ChkBoxShowClanBattleStar.IsChecked == true;
            settings.DeveloperMode = ChkBoxDeveloperMode.IsChecked == true;
            settings.ShowDevastatingStrikes = ChkBoxShowDevastatingStrikes.IsChecked == true;
            settings.PlayerColumnFontSize = SliderPlayerColumnFontSize.Value;
            settings.StatisticsColumnFontSize = SliderStatisticsColumnFontSize.Value;
            try
            {
                settings.Save();
            }
            catch (System.Configuration.ConfigurationErrorsException ex)
            {
                LogUtils.WriteError("Settings", ex);
                settings.Reload();
                return -1;
            }

            if (AutoStartWithGame.IsEnabled)
            {
                try { GameStartup.Configure(autoStart, gamePath); }
                catch (Exception ex) when (GameStartup.IsConfigurationError(ex))
                {
                    LogUtils.WriteError("Save automatic game startup", ex);
                    ShowAppearanceError(ex is PathTooLongException ? "AutoStartPathTooLong" : "AutoStartSaveFailed", AutoStartWithGame);
                    return -2;
                }
            }

            return 0;
        }

        private void AutoDetectGamePath()
        {
            ComboBoxGamePath.Items.Clear();
            const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var apps = hive.OpenSubKey(uninstall);
                    if (apps == null) continue;
                    foreach (string name in apps.GetSubKeyNames())
                    {
                        using var entry = apps.OpenSubKey(name);
                        if (entry?.GetValue("Publisher") is not ("Wargaming.net" or "Wargaming Group Limited" or "360.cn" or "Lesta Games"))
                            continue;
                        if (entry.GetValue("InstallLocation") is string path && !string.IsNullOrWhiteSpace(path) &&
                            File.Exists(Path.Combine(path, "WorldOfWarships.exe")) && !ComboBoxGamePath.Items.Contains(path))
                            ComboBoxGamePath.Items.Add(path);
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Discovery is optional. Keep the saved path and manual picker available.
                    LogUtils.WriteError("Detect game folder", ex);
                }
            }
        }

        private void PreviewShipNames()
        {
            if (ComboBoxShipNameLanguage.SelectedValue is not string selected ||
                ComboBoxInterfaceLanguage.SelectedValue is not string ui) return;
            var language = ShipInfoUtils.ResolveShipLanguage(LanguageExt.GetLanguageByName(selected), ui);
            string NameOf(string id) => ShipInfoUtils.DisplayName(id, language, ShortShipNames.IsChecked == true);
            ShipNamePreview.Text = string.Join("  ·  ", NameOf("4276041424"), NameOf("4181669616"), NameOf("3539940816"));
        }

        public ConfigWindow()
        {
            InitializeComponent();
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16);
            // No wallpaper behind the dialog. Preserve main window tints without either alpha layer.
            foreach (string key in new[] { "Canvas", "Panel", "Surface", "Rail" })
                if (TryFindResource(key) is SolidColorBrush brush)
                {
                    var rgb = brush.Color;
                    Resources[key] = new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B));
                }
            SourceInitialized += (_, _) => App.ThemeCaption(this);
            AppVersion.Text = "v" + ApplicationUpdate.Current;
            AutoDetectGamePath();
            LoadSettings();
            ComboBoxGamePath.AddHandler(System.Windows.Controls.TextBox.TextChangedEvent, new TextChangedEventHandler(GamePath_TextChanged));
        }

        private void SetGamePathDraft(string path)
        {
            gamePathDraft = path;
            ComboBoxGamePath.SelectedItem = ComboBoxGamePath.Items.Contains(path) ? path : null;
            ComboBoxGamePath.Text = path;
        }

        private void GamePath_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.TextBox { IsKeyboardFocused: true } editor)
                gamePathDraft = editor.Text;
        }

        private void GamePath_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ComboBoxGamePath.SelectedItem is string path &&
                (ComboBoxGamePath.IsDropDownOpen || ComboBoxGamePath.IsKeyboardFocusWithin))
                gamePathDraft = path;
        }

        private void ShowAppearanceError(string label, System.Windows.Controls.Control control)
        {
            System.Windows.MessageBox.Show(this, (string)FindResource(label), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            SettingsTabs.SelectedItem = control == ComboBoxGamePath ? GeneralTab : BackgroundTab;
            SettingsTabs.UpdateLayout();
            control.BringIntoView();
            control.Focus();
        }

        private void SetFontChoices(string? selection)
        {
            var choices = ShowAllFonts.IsChecked == true
                ? installedFonts ??= System.Windows.Media.Fonts.SystemFontFamilies.Select(font => font.Source)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray()
                : Appearance.FeaturedFonts;
            FontChoice.ItemsSource = choices;
            FontChoice.SelectedItem = choices.FirstOrDefault(name => string.Equals(name, selection, StringComparison.OrdinalIgnoreCase))
                ?? Appearance.FeaturedFonts[0];
        }

        private void ShowAllFonts_Click(object sender, RoutedEventArgs e) => SetFontChoices(FontChoice.SelectedItem as string);

        private void FontChoice_SelectionChanged(object sender, RoutedEventArgs e)
        {
            if (PreviewSurface == null) return;
            if (CustomFontEnabled.IsChecked == true && FontChoice.SelectedItem is string font)
                PreviewSurface.SetValue(TextBlock.FontFamilyProperty, Appearance.Font(font));
            else
                PreviewSurface.ClearValue(TextBlock.FontFamilyProperty);
        }

        private void BackgroundColorText_Changed(object sender, TextChangedEventArgs e) => SyncBackgroundPreset();

        private void BackgroundColorEnabled_Changed(object sender, RoutedEventArgs e) => SyncBackgroundPreset();

        private void SyncBackgroundPreset()
        {
            if (ColorSwatch == null || BackgroundPresets == null || BackgroundColorText == null) return;

            bool valid = Appearance.TryColor(BackgroundColorText.Text, out var color);
            ColorSwatch.Background = valid ? new SolidColorBrush(color) : Brushes.Transparent;
            syncingBackgroundPreset = true;
            BackgroundPresets.SelectedValue = valid && BackgroundColorEnabled.IsChecked == true
                ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : null;
            syncingBackgroundPreset = false;
        }

        private void BackgroundPresets_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (syncingBackgroundPreset || BackgroundPresets.SelectedItem is not ColorPreset preset) return;

            BackgroundColorText.Text = preset.Hex;
            BackgroundColorEnabled.IsChecked = true;
        }

        private void ChooseBackgroundColor_Click(object sender, RoutedEventArgs e)
        {
            using var picker = new ColorDialog { FullOpen = true };
            if (Appearance.TryColor(BackgroundColorText.Text, out var color))
                picker.Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
            if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                BackgroundColorText.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        }

        private void ChooseBackgroundImage_Click(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog {
                Title = (string)FindResource("BackgroundImageLabel"),
                Filter = $"{FindResource("BackgroundImageLabel")} (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff"
            };
            if (picker.ShowDialog(this) == true)
                BackgroundImageFile.Text = picker.FileName;
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            FolderBrowserDialog dialog = new();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                SetGamePathDraft(dialog.SelectedPath);
            }
        }

        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (Owner is not MainWindow main) return;
            CheckForUpdates.IsEnabled = false;
            try { await main.CheckForUpdate(this); }
            finally { CheckForUpdates.IsEnabled = true; }
        }

        internal static Uri IssueReportUrl(string template, Version version) =>
            new($"https://github.com/{ApplicationUpdate.Repository}/issues/new?body={Uri.EscapeDataString(string.Format(template, version))}");

        internal static Uri UserGuideUrl(Language language)
        {
            string readme = LanguageExt.Resolve(language) switch
            {
                Models.Language.ZH_TW => "docs/README.zh-TW.md",
                Models.Language.ZH_CN => "docs/README.zh-CN.md",
                Models.Language.PT_BR => "docs/README.pt-BR.md",
                Models.Language.JA_JP => "docs/README.ja.md",
                Models.Language.KO_KR => "docs/README.ko.md",
                Models.Language.RU_RU => "docs/README.ru.md",
                Models.Language.FR_FR => "docs/README.fr.md",
                Models.Language.DE_DE => "docs/README.de.md",
                Models.Language.ES_ES => "docs/README.es.md",
                _ => "README.md"
            };
            return new Uri($"https://github.com/{ApplicationUpdate.Repository}/blob/dev/{readme}#guide");
        }

        private void UserGuide_Click(object sender, RoutedEventArgs e)
        {
            var language = LanguageExt.GetLanguageByName(Properties.Settings.Default.Language);
            var url = UserGuideUrl(language).AbsoluteUri;
            try { using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                LogUtils.WriteError("UserGuide", ex);
                System.Windows.MessageBox.Show(this, url, (string)FindResource("UserGuide"));
            }
        }

        private void ReportIssue_Click(object sender, RoutedEventArgs e)
        {
            var url = IssueReportUrl((string)FindResource("ReportIssueTemplate"), ApplicationUpdate.Current);
            OpenIssueResource(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }, "ReportIssueOpenFailed");
        }

        private void OpenIssueLog_Click(object sender, RoutedEventArgs e)
        {
            var path = LogUtils.CurrentLogFile;
            if (path == null || !File.Exists(path))
            {
                System.Windows.MessageBox.Show(this, (string)FindResource("ReportIssueLogMissing"),
                    (string)FindResource("ReportIssue"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var start = new ProcessStartInfo("explorer.exe");
            start.ArgumentList.Add($"/select,{path}");
            OpenIssueResource(start, "ReportIssueLogOpenFailed");
        }

        private void OpenIssueResource(ProcessStartInfo start, string error)
        {
            try { using var process = Process.Start(start); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                LogUtils.WriteError(error, ex);
                System.Windows.MessageBox.Show(this, (string)FindResource(error),
                    (string)FindResource("MsgBoxError"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            int result = SaveSettings();
            if (result == 0)
            {
                DialogResult = true;
            }
            else if (result == -1)
            {
                System.Windows.MessageBox.Show(TryFindResource("MsgBoxInputError") as string, TryFindResource("MsgBoxError") as string, MessageBoxButton.OK, MessageBoxImage.Exclamation);
            }

        }

    }
}
