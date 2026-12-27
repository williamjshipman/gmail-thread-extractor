using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.Tar;
using MailKit;
using MimeKit;
using Moq;
using FluentAssertions;
using ArchivalSupport;

namespace ArchivalSupport.Tests;

/// <summary>
/// Comprehensive unit tests for BaseCompressor class focusing on:
/// - Non-streaming message paths (IsStreaming = false)
/// - Exception handling for both WriteThreadsToTar and WriteThreadsToTarStreaming
/// - Edge cases with null values and empty threads
/// </summary>
public class BaseCompressorTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles;

    public BaseCompressorTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), $"basecompressor_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDirectory);
        _tempFiles = new List<string>();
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

    #region Non-Streaming Message Tests (IsStreaming = false)

    [Fact]
    public async Task WriteThreadsToTar_WithNonStreamingMessages_ShouldWriteBlobData()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var messageContent = System.Text.Encoding.UTF8.GetBytes("Test email content for non-streaming message");

        var nonStreamingMessage = new MessageBlob(
            "12345",
            messageContent, // Uses in-memory blob (non-streaming)
            "Test Subject",
            "sender@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 123456789UL, new List<MessageBlob> { nonStreamingMessage } }
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();
        var fileInfo = new FileInfo(outputPath);
        fileInfo.Length.Should().BeGreaterThan(0);

        // Verify the tar archive contains the message
        VerifyTarContainsMessage(outputPath, nonStreamingMessage);
    }

    [Fact]
    public async Task WriteThreadsToTar_WithMixedStreamingAndNonStreaming_ShouldHandleBoth()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var smallMessageContent = System.Text.Encoding.UTF8.GetBytes("Small message");

        // Non-streaming message (small)
        var nonStreamingMessage = new MessageBlob(
            "111",
            smallMessageContent,
            "Small Subject",
            "sender1@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        // Streaming message (large)
        var largeContent = new string('X', 1024 * 100); // 100KB
        var streamingMessage = new MessageBlob(
            "222",
            async stream =>
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(largeContent);
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
            },
            1024 * 100,
            "Large Subject",
            "sender2@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 999999999UL, new List<MessageBlob> { nonStreamingMessage, streamingMessage } }
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        // Verify both messages are in the archive
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundFiles = new List<string>();
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory)
            {
                foundFiles.Add(entry.Name);
            }
        }

        foundFiles.Should().Contain(name => name.Contains("111"), "Non-streaming message should be present");
        foundFiles.Should().Contain(name => name.Contains("222"), "Streaming message should be present");
    }

    [Fact]
    public async Task WriteThreadsToTarStreaming_WithNonStreamingMessages_ShouldWriteBlobData()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var messageContent = System.Text.Encoding.UTF8.GetBytes("Test email content from streaming method");

        var mockSummary = new Mock<IMessageSummary>();
        mockSummary.Setup(x => x.UniqueId).Returns(new UniqueId(12345));
        mockSummary.Setup(x => x.Envelope).Returns(new Envelope
        {
            Subject = "Test Subject",
            From = { MailboxAddress.Parse("sender@example.com") }
        });

        var threads = new Dictionary<ulong, List<IMessageSummary>>
        {
            { 888888888UL, new List<IMessageSummary> { mockSummary.Object } }
        };

        MessageFetcher messageFetcher = async (summary) =>
        {
            await Task.Delay(1);
            // Return a non-streaming message blob
            return new MessageBlob(
                summary.UniqueId.ToString(),
                messageContent,
                summary.Envelope?.Subject ?? "No Subject",
                summary.Envelope?.From?.ToString() ?? "unknown@example.com",
                "recipient@example.com",
                DateTime.UtcNow);
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTarStreaming(outputPath, tarStream, threads, messageFetcher, maxMessageSizeMB: 10);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();
        var fileInfo = new FileInfo(outputPath);
        fileInfo.Length.Should().BeGreaterThan(0);

        // Verify the message was written
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundMessage = false;
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory && entry.Name.Contains("12345"))
            {
                foundMessage = true;
                break;
            }
        }

        foundMessage.Should().BeTrue("Non-streaming message should be written to archive");
    }

    #endregion

    #region Exception Handling Tests - WriteThreadsToTar

    [Fact]
    public async Task WriteThreadsToTar_WithEmptyBlob_ShouldWriteEmptyMessage()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");

        // Create a non-streaming message with empty blob (edge case)
        var messageWithEmptyBlob = new MessageBlob(
            "333",
            Array.Empty<byte>(), // Empty but not null
            "Empty Blob Subject",
            "sender@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 111111111UL, new List<MessageBlob> { messageWithEmptyBlob } }
        };

        // Act - should not throw, should handle gracefully
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            var act = async () => await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
            await act.Should().NotThrowAsync("Empty blob should be handled gracefully");
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        // Verify message with empty content was created
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundMessage = false;
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory && entry.Name.Contains("333"))
            {
                foundMessage = true;
                entry.Size.Should().Be(0, "Empty blob should result in zero-size file");
                break;
            }
        }

        foundMessage.Should().BeTrue("Empty blob message should still be written");
    }

    [Fact]
    public async Task WriteThreadsToTar_WithBothMessagesHavingData_ShouldWriteBoth()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var goodContent1 = System.Text.Encoding.UTF8.GetBytes("Good message 1");
        var goodContent2 = System.Text.Encoding.UTF8.GetBytes("Good message 2");

        var goodMessage1 = new MessageBlob(
            "444",
            goodContent1,
            "Good Subject 1",
            "sender@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        var goodMessage2 = new MessageBlob(
            "445",
            goodContent2,
            "Good Subject 2",
            "sender@example.com",
            "recipient@example.com",
            DateTime.UtcNow);

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 222222222UL, new List<MessageBlob> { goodMessage1, goodMessage2 } }
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        // Verify both messages were written
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundFiles = new List<string>();
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory)
            {
                foundFiles.Add(entry.Name);
            }
        }

        foundFiles.Should().Contain(name => name.Contains("444"), "First message should be written");
        foundFiles.Should().Contain(name => name.Contains("445"), "Second message should be written");
    }

    [Fact]
    public async Task WriteThreadsToTar_FailedWrite_ReportsThreadAndMessage()
    {
        var failure = new IOException("Unable to write message");
        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            [12345] =
            [
                new MessageBlob("555", [1], "Project meeting", "", "", DateTime.UtcNow),
                new MessageBlob("666", _ => throw failure, 0, "Re: agenda", "", "", DateTime.UtcNow)
            ]
        };
        using var tar = new TarOutputStream(new MemoryStream(), System.Text.Encoding.UTF8);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            BaseCompressor.WriteThreadsToTar("mail.tar", tar, threads));

        Assert.Same(failure, error.InnerException);
        Assert.Contains("Project meeting", error.Message);
        Assert.Contains("12345", error.Message);
        Assert.Contains("UID 666", error.Message);
        Assert.Contains("Re: agenda", error.Message);
        Assert.Contains(failure.Message, error.Message);
    }

    [Fact]
    public async Task WriteThreadsToTar_WithEmptyThreadList_ShouldSkipAndLog()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 444444444UL, new List<MessageBlob>() } // Empty message list
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        // Verify no messages were written (only tar header)
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundFiles = new List<string>();
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory)
            {
                foundFiles.Add(entry.Name);
            }
        }

        foundFiles.Should().BeEmpty("Empty thread should not create any files");
    }

    [Fact]
    public async Task WriteThreadsToTar_MissingPayload_FailsInsteadOfWritingAnEmptyEntry()
    {
        var message = new MessageBlob("999", [], "Missing body", "", "", DateTime.UtcNow) { Blob = null };
        var threads = new Dictionary<ulong, List<MessageBlob>> { [555] = [message] };
        using var tar = new TarOutputStream(new MemoryStream(), System.Text.Encoding.UTF8);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            BaseCompressor.WriteThreadsToTar("mail.tar", tar, threads));

        Assert.Contains("UID 999", error.Message);
        Assert.Contains("Missing body", error.Message);
    }

    #endregion

    #region Exception Handling Tests - WriteThreadsToTarStreaming

    [Fact]
    public async Task WriteThreadsToTarStreaming_FailedFetch_StopsBeforeNextMessage()
    {
        var threads = new Dictionary<ulong, List<IMessageSummary>>
        {
            [666666666] =
            [
                CreateMockMessageSummary(1, "Budget: 2026").Object,
                CreateMockMessageSummary(2, "Re: corrected forecast").Object,
                CreateMockMessageSummary(3, "Later reply").Object
            ]
        };
        var attempts = new List<uint>();
        var failure = new IOException("Download interrupted");
        Task<MessageBlob> Fetch(IMessageSummary summary)
        {
            attempts.Add(summary.UniqueId.Id);
            if (summary.UniqueId.Id == 2)
                throw failure;

            return Task.FromResult(new MessageBlob("1", [1], "Budget: 2026", "", "", DateTime.UtcNow));
        }

        using var tar = new TarOutputStream(new MemoryStream(), System.Text.Encoding.UTF8);
        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            BaseCompressor.WriteThreadsToTarStreaming("mail.tar", tar, threads, Fetch));

        Assert.Equal(new uint[] { 1, 2 }, attempts);
        Assert.Same(failure, error.InnerException);
        Assert.Contains("fetching", error.Message);
        Assert.Contains("Budget: 2026", error.Message);
        Assert.Contains("666666666", error.Message);
        Assert.Contains("Re: corrected forecast", error.Message);
        Assert.Contains("UID 2", error.Message);
        Assert.Contains("Download interrupted", error.Message);
    }

    [Fact]
    public async Task WriteThreadsToTarStreaming_WithEmptyThreadList_ShouldSkipAndLog()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");

        var threads = new Dictionary<ulong, List<IMessageSummary>>
        {
            { 777777777UL, new List<IMessageSummary>() } // Empty list
        };

        MessageFetcher messageFetcher = async (summary) =>
        {
            await Task.Delay(1);
            throw new InvalidOperationException("Should not be called");
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTarStreaming(outputPath, tarStream, threads, messageFetcher);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        // Verify no messages were written
        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundFiles = new List<string>();
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory)
            {
                foundFiles.Add(entry.Name);
            }
        }

        foundFiles.Should().BeEmpty("Empty thread should not create any files");
    }

    [Fact]
    public async Task WriteThreadsToTarStreaming_MissingContent_ReportsUidEvenWithoutSubject()
    {
        var summary = CreateMockMessageSummary(10, "").Object;
        var threads = new Dictionary<ulong, List<IMessageSummary>> { [888] = [summary] };
        using var tar = new TarOutputStream(new MemoryStream(), System.Text.Encoding.UTF8);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            BaseCompressor.WriteThreadsToTarStreaming("mail.tar", tar, threads,
                _ => Task.FromResult<MessageBlob>(null!)));

        Assert.Contains("888", error.Message);
        Assert.Contains("UID 10", error.Message);
        Assert.Contains("no subject", error.Message);
        Assert.Contains("no message", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WriteThreadsToTarStreaming_FailedWrite_ReportsMessageAndOriginalCause()
    {
        var summary = CreateMockMessageSummary(12, "Final revision").Object;
        var threads = new Dictionary<ulong, List<IMessageSummary>> { [900] = [summary] };
        var failure = new IOException("Write interrupted");
        var blob = new MessageBlob("12", _ => throw failure, 0, "Final revision", "", "", DateTime.UtcNow);
        using var tar = new TarOutputStream(new MemoryStream(), System.Text.Encoding.UTF8);

        var error = await Assert.ThrowsAsync<ApplicationException>(() =>
            BaseCompressor.WriteThreadsToTarStreaming("mail.tar", tar, threads, _ => Task.FromResult(blob)));

        Assert.Same(failure, error.InnerException);
        Assert.Contains("writing", error.Message);
        Assert.Contains("Final revision", error.Message);
        Assert.Contains("UID 12", error.Message);
    }

    [Fact]
    public async Task WriteThreadsToTarStreaming_WithNullSubject_ShouldUseThreadNameWithoutCrashing()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var messageContent = System.Text.Encoding.UTF8.GetBytes("Test message");

        var mockSummary = new Mock<IMessageSummary>();
        mockSummary.Setup(x => x.UniqueId).Returns(new UniqueId(20));
        mockSummary.Setup(x => x.Envelope).Returns(new Envelope
        {
            Subject = null, // Null subject
            From = { MailboxAddress.Parse("sender@example.com") }
        });

        var threads = new Dictionary<ulong, List<IMessageSummary>>
        {
            { 123456789UL, new List<IMessageSummary> { mockSummary.Object } }
        };

        MessageFetcher messageFetcher = async (summary) =>
        {
            await Task.Delay(1);
            return new MessageBlob(
                summary.UniqueId.ToString(),
                messageContent,
                summary.Envelope?.Subject ?? "No Subject",
                summary.Envelope?.From?.ToString() ?? "unknown@example.com",
                "recipient@example.com",
                DateTime.UtcNow);
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            var act = async () => await BaseCompressor.WriteThreadsToTarStreaming(outputPath, tarStream, threads, messageFetcher);
            await act.Should().NotThrowAsync("Null subject should be handled");
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();
    }

    #endregion

    #region Multiple Threads Tests

    [Fact]
    public async Task WriteThreadsToTar_WithMultipleThreads_ShouldProcessAll()
    {
        // Arrange
        var outputPath = CreateTempFilePath(".tar");
        var messageContent = System.Text.Encoding.UTF8.GetBytes("Test message");

        var thread1Messages = new List<MessageBlob>
        {
            new MessageBlob("1001", messageContent, "Thread1 Msg1", "s1@example.com", "r@example.com", DateTime.UtcNow),
            new MessageBlob("1002", messageContent, "Thread1 Msg2", "s2@example.com", "r@example.com", DateTime.UtcNow)
        };

        var thread2Messages = new List<MessageBlob>
        {
            new MessageBlob("2001", messageContent, "Thread2 Msg1", "s3@example.com", "r@example.com", DateTime.UtcNow)
        };

        var thread3Messages = new List<MessageBlob>(); // Empty thread

        var threads = new Dictionary<ulong, List<MessageBlob>>
        {
            { 111UL, thread1Messages },
            { 222UL, thread2Messages },
            { 333UL, thread3Messages } // Should be skipped
        };

        // Act
        using (var fileStream = File.Create(outputPath))
        using (var tarStream = new TarOutputStream(fileStream, System.Text.Encoding.UTF8))
        {
            await BaseCompressor.WriteThreadsToTar(outputPath, tarStream, threads);
        }

        // Assert
        File.Exists(outputPath).Should().BeTrue();

        using var readStream = File.OpenRead(outputPath);
        using var tarInputStream = new TarInputStream(readStream, System.Text.Encoding.UTF8);

        var foundDirectories = new List<string>();
        var foundFiles = new List<string>();
        TarEntry? entry;
        while ((entry = tarInputStream.GetNextEntry()) != null)
        {
            if (entry.IsDirectory)
            {
                foundDirectories.Add(entry.Name);
            }
            else
            {
                foundFiles.Add(entry.Name);
            }
        }

        foundDirectories.Should().Contain(name => name.Contains("111"), "Thread 111 directory should exist");
        foundDirectories.Should().Contain(name => name.Contains("222"), "Thread 222 directory should exist");
        foundDirectories.Should().NotContain(name => name.Contains("333"), "Thread 333 should be skipped (empty)");

        foundFiles.Should().HaveCount(3, "Should have 3 message files total");
    }

    #endregion

    #region Helper Methods

    private void VerifyTarContainsMessage(string tarPath, MessageBlob expectedMessage)
    {
        using var fileStream = File.OpenRead(tarPath);
        using var tarStream = new TarInputStream(fileStream, System.Text.Encoding.UTF8);

        var foundMessage = false;
        TarEntry? entry;
        while ((entry = tarStream.GetNextEntry()) != null)
        {
            if (!entry.IsDirectory && entry.Name.Contains(expectedMessage.UniqueId))
            {
                foundMessage = true;

                // Read and verify content
                var content = new byte[entry.Size];
                int totalBytesRead = 0;
                while (totalBytesRead < entry.Size)
                {
                    int bytesRead = tarStream.Read(content, totalBytesRead, (int)(entry.Size - totalBytesRead));
                    if (bytesRead == 0) break;
                    totalBytesRead += bytesRead;
                }

                if (expectedMessage.Blob != null)
                {
                    content.Should().Equal(expectedMessage.Blob, "Message content should match");
                }

                break;
            }
        }

        foundMessage.Should().BeTrue($"Message {expectedMessage.UniqueId} should be found in tar archive");
    }

    private Mock<IMessageSummary> CreateMockMessageSummary(uint id, string subject)
    {
        var mock = new Mock<IMessageSummary>();
        mock.Setup(x => x.UniqueId).Returns(new UniqueId(id));
        mock.Setup(x => x.Envelope).Returns(new Envelope
        {
            Subject = subject,
            From = { MailboxAddress.Parse($"sender{id}@example.com") }
        });
        return mock;
    }

    #endregion
}
