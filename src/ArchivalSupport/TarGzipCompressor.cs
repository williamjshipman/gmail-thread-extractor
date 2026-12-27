using ICSharpCode.SharpZipLib.GZip;

namespace ArchivalSupport;

public class TarGzipCompressor : BaseCompressor
{
    protected override async Task CompressAsync(Stream output, Func<Stream, Task> writeTar)
    {
        using var compressed = new GZipOutputStream(output);
        compressed.SetLevel(9);
        await writeTar(compressed);
    }
}
