using SevenZip;

namespace ArchivalSupport;

/// <summary>
/// Provides functionality to compress email threads using the LZMA algorithm.
/// Inherits from <see cref="BaseCompressor"/> and uses SevenZip LZMA encoder to
/// compress tar-archived email threads for efficient storage.
/// </summary>
public class LZMACompressor : BaseCompressor
{
    /// <summary>
    /// The LZMA algorithm identifier.
    /// </summary>
    private const int LZMA_ALGORITHM = 2; // LZMA algorithm

    /// <summary>
    /// The dictionary size for LZMA compression (64 MB).
    /// </summary>
    private const int LZMA_DICTIONARY_SIZE = 64 * 1024 * 1024;

    /// <summary>
    /// The number of fast bytes used by the LZMA encoder (128).
    /// </summary>
    private const int LZMA_FAST_BYTES = 128; // Set fast bytes to 128 - improves compression

    /// <summary>
    /// The match finder algorithm used by LZMA ("BT4").
    /// </summary>
    private const string LZMA_MATCH_FINDER = "BT4"; // Use the "bt4" match finder

    /// <summary>
    /// The LZMA encoder instance.
    /// </summary>
    private readonly SevenZip.Compression.LZMA.Encoder encoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="LZMACompressor"/> class and sets up encoder properties.
    /// </summary>
    public LZMACompressor()
    {
        encoder = new SevenZip.Compression.LZMA.Encoder();
        encoder.SetCoderProperties(
            [
                CoderPropID.Algorithm,
                CoderPropID.DictionarySize,
                CoderPropID.NumFastBytes,
                CoderPropID.MatchFinder
            ],
            [
                LZMA_ALGORITHM,
                LZMA_DICTIONARY_SIZE,
                LZMA_FAST_BYTES,
                LZMA_MATCH_FINDER
            ]);
    }

    protected override Task CompressAsync(Stream output, Func<Stream, Task> writeTar) =>
        WithTemporaryTarAsync(writeTar, input =>
        {
            encoder.WriteCoderProperties(output);
            // The LZMA header stores the uncompressed length in little-endian order.
            using (var header = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                header.Write(input.Length);
            }

            encoder.Code(input, output, input.Length, -1, null);
            return Task.CompletedTask;
        });
}
