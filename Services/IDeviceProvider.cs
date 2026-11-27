using ShowAllBatteries.Models;

namespace ShowAllBatteries.Services;

public interface IDeviceProvider : IDisposable
{
    Task<IReadOnlyList<DeviceInfo>> PollDevicesAsync(CancellationToken cancellationToken);
}
