using Avalonia.Threading;
using ScrcpySeamless.Core.Adb;

namespace ScrcpySeamless.Desktop.Presentation;

public sealed partial class DevicesViewModel
{
    private sealed record UsbWatch(DeviceSessionViewModel Entry, SavedProfileChoice Profile,
        string Revision, string Serial)
    {
        public bool SawRemoval { get; set; }
    }

    private UsbWatch? usbWatch;
    private DispatcherTimer? watchTimer;
    private CancellationTokenSource? activeProbe;

    public bool ShowWatchUsb => WatchUsb || CurrentUsbTarget() is not null;
    public string WatchUsbLabel => usbWatch is { } watch
        ? $"{text.Get("devices.live.watchingUsb")} · {watch.Profile.Label}"
        : text.Get("devices.live.watchUsb");

    public bool WatchUsb
    {
        get => usbWatch is not null;
        set
        {
            if (value == WatchUsb)
            {
                return;
            }

            usbWatch = value ? CurrentUsbTarget() : null;

            if (usbWatch is not null)
            {
                watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                watchTimer.Tick += (_, _) => _ = CheckWatchedUsbAsync();
                watchTimer.Start();
            }
            else
            {
                watchTimer?.Stop();
                watchTimer = null;
                activeProbe?.Cancel();
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(WatchUsbLabel));
            OnPropertyChanged(nameof(ShowWatchUsb));
        }
    }

    private bool CanWatchUsb => IsLiveEnabled && !IsWirelessSetupOpen && !IsPairing && !IsConnecting &&
        DiscoveryState is not (LiveDiscoveryState.Error or LiveDiscoveryState.Cancelled) &&
        LaunchTools?.HasSelection != true &&
        SessionActions is { IsShuttingDown: false, HasOwnedSession: false,
            Configuration: { IsDirty: false, IsBusy: false, HasPendingProfileEdit: false, RequiresReload: false } };

    private UsbWatch? CurrentUsbTarget()
    {
        if (!CanWatchUsb || SelectedObservedDevice is not { } target ||
            SessionActions is not { SelectedLaunchProfile: { } profile, Configuration.Revision: { } revision } entry ||
            UniqueUsbProfile(target) != profile || !entry.MirrorAction.Enabled)
        {
            return null;
        }

        return new(entry, profile, revision, target.Serial);
    }

    private void RefreshUsbWatch()
    {
        if (usbWatch is { } watch && (!CanWatchUsb || SessionActions != watch.Entry ||
            watch.Entry.SelectedLaunchProfile != watch.Profile || watch.Entry.Configuration.Revision != watch.Revision ||
            SelectedDeviceChoice is { } chosen && (chosen.Device.Serial != watch.Serial ||
                chosen.Device.TransportKind != AdbTransportKind.Usb)))
        {
            WatchUsb = false;
        }

        OnPropertyChanged(nameof(ShowWatchUsb));
    }

    // Poll only the device list. A changed USB presence triggers a normal, generation-checked refresh.
    internal Task CheckWatchedUsbAsync()
    {
        RefreshUsbWatch();

        return usbWatch is { } watch && CanRefresh && activeProbe is null
            ? TrackAdbOperation(() => ProbeUsbAsync(watch)) : Task.CompletedTask;
    }

    private async Task ProbeUsbAsync(UsbWatch watch)
    {
        using CancellationTokenSource probe = new();
        activeProbe = probe;
        long generation = discoveryGeneration;

        try
        {
            await discoveryGate.WaitAsync(probe.Token);
            AdbResult<IReadOnlyList<AdbDevice>> result;

            try
            {
                result = await discovery!.GetDevicesAsync(probe.Token);
            }
            finally
            {
                discoveryGate.Release();
            }

            if (!ReferenceEquals(usbWatch, watch) || generation != discoveryGeneration || !CanRefresh)
            {
                return;
            }

            if (result is not { IsSuccess: true, Value: { } devices })
            {
                PublishDiscoveryFailure(generation);
                return;
            }

            bool present = devices.Any(row => row.Serial == watch.Serial);
            bool ready = devices.Any(row => row.Serial == watch.Serial && IsReadyUsb(row));

            if (watch.SawRemoval ? ready : !present)
            {
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            // Disarmed while the command was in flight.
        }
        catch (Exception)
        {
            if (ReferenceEquals(watch, usbWatch))
            {
                PublishDiscoveryFailure(generation);
            }
        }
        finally
        {
            activeProbe = null;
        }
    }

    private void ObserveUsbArrival()
    {
        RefreshUsbWatch();

        if (usbWatch is not { } watch || IsObservationStale)
        {
            return;
        }

        var rows = ObservedDevices.Where(row => row.Device.Serial == watch.Serial).ToArray();

        if (rows.Length == 0)
        {
            watch.SawRemoval = true;
            return;
        }

        if (rows.Length != 1 || rows[0].Device.TransportKind != AdbTransportKind.Usb)
        {
            WatchUsb = false;
            return;
        }

        if (!watch.SawRemoval || !IsReadyUsb(rows[0].Device))
        {
            return;
        }

        WatchUsb = false;
        SelectedDeviceChoice = rows[0];

        if (CurrentUsbTarget() is { } target && target.Entry == watch.Entry &&
            target.Profile == watch.Profile && target.Revision == watch.Revision && target.Serial == watch.Serial)
        {
            _ = watch.Entry.MirrorAsync();
        }
    }
}
