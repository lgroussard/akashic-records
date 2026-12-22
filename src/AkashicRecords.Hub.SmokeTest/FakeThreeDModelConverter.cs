using AkashicRecords.Hub;

namespace AkashicRecords.Hub.SmokeTest;

public sealed class FakeThreeDModelConverter(byte[] output) : IThreeDModelConverter
{
    public Task ConvertAsync(string sourcePath, string targetPath, CancellationToken cancellationToken) =>
        File.WriteAllBytesAsync(targetPath, output, cancellationToken);
}
