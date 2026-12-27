using ICSharpCode.SharpZipLib.BZip2;

namespace ArchivalSupport;

public class TarBzip2Compressor : BaseCompressor
{
    protected override async Task CompressAsync(Stream output, Func<Stream, Task> writeTar)
    {
        using var compressed = new BZip2OutputStream(output);
        await writeTar(compressed);
    }
}
