using System;
using System.Threading;
using System.Windows;
using WaterQuality.Utils;

namespace WaterQuality
{
    internal partial class UpdateWindow : Window
    {
        private readonly CancellationTokenSource stop;
        private bool finished;
        private bool closed;

        internal UpdateWindow(Window owner, CancellationTokenSource stop, bool activate)
        {
            InitializeComponent();
            Owner = owner;
            ShowActivated = activate;
            this.stop = stop;
            SourceInitialized += (_, _) => App.ThemeCaption(this);
            Closed += (_, _) =>
            {
                closed = true;
                if (!finished) stop.Cancel();
            };
        }

        internal void ShowProgress(Version version, UpdateProgress progress)
        {
            if (closed || stop.IsCancellationRequested) return;
            StageText.Text = progress.Phase switch
            {
                UpdatePhase.Download => string.Format(Text("UpdateDownloading"), version),
                UpdatePhase.Parallel => Text("UpdateParallelDownloading"),
                UpdatePhase.Retry => string.Format(Text("UpdateRetrying"), progress.Attempt),
                UpdatePhase.Resume => Text("UpdateResuming"),
                UpdatePhase.Verify => Text("UpdateVerifying"),
                _ => Text("UpdatePreparing")
            };
            DownloadBar.IsIndeterminate = progress.Total == 0;
            if (progress.Total > 0)
            {
                double fraction = (double)progress.Received / progress.Total;
                DownloadBar.Value = 100 * fraction;
                DownloadAmount.Text = $"{fraction:0.0%} · {progress.Received / 1_000_000.0:0.0} / {progress.Total / 1_000_000.0:0.0} MB";
            }
            else DownloadAmount.Text = "";
            DownloadSpeed.Text = progress.Phase is not (UpdatePhase.Download or UpdatePhase.Parallel) ? "" : progress.BytesPerSecond switch
            {
                >= 1_000_000 => $"{progress.BytesPerSecond / 1_000_000:0.0} MB/s",
                > 0 => $"{progress.BytesPerSecond / 1_000:0.0} KB/s",
                _ => "—"
            };
        }

        internal void Dismiss()
        {
            finished = true;
            if (!closed) Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private string Text(string key) => (string)FindResource(key);
    }
}
