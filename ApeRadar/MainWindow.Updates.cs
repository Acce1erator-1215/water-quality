using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ApeRadar.Utils;

namespace ApeRadar
{
    partial class MainWindow
    {
        private bool updateRunning;

        private void StartUpdateChecks()
        {
            string[] args = Environment.GetCommandLineArgs();
            _ = Task.Run(ApplicationUpdate.PruneOldStages);
            if (args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal))
                _ = NotifyUpdate(T("UpdateInstalled"), ApplicationUpdate.Current);
            else if (args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal))
                _ = NotifyUpdate(T("UpdateFailed"));

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += async (_, _) =>
            {
                if (OwnedWindows.Cast<Window>().Any(window => window.IsVisible)) return;
                timer.Interval = TimeSpan.FromHours(3);
                if (Properties.Settings.Default.AutomaticUpdates)
                    await CheckForUpdate();
            };
            Closed += (_, _) => timer.Stop();
            timer.Start();
        }

        internal async Task CheckForUpdate(Window? owner = null)
        {
            if (updateRunning) return;
            updateRunning = true;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
                var release = await ApplicationUpdate.Latest(timeout.Token);
                if (release == null)
                {
                    if (owner?.IsLoaded == true)
                        MessageBox.Show(owner, string.Format(T("UpdateCurrent"), ApplicationUpdate.Current), T("UpdateTitle"));
                    return;
                }

                _ = NotifyUpdate(T("UpdateDownloading"), release.Version);
                await ApplicationUpdate.Prepare(release, timeout.Token);
                Application.Current.Shutdown();
            }
            catch (Exception ex) when (ApplicationUpdate.Recoverable(ex))
            {
                LogUtils.WriteError("Check or download program update", ex);
                if (owner?.IsLoaded == true)
                    MessageBox.Show(owner, T("UpdateFailed"), T("UpdateTitle"));
            }
            finally { updateRunning = false; }
        }

        private async Task NotifyUpdate(string message, Version? version = null)
        {
            using var icon = new System.Windows.Forms.NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Information,
                Text = "水質檢測器",
                Visible = true
            };
            icon.ShowBalloonTip(6000, "水質檢測器", version != null ? string.Format(message, version) : message,
                System.Windows.Forms.ToolTipIcon.Info);
            await Task.Delay(TimeSpan.FromSeconds(7));
        }
    }
}
