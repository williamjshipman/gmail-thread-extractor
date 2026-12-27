using MailKit;
using Moq;

namespace ArchivalSupport.Tests;

public class ArchivePublicationTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("archive-tests-");

    public void Dispose() => directory.Delete(recursive: true);

    private static ICompressor CreateCompressor(string format) => format switch
    {
        "gz" => new TarGzipCompressor(),
        "bz2" => new TarBzip2Compressor(),
        "lzma" => new LZMACompressor(),
        "xz" => new TarXzCompressor(),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static IMessageSummary Summary(uint uid, string title)
    {
        var summary = new Mock<IMessageSummary>();
        summary.SetupGet(m => m.UniqueId).Returns(new UniqueId(uid));
        summary.SetupGet(m => m.Envelope).Returns(new Envelope { Subject = title });
        return summary.Object;
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("lzma")]
    [InlineData("xz")]
    public async Task FailedDownload_LeavesNoArchiveOrStagingFile(string format)
    {
        var path = Path.Combine(directory.FullName, $"out.tar.{format}");
        var threads = new Dictionary<ulong, List<IMessageSummary>>
        {
            [81] = [Summary(11, "Original subject"), Summary(12, "Re: missing attachment")]
        };
        var cause = new IOException("Server disconnected");
        var compressor = CreateCompressor(format);
        Task<MessageBlob> Fetch(IMessageSummary summary) => summary.UniqueId.Id == 11
            ? Task.FromResult(new MessageBlob("11", [1, 2], "Original subject", "", "", DateTime.UtcNow))
            : Task.FromException<MessageBlob>(cause);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            compressor.CompressStreaming(path, threads, Fetch));

        Assert.Empty(directory.GetFileSystemInfos());
        Assert.Same(cause, error.InnerException);
        Assert.Contains("Original subject", error.Message);
        Assert.Contains("Re: missing attachment", error.Message);
        Assert.Contains("UID 12", error.Message);
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("lzma")]
    [InlineData("xz")]
    public async Task InterruptedWrite_PreservesExistingArchiveAndOriginalFailure(string format)
    {
        var path = Path.Combine(directory.FullName, $"out.tar.{format}");
        await File.WriteAllTextAsync(path, "old archive");
        var cause = new IOException("Source read failed");
        var message = new MessageBlob("42", async stream =>
        {
            await stream.WriteAsync(new byte[] { 1 });
            throw cause;
        }, 128, "Invoice", "", "", DateTime.UtcNow);
        var threads = new Dictionary<ulong, List<MessageBlob>> { [554] = [message] };

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            CreateCompressor(format).Compress(path, threads));

        Assert.Same(cause, error.InnerException);
        Assert.Contains("Invoice", error.Message);
        Assert.Contains("UID 42", error.Message);
        Assert.Equal("old archive", await File.ReadAllTextAsync(path));
        Assert.Single(directory.GetFileSystemInfos());
    }

    [Fact]
    public async Task FailureInLaterThread_DiscardsEarlierThreadAndReportsTheRightTitle()
    {
        var path = Path.Combine(directory.FullName, "out.tar.gz");
        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            [8] = [new MessageBlob("21", [1], "Earlier thread", "", "", DateTime.UtcNow)],
            [9] =
            [
                new MessageBlob("22", [2], "", "", "", DateTime.UtcNow),
                new MessageBlob("23", _ => Task.CompletedTask, -1, "Budget review", "", "", DateTime.UtcNow)
            ]
        };

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            new TarGzipCompressor().Compress(path, threads));

        Assert.Contains("thread \"Budget review\" (ID 9)", error.Message);
        Assert.Contains("UID 23", error.Message);
        Assert.Contains("size", error.Message);
        Assert.Empty(directory.GetFileSystemInfos());
    }

    [Fact]
    public async Task ShortWrite_FailsWhileClosingEntryAndDoesNotPublish()
    {
        var path = Path.Combine(directory.FullName, "out.tar.gz");
        var message = new MessageBlob("17", _ => Task.CompletedTask, 100, "Receipt", "", "", DateTime.UtcNow);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            new TarGzipCompressor().Compress(path, new() { [12] = [message] }));

        Assert.Contains("Receipt", error.Message);
        Assert.Contains("UID 17", error.Message);
        Assert.Empty(directory.GetFileSystemInfos());
    }

    [Fact]
    public async Task SuccessfulRun_ReplacesExistingArchiveOnlyAfterWritingAllMessages()
    {
        var path = Path.Combine(directory.FullName, "out.tar.gz");
        await File.WriteAllTextAsync(path, "old archive");
        var message = new MessageBlob("22", async stream =>
        {
            Assert.Equal("old archive", await File.ReadAllTextAsync(path));
            await stream.WriteAsync(new byte[] { 1 });
        }, 1, "Success", "", "", DateTime.UtcNow);

        await new TarGzipCompressor().Compress(path, new() { [12] = [message] });

        Assert.Single(directory.GetFileSystemInfos());
        Assert.Equal(new byte[] { 0x1f, 0x8b }, (await File.ReadAllBytesAsync(path))[..2]);
    }
}
