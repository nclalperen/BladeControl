using BladeControl.Razer;

namespace BladeControl.Hardware.Windows;

public sealed class WindowsRazerClientSession : IDisposable
{
    private readonly LimitedExchanges _transport;

    private WindowsRazerClientSession(LimitedExchanges transport)
    {
        _transport = transport;
        Client = new RazerClient(transport);
    }

    public RazerClient Client { get; }

    public RazerDeviceInfo DeviceInfo => _transport.DeviceInfo;

    public static WindowsRazerClientSession Open()
    {
        WindowsRazerHidTransport transport = WindowsRazerHidTransport.Open();
        try
        {
            return new WindowsRazerClientSession(
                new LimitedExchanges(transport, new WindowsCallCutter()));
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    /// <summary>Does not wait for an exchange that has not come back.</summary>
    public void Dispose() => _transport.Dispose();
}
