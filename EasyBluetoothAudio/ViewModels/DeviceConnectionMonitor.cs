using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using EasyBluetoothAudio.Messages;
using EasyBluetoothAudio.Models;
using EasyBluetoothAudio.Services.Interfaces;

namespace EasyBluetoothAudio.ViewModels;

internal sealed class DeviceConnectionMonitor(string deviceId, IAudioService audioService, IMessenger messenger) : IDisposable
{
    internal const int PollDelayMs = 10_000;
    private const string ResumeLossReason = "resume-detected-loss";
    private volatile DeviceConnectionMonitorRegistration? _registration;

    internal void Start(CancellationToken operationToken, Func<string, Task> recover)
    {
        Stop();
        var registration = new DeviceConnectionMonitorRegistration(operationToken, recover);
        _registration = registration;
        audioService.ConnectionLost += OnConnectionLost;
        messenger.Register<DeviceConnectionMonitor, SystemResumedMessage>(this,
            static (monitor, message) =>
            {
                _ = monitor.CheckRouteAsync(ResumeLossReason);
            });
        _ = PollAsync(registration);
    }

    internal void Stop()
    {
        var registration = _registration;
        _registration = null;
        if (registration != null)
        {
            audioService.ConnectionLost -= OnConnectionLost;
            messenger.Unregister<SystemResumedMessage>(this);
            registration.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
    }

    private async Task PollAsync(DeviceConnectionMonitorRegistration registration)
    {
        var token = registration.CancellationToken;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(PollDelayMs, token);
                await CheckRouteAsync("monitor-detected-loss", registration);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private void OnConnectionLost(object? sender, DeviceConnectionLostEventArgs args)
    {
        if (string.Equals(args.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            _ = CheckRouteAsync("service-connection-lost");
        }
    }

    private async Task CheckRouteAsync(string reason, DeviceConnectionMonitorRegistration? registration = null)
    {
        registration ??= _registration;
        if (registration == null || registration.CancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var isOpen = await audioService.IsBluetoothDeviceConnectedAsync(deviceId);
            if (registration.CancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (reason == ResumeLossReason)
            {
                Trace.WriteLine($"[BluetoothAudio] stage=resume, routeOpen={isOpen}");
            }

            if (!isOpen)
            {
                await registration.Recover(reason);
            }
        }
        catch (OperationCanceledException) when (registration.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[Monitor:{deviceId}] {exception.Message}");
        }
    }
}
