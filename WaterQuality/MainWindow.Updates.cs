using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WaterQuality.Utils;

namespace WaterQuality
{
    partial class MainWindow
    {
        private bool updateRunning;
        private bool failedInstall;
        private Version? announcedVersion;
        private readonly DispatcherTimer updateChecks = new() { Interval = TimeSpan.FromHours(1) };
        private readonly DispatcherTimer installCountdown = new() { Interval = TimeSpan.FromSeconds(1) };
        private int secondsToInstall;

        private void StartUpdateChecks()
        {
            string[] args = Environment.GetCommandLineArgs();
            failedInstall = args.Contains(ApplicationUpdate.FailedArgument, StringComparer.Ordinal);
            if (args.Contains(ApplicationUpdate.InstalledArgument, StringComparer.Ordinal))
                _ = NotifyUpdate(T("UpdateInstalled"), ApplicationUpdate.Current);
            else if (failedInstall)
                _ = NotifyUpdate(T("UpdateInstallFailed"));

            // Let WPF finish the first render before loading the updater and starting TLS.
            updateChecks.Interval = TimeSpan.FromSeconds(2);
            updateChecks.Tick += (_, _) =>
            {
                if (updateChecks.Interval != TimeSpan.FromHours(1))
                {
                    updateChecks.Interval = TimeSpan.FromHours(1);
                    _ = Task.Run(ApplicationUpdate.PruneOldStages);
                }
                _ = CheckForUpdate();
            };
            installCountdown.Tick += (_, _) =>
            {
                if (!Properties.Settings.Default.AutomaticUpdates)
                {
                    installCountdown.Stop();
                    UpdateNoticeText.Text = string.Format(T("UpdateAvailable"), announcedVersion);
                    return;
                }
                // Give the user a full minute in the foreground to defer a restart.
                if (!IsActive || OwnedWindows.Cast<Window>().Any(window => window.IsVisible)) return;
                if (--secondsToInstall <= 0)
                {
                    installCountdown.Stop();
                    _ = CheckForUpdate(this);
                }
                else UpdateNoticeText.Text = string.Format(T("UpdateSoon"), announcedVersion, secondsToInstall);
            };
            Closed += (_, _) =>
            {
                updateChecks.Stop();
                installCountdown.Stop();
            };
            updateChecks.Start();
        }

        private void OfferUpdate(Version version)
        {
            if (announcedVersion != null && announcedVersion >= version) return;
            announcedVersion = version;
            installCountdown.Stop();
            string message = string.Format(T("UpdateAvailable"), version);
            if (Properties.Settings.Default.AutomaticUpdates && !failedInstall)
            {
                secondsToInstall = 60;
                message = string.Format(T("UpdateSoon"), version, secondsToInstall);
                installCountdown.Start();
            }
            UpdateNoticeText.Text = message;
            UpdateNotice.Visibility = Visibility.Visible;
            _ = NotifyUpdate(message);
        }

        private void UpdateLater_Click(object sender, RoutedEventArgs e)
        {
            installCountdown.Stop();
            UpdateNotice.Visibility = Visibility.Collapsed;
        }

        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            installCountdown.Stop();
            await CheckForUpdate(this);
        }

        internal async Task<bool> CheckForUpdate(Window? owner = null)
        {
            if (updateRunning) return true;
            updateRunning = true;
            if (owner != null) installCountdown.Stop();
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
                    installCountdown.Stop();
                    UpdateNotice.Visibility = Visibility.Collapsed;
                    progress?.Dismiss();
                    if (owner?.IsLoaded == true)
                        MessageBox.Show(owner, string.Format(T("UpdateCurrent"), ApplicationUpdate.Current), T("UpdateTitle"));
                    return true;
                }

                if (owner == null)
                {
                    OfferUpdate(release.Version);
                    return true;
                }
                if (progress == null || !owner.IsLoaded) return false;
                UpdateNotice.Visibility = Visibility.Collapsed;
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
                Text = T("WindowTitleWaterQuality"),
                Visible = true
            };
            icon.ShowBalloonTip(6000, T("WindowTitleWaterQuality"), version != null ? string.Format(message, version) : message,
                System.Windows.Forms.ToolTipIcon.Info);
            await Task.Delay(TimeSpan.FromSeconds(7));
        }
    }
}
