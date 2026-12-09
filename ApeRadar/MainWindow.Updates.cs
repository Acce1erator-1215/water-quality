using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
            bool failedInstall = args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal);
            _ = Task.Run(ApplicationUpdate.PruneOldStages);
            if (args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal))
                _ = NotifyUpdate(T("UpdateInstalled"), ApplicationUpdate.Current);
            else if (failedInstall)
                _ = NotifyUpdate(T("UpdateInstallFailed"));

            var timer = new DispatcherTimer
            {
                Interval = failedInstall ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(15)
            };
            timer.Tick += async (_, _) =>
            {
                if (OwnedWindows.Cast<Window>().Any(window => window.IsVisible)) return;
                if (Properties.Settings.Default.AutomaticUpdates)
                {
                    timer.Stop();
                    timer.Interval = await CheckForUpdate() ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(15);
                    if (IsLoaded) timer.Start();
                }
            };
            Closed += (_, _) => timer.Stop();
            timer.Start();
        }

        internal async Task<bool> CheckForUpdate(Window? owner = null)
        {
            if (updateRunning) return true;
            updateRunning = true;
            using var stop = new CancellationTokenSource();
            void CancelOnClose(object? sender, EventArgs args) => stop.Cancel();
            Closed += CancelOnClose;
            UpdateWindow? progress = null;
            try
            {
                if (owner?.IsLoaded == true)
                {
                    progress = new UpdateWindow(owner, stop, activate: true);
                    progress.Show();
                }
                var release = await ApplicationUpdate.Latest(stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if (release == null)
                {
                    progress?.Dismiss();
                    if (owner?.IsLoaded == true)
                        MessageBox.Show(owner, string.Format(T("UpdateCurrent"), ApplicationUpdate.Current), T("UpdateTitle"));
                    return true;
                }

                if (progress == null)
                {
                    progress = new UpdateWindow(this, stop, activate: false);
                    progress.Show();
                }
                var updates = new Progress<UpdateProgress>(status => progress.ShowProgress(release.Version, status));
                await ApplicationUpdate.Prepare(release, updates, stop.Token);
                progress.Dismiss();
                Application.Current.Shutdown();
                return true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return true; }
            catch (Exception ex) when (ApplicationUpdate.Recoverable(ex))
            {
                LogUtils.WriteError("Check or download program update", ex);
                progress?.Dismiss();
                string failure = ex switch
                {
                    UnauthorizedAccessException => T("UpdateInstallFailed"),
                    InvalidDataException => T("UpdatePackageFailed"),
                    HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => T("UpdateServerBusy"),
                    _ => T("UpdateFailed")
                };
                if (owner?.IsLoaded == true)
                    MessageBox.Show(owner, failure, T("UpdateTitle"));
                else if (progress != null && IsLoaded)
                    _ = NotifyUpdate(failure);
                return false;
            }
            finally
            {
                progress?.Dismiss();
                Closed -= CancelOnClose;
                updateRunning = false;
            }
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
