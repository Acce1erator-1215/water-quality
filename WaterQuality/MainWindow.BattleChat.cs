using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using WaterQuality.Models;
using WaterQuality.Utils;

namespace WaterQuality
{
    partial class MainWindow
    {
        private sealed record ChatShip(string Name, string ShipType);

        private void BattleChat_Click(object sender, RoutedEventArgs e) => ShowBattleChat(this, null);

        private void ShowBattleChat(Window parent, string? linked)
        {
            var archived = activeArchive;
            var battle = DataContext as Battlefield;
            string? direct = linked ?? archived?.LookupPath ?? (archived == null ? lastOpenedBattle : null);
            if (!string.Equals(Path.GetExtension(direct), ".wowsreplay", StringComparison.OrdinalIgnoreCase)) direct = null;
            string? owner = archived?.PlayerName ?? battle?.Allies.FirstOrDefault(player => player.Relation == "0")?.Name;
            DateTime? start = archived != null ? HistoryResults.Timestamp(archived.Stamp) : battle?.BattleStartTime.LocalDateTime;
            string gamePath = Properties.Settings.Default.GamePath;
            var window = new Window { Title = T("BattleChat"), Owner = parent, Width = Math.Min(880, Math.Max(600, ActualWidth)),
                Height = Math.Min(650, Math.Max(400, ActualHeight)), MinWidth = 450, MinHeight = 285,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground };
            window.SetResourceReference(FontFamilyProperty, "InterfaceFont");
            window.SourceInitialized += (_, _) => App.ThemeCaption(window);
            var body = new DockPanel { Margin = new Thickness(16) };
            window.Content = body;
            var toolbar = Toolbar(body);
            var open = new Button { Content = T("BtnOpen"), Margin = new Thickness(0, 0, 12, 0) };
            toolbar.Children.Add(open);
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            toolbar.Children.Add(title);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(status, Dock.Top);
            body.Children.Add(status);
            var transcript = new RichTextBox { IsReadOnly = true, FontSize = 15,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Document = new FlowDocument { PagePadding = new Thickness(10) } };
            transcript.SetResourceReference(Control.BackgroundProperty, "Panel");
            transcript.SetResourceReference(Control.ForegroundProperty, "Ink");
            transcript.SetResourceReference(Control.BorderBrushProperty, "Edge");
            System.Windows.Automation.AutomationProperties.SetName(transcript, T("BattleChat"));
            body.Children.Add(transcript);
            using var closing = new CancellationTokenSource();
            window.Closed += (_, _) => closing.Cancel();
            var token = closing.Token;

            async Task Load(string? path, bool findMatch = false)
            {
                open.IsEnabled = false;
                title.Text = "";
                transcript.Document.Blocks.Clear();
                status.Text = T("BattleChatLoading");
                try
                {
                    var chat = await Task.Run(() =>
                    {
                        if (findMatch && (path == null || !File.Exists(path)) && start != null && WoWsNumbers.IsPlayer(owner ?? ""))
                        {
                            path = ReplayCatalog.Scan(gamePath).FirstOrDefault(item =>
                                string.Equals(item.Player, owner, StringComparison.OrdinalIgnoreCase) &&
                                HistoryResults.Timestamp(item.Stamp) == start)?.Path;
                        }
                        return path != null && File.Exists(path) ? ReplayChat.Read(path, token) : null;
                    }, token);
                    if (token.IsCancellationRequested) return;
                    if (chat == null)
                    {
                        status.Text = T("BattleChatMissing");
                        return;
                    }
                    title.Text = $"{HistoryResults.DisplayStamp(chat.Stamp)}  ·  {chat.Map}";
                    status.Text = chat.Messages.Count == 0 ? T("BattleChatEmpty") : T("BattleChatRecorded");
                    var shipLanguage = LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage);
                    var ships = new Dictionary<string, ChatShip>();
                    var glyphStyle = (Style)FindResource("ShipClassGlyph");
                    foreach (var message in chat.Messages)
                    {
                        string channel = T(message.Channel switch
                        {
                            ReplayChat.Channel.All => "BattleChatAll",
                            ReplayChat.Channel.Team => "BattleChatTeam",
                            _ => "BattleChatDivision"
                        });
                        string senderName = message.Sender ?? string.Format(T("BattleChatUnknownSender"), message.SenderId);
                        var side = message.Source?.Side ?? ReplayChat.Side.Unknown;
                        string sideLabel = T(side switch
                        {
                            ReplayChat.Side.Self => "BattleChatSelf",
                            ReplayChat.Side.Ally => "BattleChatAlly",
                            ReplayChat.Side.Enemy => "BattleChatEnemy",
                            _ => "BattleChatUnknownSide"
                        });
                        ChatShip? ship = null;
                        if (message.Source is { ShipId.Length: > 0 } source)
                        {
                            if (!ships.TryGetValue(source.ShipId, out ship))
                                ship = ships[source.ShipId] = new ChatShip(ShipInfoUtils.GetShipNameByID(source.ShipId, shipLanguage),
                                    ShipInfoUtils.GetShipTypeByID(source.ShipId));
                            senderName = $"{ship.Name} · {senderName}";
                        }
                        var time = TimeSpan.FromSeconds(message.Seconds);
                        var line = new Paragraph { Margin = new Thickness(0, 0, 0, 5) };
                        var prefix = new Run($"{(int)time.TotalMinutes:00}:{time.Seconds:00}   ");
                        prefix.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                        var channelTag = new Run($"[{channel}]") { FontWeight = FontWeights.SemiBold };
                        string channelInk = message.Channel switch
                        {
                            ReplayChat.Channel.All => "BattleChatAllInk",
                            ReplayChat.Channel.Team => "BattleChatTeamInk",
                            _ => "BattleChatDivisionInk"
                        };
                        channelTag.SetResourceReference(TextElement.ForegroundProperty, channelInk);
                        if (message.Channel == ReplayChat.Channel.All)
                            channelTag.SetResourceReference(TextElement.BackgroundProperty, "BattleChatAllTagBackground");
                        string sideInk = side switch
                        {
                            ReplayChat.Side.Self or ReplayChat.Side.Ally => "AnalysisAllyInk",
                            ReplayChat.Side.Enemy => "BattleChatEnemyInk",
                            _ => "Muted"
                        };
                        line.Inlines.Add(prefix);
                        line.Inlines.Add(channelTag);
                        line.Inlines.Add(new Run("   "));
                        var sideTag = new Run($"[{sideLabel}] ") { FontWeight = FontWeights.SemiBold };
                        sideTag.SetResourceReference(TextElement.ForegroundProperty, sideInk);
                        line.Inlines.Add(sideTag);
                        if (ship != null && ship.ShipType != "Unknown")
                        {
                            var glyph = new System.Windows.Shapes.Path { Style = glyphStyle, DataContext = ship,
                                Width = 18, Height = 10, Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(1, 0, 5, 0),
                                ToolTip = T(ClassLabelKey(ship.ShipType)) };
                            string glyphInk = side switch
                            {
                                ReplayChat.Side.Enemy => "BattleChatEnemyInk",
                                ReplayChat.Side.Self or ReplayChat.Side.Ally => message.Source?.InOwnDivision == true
                                    ? "BattleChatDivisionInk" : "BattleChatTeamInk",
                                _ => "ShipMark"
                            };
                            glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, glyphInk);
                            System.Windows.Automation.AutomationProperties.SetName(glyph, (string)glyph.ToolTip);
                            line.Inlines.Add(new InlineUIContainer(glyph) { BaselineAlignment = BaselineAlignment.Center });
                        }
                        var identity = new Run(senderName) { FontWeight = FontWeights.SemiBold };
                        identity.SetResourceReference(TextElement.ForegroundProperty, sideInk);
                        line.Inlines.Add(identity);
                        var messageText = new Run($"  {message.Text}");
                        messageText.SetResourceReference(TextElement.ForegroundProperty, channelInk);
                        if (message.Channel == ReplayChat.Channel.All)
                            messageText.SetResourceReference(TextElement.BackgroundProperty, "BattleChatAllTagBackground");
                        line.Inlines.Add(messageText);
                        transcript.Document.Blocks.Add(line);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FileFormatException)
                {
                    LogUtils.WriteError("Read replay chat", ex);
                    if (!token.IsCancellationRequested) status.Text = T("BattleChatReadFailed");
                }
                finally { if (!token.IsCancellationRequested) open.IsEnabled = true; }
            }

            open.Click += async (_, _) =>
            {
                var chooser = new Microsoft.Win32.OpenFileDialog { Filter = "World of Warships (*.wowsreplay)|*.wowsreplay" };
                if (chooser.ShowDialog(window) == true) await Load(chooser.FileName);
            };
            window.Loaded += async (_, _) => await Load(direct, findMatch: linked == null);
            window.ShowDialog();
        }
    }
}
