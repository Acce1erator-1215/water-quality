using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ApeRadar.Models;
using ApeRadar.Utils;

namespace ApeRadar
{
    partial class MainWindow
    {
        private void BattleChat_Click(object sender, RoutedEventArgs e)
        {
            var archived = activeArchive;
            var battle = DataContext as Battlefield;
            string? direct = archived?.LookupPath ?? (archived == null ? lastOpenedBattle : null);
            if (!string.Equals(Path.GetExtension(direct), ".wowsreplay", StringComparison.OrdinalIgnoreCase)) direct = null;
            string? owner = archived?.PlayerName ?? battle?.Allies.FirstOrDefault(player => player.Relation == "0")?.Name;
            DateTime? start = archived != null ? HistoryResults.Timestamp(archived.Stamp) : battle?.BattleStartTime.LocalDateTime;
            string gamePath = Properties.Settings.Default.GamePath;
            var window = new Window { Title = T("BattleChat"), Owner = this, Width = Math.Min(880, Math.Max(600, ActualWidth)),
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
                    var shipNames = new Dictionary<string, string>();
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
                        if (message.Source is { ShipId.Length: > 0 } source)
                        {
                            if (!shipNames.TryGetValue(source.ShipId, out var shipName))
                                shipName = shipNames[source.ShipId] = ShipInfoUtils.GetShipNameByID(source.ShipId, shipLanguage);
                            senderName = $"{shipName} · {senderName}";
                        }
                        var time = TimeSpan.FromSeconds(message.Seconds);
                        var line = new Paragraph { Margin = new Thickness(0, 0, 0, 5) };
                        var prefix = new Run($"{(int)time.TotalMinutes:00}:{time.Seconds:00}   [{channel}]   ");
                        prefix.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                        var identity = new Run($"[{sideLabel}] {senderName}") { FontWeight = FontWeights.SemiBold };
                        identity.SetResourceReference(TextElement.ForegroundProperty, side switch
                        {
                            ReplayChat.Side.Self or ReplayChat.Side.Ally => "AnalysisAllyInk",
                            ReplayChat.Side.Enemy => "AnalysisEnemyInk",
                            _ => "Muted"
                        });
                        line.Inlines.Add(prefix);
                        line.Inlines.Add(identity);
                        line.Inlines.Add(new Run($"  {message.Text}"));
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
            window.Loaded += async (_, _) => await Load(direct, findMatch: true);
            window.ShowDialog();
        }
    }
}
