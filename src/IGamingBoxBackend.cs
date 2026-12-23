namespace HyperFluent.XiaomiGamingBox;

internal interface IGamingBoxBackend
{
    Task<int> ReadPerformanceModeAsync(CancellationToken cancellationToken);
    Task RequestPerformanceModeAsync(int mode, CancellationToken cancellationToken);
    Task<int> ReadGraphicModeAsync(CancellationToken cancellationToken);
    Task RequestGraphicModeAsync(int mode, CancellationToken cancellationToken);
    Task<int> ReadDiscreteGpuStatusAsync(CancellationToken cancellationToken);
}
