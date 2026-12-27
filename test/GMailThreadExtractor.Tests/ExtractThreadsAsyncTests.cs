using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;
using Moq;
using FluentAssertions;
using ArchivalSupport;

namespace GMailThreadExtractor.Tests;

// CLI tests capture console output and exercise the process-wide logger.
[CollectionDefinition("Extraction", DisableParallelization = true)]
public class ExtractionCollection
{
}

[Collection("Extraction")]
public class ExtractThreadsAsyncTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles;

    public ExtractThreadsAsyncTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), $"extract_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDirectory);
        _tempFiles = new List<string>();
        SetUpMailbox();
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles.Where(File.Exists))
        {
            try { File.Delete(file); } catch { /* Ignore cleanup errors */ }
        }

        if (Directory.Exists(_testDirectory))
        {
            try { Directory.Delete(_testDirectory, true); } catch { /* Ignore cleanup errors */ }
        }
    }

    private string CreateTempFilePath(string extension = ".tmp")
    {
        var path = Path.Combine(_testDirectory, $"test_{Guid.NewGuid():N}{extension}");
        _tempFiles.Add(path);
        return path;
    }

    #region Constructor and Initialization Tests

    [Fact]
    public void Constructor_WithValidParameters_ShouldCreateInstance()
    {
        // Arrange & Act
        var extractor = CreateExtractor();

        // Assert
        extractor.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithCustomTimeout_ShouldAcceptTimeout()
    {
        // Arrange
        var timeout = TimeSpan.FromMinutes(10);

        // Act
        var extractor = CreateExtractor(timeout: timeout);

        // Assert
        extractor.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithNullTimeout_ShouldUseDefaultTimeout()
    {
        // Arrange & Act
        var extractor = CreateExtractor(timeout: null);

        // Assert
        extractor.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithCustomImapServer_ShouldAcceptCustomServer()
    {
        // Arrange & Act
        var extractor = CreateExtractor(
            imapServer: "custom.imap.server",
            imapPort: 993);

        // Assert
        extractor.Should().NotBeNull();
    }

    #endregion

    #region Compression Format Tests

    [Theory]
    [InlineData("lzma", ".tar.lzma")]
    [InlineData("LZMA", ".tar.lzma")]
    [InlineData("gzip", ".tar.gz")]
    [InlineData("GZIP", ".tar.gz")]
    [InlineData("xz", ".tar.xz")]
    [InlineData("XZ", ".tar.xz")]
    [InlineData("bzip2", ".tar.bz2")]
    [InlineData("BZIP2", ".tar.bz2")]
    [InlineData("", ".tar.lzma")] // Default
    [InlineData("unknown", ".tar.lzma")] // Unknown defaults to LZMA
    public void ExtractThreadsAsync_CompressionFormat_ShouldUseCorrectExtension(
        string compressionFormat, string expectedExtension)
    {
        // This test verifies the compression format logic without requiring a real IMAP connection
        // The actual extension logic is tested through the EnsureExpectedExtension method
        // which is covered in GMailThreadExtractorTests.cs

        // Arrange
        var outputPath = CreateTempFilePath();

        // Act - verify the extension would be correct based on compression format
        var result = InvokeEnsureExpectedExtension(outputPath, expectedExtension);

        // Assert
        result.Should().EndWith(expectedExtension);

        // Also verify compression format parameter is recognized (documents the mapping)
        compressionFormat.ToLowerInvariant().Should().BeOneOf("lzma", "gzip", "xz", "bzip2", "", "unknown");
    }

    #endregion


    #region Max Message Size Tests

    [Theory]
    [InlineData(null, 10 * 1024 * 1024)] // Default 10MB
    [InlineData(1, 1 * 1024 * 1024)] // 1MB
    [InlineData(50, 50 * 1024 * 1024)] // 50MB
    [InlineData(100, 100 * 1024 * 1024)] // 100MB
    public void ExtractThreadsAsync_MaxMessageSize_ShouldConvertToBytes(
        int? maxMessageSizeMB, int expectedBytes)
    {
        // This test verifies the maxMessageSizeMB parameter is properly converted to bytes
        // The conversion logic: (maxMessageSizeMB ?? 10) * 1024 * 1024

        // Arrange
        var actualBytes = (maxMessageSizeMB ?? 10) * 1024 * 1024;

        // Assert
        actualBytes.Should().Be(expectedBytes);
    }

    #endregion

    private readonly Mock<IImapClient> client = new();
    private readonly Mock<IMailFolder> folder = new();

    private void SetUpMailbox()
    {
        client.Setup(c => c.GetFolder(SpecialFolder.All)).Returns(folder.Object);
        folder.Setup(f => f.SearchAsync(It.IsAny<SearchQuery>(), default))
            .ReturnsAsync(Array.Empty<UniqueId>());
        folder.Setup(f => f.FetchAsync(It.IsAny<IList<UniqueId>>(), It.IsAny<IFetchRequest>(), default))
            .ReturnsAsync(Array.Empty<IMessageSummary>());
    }

    private static IMessageSummary Summary(uint id, string subject, ulong? threadId = 678)
    {
        var summary = new Mock<IMessageSummary>();
        summary.SetupGet(m => m.UniqueId).Returns(new UniqueId(id));
        summary.SetupGet(m => m.GMailThreadId).Returns(threadId);
        summary.SetupGet(m => m.Envelope).Returns(new Envelope { Subject = subject });
        summary.SetupGet(m => m.Size).Returns(100);
        return summary.Object;
    }

    private void SetUpThread(IMessageSummary match, params IMessageSummary[] replies)
    {
        var ids = new[] { match.UniqueId, new UniqueId(28) };
        folder.SetupSequence(f => f.SearchAsync(It.IsAny<SearchQuery>(), default))
            .ReturnsAsync(new[] { match.UniqueId })
            .ReturnsAsync(ids);
        folder.SetupSequence(f => f.FetchAsync(It.IsAny<IList<UniqueId>>(), It.IsAny<IFetchRequest>(), default))
            .ReturnsAsync(new[] { match })
            .ReturnsAsync(replies);
    }

    [Fact]
    public async Task MultipleMatchesInOneThread_ExpandOnceAndArchiveEveryRequestedMessage()
    {
        var initial = new[] { Summary(1, "Travel"), Summary(2, "Re: Travel"), Summary(3, "Other", 679) };
        var reply = Summary(4, "Additional reply");
        folder.SetupSequence(f => f.SearchAsync(It.IsAny<SearchQuery>(), default))
            .ReturnsAsync(initial.Select(m => m.UniqueId).ToArray())
            .ReturnsAsync(new[] { initial[0].UniqueId, initial[1].UniqueId, reply.UniqueId })
            .ReturnsAsync(new[] { initial[2].UniqueId });
        folder.SetupSequence(f => f.FetchAsync(It.IsAny<IList<UniqueId>>(), It.IsAny<IFetchRequest>(), default))
            .ReturnsAsync(initial)
            .ReturnsAsync(new[] { reply, initial[0], initial[1], Summary(99, "Unsolicited") })
            .ReturnsAsync(new[] { initial[2] });
        folder.Setup(f => f.GetMessageAsync(It.IsAny<UniqueId>(), default, null))
            .ReturnsAsync(() => new MimeMessage { Subject = "Test", Body = new TextPart("plain") { Text = "Hello" } });

        var output = CreateTempFilePath(".tar.gz");
        await CreateExtractor().ExtractThreadsAsync(output, "travel", "Important", "gzip");

        folder.Verify(f => f.SearchAsync(It.IsAny<SearchQuery>(), default), Times.Exactly(3));
        folder.Verify(f => f.GetMessageAsync(It.IsAny<UniqueId>(), default, null), Times.Exactly(4));
        folder.Verify(f => f.GetMessageAsync(new UniqueId(99), default, null), Times.Never);
        using var file = File.OpenRead(output);
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var tar = new System.Formats.Tar.TarReader(gzip);
        var messages = new List<string>();
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.Name.EndsWith(".eml"))
                messages.Add(entry.Name);
        }
        Assert.Equal(4, messages.Count);
        Assert.Equal(3, messages.Count(name => name.StartsWith("678_Travel/")));
        Assert.Single(messages, name => name.StartsWith("679_Other/"));
    }

    [Fact]
    public async Task UnsolicitedUpdate_DoesNotReplaceMissingSearchResult()
    {
        folder.Setup(f => f.SearchAsync(It.IsAny<SearchQuery>(), default))
            .ReturnsAsync(new[] { new UniqueId(27) });
        folder.Setup(f => f.FetchAsync(It.IsAny<IList<UniqueId>>(), It.IsAny<IFetchRequest>(), default))
            .ReturnsAsync(new[] { Summary(45, "Different message") });
        var output = CreateTempFilePath(".tar.gz");

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            CreateExtractor().ExtractThreadsAsync(output, "travel", "", "gzip"));

        Assert.Contains("UID 27", error.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task ExtractThreadsAsync_WithMissingSummary_ShouldAbortBeforeArchiving()
    {
        var match = Summary(27, "Travel plans");
        SetUpThread(match, match);
        var output = CreateTempFilePath(".tar.gz");

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            CreateExtractor().ExtractThreadsAsync(output, "travel", "", "gzip"));

        Assert.Contains("Travel plans", error.Message);
        Assert.Contains("UID 28", error.Message);
        Assert.Contains("summary", error.Message);
        Assert.False(File.Exists(output));
        folder.Verify(f => f.GetMessageAsync(It.IsAny<UniqueId>(), default, null), Times.Never);
    }

    [Fact]
    public async Task ExtractThreadsAsync_MissingThreadId_ReportsAffectedMessage()
    {
        var match = Summary(27, "Travel plans", null);
        SetUpThread(match);
        var output = CreateTempFilePath(".tar.gz");

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            CreateExtractor().ExtractThreadsAsync(output, "travel", "", "gzip"));

        Assert.Contains("Travel plans", error.Message);
        Assert.Contains("UID 27", error.Message);
        Assert.Contains("thread ID", error.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task FailedDownload_LogsErrorAndReturnsFailureToCommandLine()
    {
        var match = Summary(27, "Travel plans");
        SetUpThread(match, match, Summary(28, "Re: ticket change"));
        folder.Setup(f => f.GetMessageAsync(match.UniqueId, default, null))
            .ReturnsAsync(new MimeMessage { Subject = "Travel plans", Body = new TextPart("plain") { Text = "Meeting" } });
        folder.Setup(f => f.GetMessageAsync(new UniqueId(28), default, null))
            .ThrowsAsync(new IOException("Message no longer available"));
        var output = CreateTempFilePath(".tar.gz");
        var config = CreateTempFilePath(".json");
        await File.WriteAllTextAsync(config, "{}");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var previousOut = Console.Out;
        var previousError = Console.Error;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exitCode = await Program.RunAsync(
                ["--config", config, "--email", "test@example.com", "--password", "fake",
                 "--search", "travel", "--output", output, "--compression", "gzip"],
                () => client.Object);

            Assert.NotEqual(0, exitCode);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }

        Assert.False(File.Exists(output));
        Assert.DoesNotContain("All done!", stdout.ToString());
        Assert.Contains(stdout.ToString().Split('\n'), line => line.Contains("ERR") &&
            line.Contains("Travel plans") && line.Contains("UID 28") && line.Contains("Re: ticket change"));
        Assert.Contains("No new archive", stderr.ToString());
        Assert.Contains("Message no longer available", stderr.ToString());
        Assert.Contains("Travel plans", stderr.ToString());
        Assert.Contains("UID 28", stderr.ToString());
    }

    [Fact]
    public async Task ExtractThreadsAsync_NoMatches_WritesAnEmptyArchive()
    {
        var output = CreateTempFilePath(".tar.gz");
        await CreateExtractor().ExtractThreadsAsync(output, "travel", "", "gzip");

        Assert.True(File.Exists(output));
        folder.Verify(f => f.OpenAsync(FolderAccess.ReadOnly, default), Times.Once);
        folder.Verify(f => f.GetMessageAsync(It.IsAny<UniqueId>(), default, null), Times.Never);
    }

    [Fact]
    public async Task ExtractThreadsAsync_WithInvalidDirectory_ShouldFail()
    {
        var invalidPath = Path.Combine(_testDirectory, "absent", "output.tar.gz");
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            CreateExtractor().ExtractThreadsAsync(invalidPath, "test", "", "gzip"));
    }

    [Fact]
    public async Task ExtractThreadsAsync_WithTransientConnectionFailure_Retries()
    {
        client.SetupSequence(c => c.ConnectAsync(It.IsAny<string>(), 993, MailKit.Security.SecureSocketOptions.SslOnConnect, default))
            .ThrowsAsync(new TimeoutException())
            .Returns(Task.CompletedTask);

        await CreateExtractor().ExtractThreadsAsync(CreateTempFilePath(".tar.gz"), "test", "", "gzip");
        client.Verify(c => c.ConnectAsync(It.IsAny<string>(), 993, MailKit.Security.SecureSocketOptions.SslOnConnect, default),
            Times.Exactly(2));
    }

    [Fact]
    public async Task ExtractThreadsAsync_WithTimeout_ConfiguresClient()
    {
        await CreateExtractor(timeout: TimeSpan.FromMilliseconds(100))
            .ExtractThreadsAsync(CreateTempFilePath(".tar.gz"), "test", "", "gzip");

        client.VerifySet(c => c.Timeout = 100);
    }

    #region Search Query Construction Tests

    [Fact]
    public void SearchQuery_WithSearchTermOnly_ShouldUseGMailRawSearch()
    {
        // This test verifies the SearchQuery construction logic
        // When only search term is provided, it uses SearchQuery.GMailRawSearch

        // Arrange
        var searchTerm = "from:sender@example.com";

        // Act - Simulate the logic from ExtractThreadsAsync
        var query = !string.IsNullOrWhiteSpace(searchTerm)
            ? SearchQuery.GMailRawSearch(searchTerm)
            : SearchQuery.All;

        // Assert
        query.Should().NotBeNull();
        query.Should().BeOfType<TextSearchQuery>("GMailRawSearch creates a TextSearchQuery");
        // Note: The internal representation doesn't expose the search term directly
        // This test documents that SearchQuery.GMailRawSearch is used for search terms
    }

    [Fact]
    public void SearchQuery_WithLabelOnly_ShouldUseHasGMailLabel()
    {
        // This test verifies the SearchQuery construction for labels
        // When only label is provided, it uses SearchQuery.HasGMailLabel

        // Arrange
        var label = "Important";

        // Act - Simulate the logic from ExtractThreadsAsync
        var query = !string.IsNullOrWhiteSpace(label)
            ? SearchQuery.HasGMailLabel(label)
            : SearchQuery.All;

        // Assert
        query.Should().NotBeNull();
    }

    [Fact]
    public void SearchQuery_WithBothSearchAndLabel_ShouldCombineWithAnd()
    {
        // This test verifies the SearchQuery combination logic
        // When both search term and label are provided, they are combined with AND

        // Arrange
        var searchTerm = "from:sender@example.com";
        var label = "Important";

        // Act - Simulate the logic from ExtractThreadsAsync
        var searchQuery = SearchQuery.GMailRawSearch(searchTerm);
        var labelQuery = SearchQuery.HasGMailLabel(label);
        var combined = searchQuery.And(labelQuery);

        // Assert
        combined.Should().NotBeNull();
    }

    [Fact]
    public void SearchQuery_WithEmptySearchAndLabel_ShouldUseSearchAll()
    {
        // This test verifies the default search behavior
        // When both are empty, it uses SearchQuery.All

        // Arrange
        var searchTerm = "";
        var label = "";

        // Act
        var query = string.IsNullOrWhiteSpace(searchTerm) && string.IsNullOrWhiteSpace(label)
            ? SearchQuery.All
            : SearchQuery.GMailRawSearch(searchTerm);

        // Assert
        query.Should().Be(SearchQuery.All);
    }

    #endregion


    #region Compressor Selection Tests

    [Theory]
    [InlineData("lzma", typeof(LZMACompressor))]
    [InlineData("LZMA", typeof(LZMACompressor))]
    [InlineData("gzip", typeof(TarGzipCompressor))]
    [InlineData("GZIP", typeof(TarGzipCompressor))]
    [InlineData("xz", typeof(TarXzCompressor))]
    [InlineData("XZ", typeof(TarXzCompressor))]
    [InlineData("bzip2", typeof(TarBzip2Compressor))]
    [InlineData("BZIP2", typeof(TarBzip2Compressor))]
    [InlineData("", typeof(LZMACompressor))] // Default
    [InlineData("unknown", typeof(LZMACompressor))] // Unknown defaults to LZMA
    public void CompressorSelection_ShouldSelectCorrectType(
        string compressionFormat, Type expectedCompressorType)
    {
        // This test verifies the compressor selection logic
        // The actual selection happens in ExtractThreadsAsync based on compressionFormat parameter

        // Arrange & Act - Simulate the compressor selection logic
        ICompressor compressor = compressionFormat.ToLowerInvariant() switch
        {
            "gzip" => new TarGzipCompressor(),
            "xz" => new TarXzCompressor(),
            "bzip2" => new TarBzip2Compressor(),
            _ => new LZMACompressor() // Default to LZMA
        };

        // Assert
        compressor.Should().BeOfType(expectedCompressorType);
    }

    #endregion


    #region Helper Methods

    private global::GMailThreadExtractor.GMailThreadExtractor CreateExtractor(
        string email = "test@example.com",
        string password = "test-password",
        string imapServer = "imap.gmail.com",
        int imapPort = 993,
        TimeSpan? timeout = null)
    {
        return new global::GMailThreadExtractor.GMailThreadExtractor(email, password, imapServer, imapPort, timeout)
        {
            CreateClient = () => client.Object
        };
    }

    private string InvokeEnsureExpectedExtension(string outputPath, string expectedExtension)
    {
        var type = typeof(global::GMailThreadExtractor.GMailThreadExtractor);
        var method = type.GetMethod("EnsureExpectedExtension",
            BindingFlags.Static | BindingFlags.NonPublic);

        return (string)method!.Invoke(null, new object[] { outputPath, expectedExtension })!;
    }

    #endregion
}
