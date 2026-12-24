using System.Diagnostics;
using System.Globalization;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Observes one real parser child for the survival assertions: the pid captured as soon as the runner announces it,
/// the child's peak resident memory while observable (Linux <c>/proc/&lt;pid&gt;/status</c> <c>VmHWM</c>), and whether
/// the pid is gone after the run returns.
/// </summary>
internal sealed class HostileChildObservation : IAsyncDisposable
{
    private readonly string _marker;
    private readonly object _gate = new();
    private CancellationTokenSource? _stop;
    private Task? _poller;
    private long _peakRssBytes;
    private int _samples;

    internal HostileChildObservation(string marker) => _marker = marker;

    internal int? Pid { get; private set; }

    internal long PeakRssBytes
    {
        get
        {
            lock (_gate)
            {
                return _peakRssBytes;
            }
        }
    }

    internal int Samples
    {
        get
        {
            lock (_gate)
            {
                return _samples;
            }
        }
    }

    internal string Source { get; } =
        OperatingSystem.IsLinux() && Directory.Exists("/proc") ? "proc-vmhwm" : "not-observable";

    /// <summary>Finds the child that was just started and begins sampling its peak RSS when observable.</summary>
    /// <param name="childStarted">The runner hook that announces the started child.</param>
    internal void Capture()
    {
        var pid = LocateChild(_marker);
        Pid = pid;
        if (Source != "proc-vmhwm")
        {
            return;
        }

        if (TryReadPeak(pid, out var first))
        {
            RecordPeak(first);
        }

        _stop = new CancellationTokenSource();
        _poller = PollAsync(pid, _stop.Token);
    }

    /// <summary>True while the observed child pid is still present.</summary>
    internal bool IsAlive()
    {
        if (Pid is not { } pid)
        {
            return false;
        }

        if (OperatingSystem.IsLinux() && Directory.Exists("/proc"))
        {
            return File.Exists($"/proc/{pid}/stat");
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_stop is null)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_poller is not null)
        {
#pragma warning disable VSTHRD003 // This class starts the poller itself; disposal only drains it.
            await _poller.ConfigureAwait(false);
#pragma warning restore VSTHRD003
        }

        _stop.Dispose();
    }

    private async Task PollAsync(int pid, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!TryReadPeak(pid, out var peak))
            {
                return;
            }

            RecordPeak(peak);
            try
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void RecordPeak(long peak)
    {
        lock (_gate)
        {
            if (peak > _peakRssBytes)
            {
                _peakRssBytes = peak;
            }

            _samples++;
        }
    }

    private static bool TryReadPeak(int pid, out long peakBytes)
    {
        peakBytes = 0;
        var statusPath = $"/proc/{pid}/status";
        if (!File.Exists(statusPath))
        {
            return false;
        }

        try
        {
            foreach (var line in File.ReadLines(statusPath))
            {
                if (!line.StartsWith("VmHWM:", StringComparison.Ordinal))
                {
                    continue;
                }

                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2
                    && long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kib))
                {
                    peakBytes = kib * 1024;
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static int LocateChild(string marker)
    {
        var self = Environment.ProcessId;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var pid = OperatingSystem.IsLinux() && Directory.Exists("/proc")
                ? LocateLinuxChild(self, marker)
                : LocatePsChild(self, marker);

            if (pid is not null)
            {
                return pid.Value;
            }

            Thread.Sleep(2);
        }

        throw new InvalidOperationException(
            $"the parser child carrying '{marker}' was not found under pid {self}");
    }

    private static int? LocateLinuxChild(int self, string marker)
    {
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            try
            {
                var command = File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ');
                if (!command.Contains(marker, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var line in File.ReadLines($"/proc/{pid}/status"))
                {
                    if (line.StartsWith("PPid:", StringComparison.Ordinal))
                    {
                        var parent = line["PPid:".Length..].Trim();
                        if (parent == self.ToString(CultureInfo.InvariantCulture))
                        {
                            return pid;
                        }

                        break;
                    }
                }
            }
            catch (IOException)
            {
                // The process exited while scanned; another pid or a later attempt finds it.
            }
            catch (UnauthorizedAccessException)
            {
                // Not ours; skip it.
            }
        }

        return null;
    }

    private static int? LocatePsChild(int self, string marker)
    {
        using var process = Process.Start(new ProcessStartInfo("ps", "-axww -o pid=,ppid=,command=")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        });
        if (process is null)
        {
            return null;
        }

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            return null;
        }

        var selfText = self.ToString(CultureInfo.InvariantCulture);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 3
                && fields[1] == selfText
                && fields[2].Contains(marker, StringComparison.Ordinal))
            {
                return int.Parse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture);
            }
        }

        return null;
    }
}
