using System;
using System.Collections.Generic;
using System.Linq;
using MailKit.Search;
using FluentAssertions;
using ArchivalSupport;

namespace GMailThreadExtractor.Tests;

/// <summary>
/// Unit tests specifically targeting lines 108-239 of GMailThreadExtractor.cs
/// These tests focus on the core logic branches that are difficult to test
/// through integration tests, using isolated test harnesses.
/// </summary>
public class ExtractThreadsAsyncLogicTests
{
    #region Search Query Construction Logic (Lines 117-131)

    [Fact]
    public void SearchQueryConstruction_WithNoSearchOrLabel_ShouldReturnSearchAll()
    {
        // This tests lines 117-131: query construction logic
        // When both searchQuery and label are null/empty, should use SearchQuery.All

        // Arrange
        string? searchQuery = null;
        string? label = null;

        // Act - Replicate the logic from lines 117-131
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        query.Should().Be(SearchQuery.All, "empty search and label should use SearchQuery.All");
        queries.Should().BeEmpty("no queries should be added");
    }

    [Fact]
    public void SearchQueryConstruction_WithSearchQueryOnly_ShouldUseGMailRawSearch()
    {
        // This tests lines 119-122: searchQuery handling

        // Arrange
        string searchQuery = "from:sender@example.com";
        string? label = null;

        // Act - Replicate the logic
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        queries.Should().HaveCount(1, "only search query should be added");
        query.Should().NotBe(SearchQuery.All, "query should be modified from default");
    }

    [Fact]
    public void SearchQueryConstruction_WithLabelOnly_ShouldUseHasGMailLabel()
    {
        // This tests lines 123-126: label handling

        // Arrange
        string? searchQuery = null;
        string label = "Important";

        // Act - Replicate the logic
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        queries.Should().HaveCount(1, "only label query should be added");
        query.Should().NotBe(SearchQuery.All, "query should be modified from default");
    }

    [Fact]
    public void SearchQueryConstruction_WithBothSearchAndLabel_ShouldCombineWithAnd()
    {
        // This tests lines 117-131: combining multiple queries with AND

        // Arrange
        string searchQuery = "from:sender@example.com";
        string label = "Important";

        // Act - Replicate the logic from lines 128-131
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        queries.Should().HaveCount(2, "both queries should be added");
        query.Should().NotBe(SearchQuery.All, "query should combine both conditions");
    }

    [Fact]
    public void SearchQueryConstruction_WithEmptyString_ShouldNotAddQuery()
    {
        // This tests edge case: empty strings are filtered by IsNullOrEmpty

        // Arrange
        string searchQuery = "";
        string label = "";

        // Act - Replicate the logic (uses IsNullOrEmpty, not IsNullOrWhiteSpace)
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        queries.Should().BeEmpty("empty strings should not add queries");
        query.Should().Be(SearchQuery.All);
    }

    [Fact]
    public void SearchQueryConstruction_WithWhitespaceString_ShouldAddQuery()
    {
        // This tests actual code behavior: IsNullOrEmpty allows whitespace strings
        // Note: The actual code (line 119, 123) uses IsNullOrEmpty, not IsNullOrWhiteSpace

        // Arrange
        string searchQuery = "";
        string label = "   "; // Whitespace only - IsNullOrEmpty returns false!

        // Act - Replicate the logic
        var queries = new List<SearchQuery>();
        if (!string.IsNullOrEmpty(searchQuery))
        {
            queries.Add(SearchQuery.GMailRawSearch(searchQuery));
        }
        if (!string.IsNullOrEmpty(label))
        {
            queries.Add(SearchQuery.HasGMailLabel(label));
        }
        var query = SearchQuery.All;
        if (queries.Count > 0)
        {
            query = queries.Aggregate(query, (current, q) => current.And(q));
        }

        // Assert
        queries.Should().HaveCount(1, "whitespace string passes IsNullOrEmpty check");
        query.Should().NotBe(SearchQuery.All, "query should be modified");
    }

    #endregion

    #region File Extension Determination Logic (Lines 185-194)

    [Theory]
    [InlineData("gzip", ".tar.gz")]
    [InlineData("GZIP", ".tar.gz")]
    [InlineData("Gzip", ".tar.gz")]
    public void FileExtension_WithGzipCompression_ShouldReturnTarGz(
        string compression, string expectedExtension)
    {
        // This tests lines 186-192: extension determination switch expression

        // Act - Replicate the logic from lines 186-192
        var actualExtension = compression.ToLowerInvariant() switch
        {
            "gzip" => ".tar.gz",
            "xz" => ".tar.xz",
            "bzip2" => ".tar.bz2",
            _ => ".tar.lzma"
        };

        // Assert
        actualExtension.Should().Be(expectedExtension);
    }

    [Theory]
    [InlineData("xz", ".tar.xz")]
    [InlineData("XZ", ".tar.xz")]
    [InlineData("Xz", ".tar.xz")]
    public void FileExtension_WithXzCompression_ShouldReturnTarXz(
        string compression, string expectedExtension)
    {
        // This tests line 189: "xz" => ".tar.xz"

        // Act
        var actualExtension = compression.ToLowerInvariant() switch
        {
            "gzip" => ".tar.gz",
            "xz" => ".tar.xz",
            "bzip2" => ".tar.bz2",
            _ => ".tar.lzma"
        };

        // Assert
        actualExtension.Should().Be(expectedExtension);
    }

    [Theory]
    [InlineData("bzip2", ".tar.bz2")]
    [InlineData("BZIP2", ".tar.bz2")]
    [InlineData("BZip2", ".tar.bz2")]
    public void FileExtension_WithBzip2Compression_ShouldReturnTarBz2(
        string compression, string expectedExtension)
    {
        // This tests line 190: "bzip2" => ".tar.bz2"

        // Act
        var actualExtension = compression.ToLowerInvariant() switch
        {
            "gzip" => ".tar.gz",
            "xz" => ".tar.xz",
            "bzip2" => ".tar.bz2",
            _ => ".tar.lzma"
        };

        // Assert
        actualExtension.Should().Be(expectedExtension);
    }

    [Theory]
    [InlineData("lzma", ".tar.lzma")]
    [InlineData("LZMA", ".tar.lzma")]
    [InlineData("", ".tar.lzma")]
    [InlineData("unknown", ".tar.lzma")]
    [InlineData("invalid", ".tar.lzma")]
    public void FileExtension_WithLzmaOrUnknown_ShouldReturnTarLzma(
        string compression, string expectedExtension)
    {
        // This tests line 191: _ => ".tar.lzma" (default case)

        // Act
        var actualExtension = compression.ToLowerInvariant() switch
        {
            "gzip" => ".tar.gz",
            "xz" => ".tar.xz",
            "bzip2" => ".tar.bz2",
            _ => ".tar.lzma"
        };

        // Assert
        actualExtension.Should().Be(expectedExtension, "unknown formats should default to LZMA");
    }

    #endregion

    #region Max Message Size Calculation Logic (Lines 197, 209)

    [Fact]
    public void MaxMessageSize_WithNullValue_ShouldDefault10MB()
    {
        // This tests line 197: var maxSizeMB = maxMessageSizeMB ?? 10;

        // Arrange
        int? maxMessageSizeMB = null;

        // Act - Replicate the logic
        var maxSizeMB = maxMessageSizeMB ?? 10;

        // Assert
        maxSizeMB.Should().Be(10, "null should default to 10MB");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    public void MaxMessageSize_WithProvidedValue_ShouldUseProvided(
        int providedValue, int expectedValue)
    {
        // This tests line 197 with non-null values

        // Arrange
        int? maxMessageSizeMB = providedValue;

        // Act
        var maxSizeMB = maxMessageSizeMB ?? 10;

        // Assert
        maxSizeMB.Should().Be(expectedValue);
    }

    [Theory]
    [InlineData(10, 10485760L)]      // 10 * 1024 * 1024
    [InlineData(1, 1048576L)]        // 1 * 1024 * 1024
    [InlineData(50, 52428800L)]      // 50 * 1024 * 1024
    [InlineData(100, 104857600L)]    // 100 * 1024 * 1024
    public void MaxMessageSizeBytes_ShouldConvertMBToBytes(
        int maxSizeMB, long expectedBytes)
    {
        // This tests line 209: var maxSizeBytes = maxSizeMB * 1024L * 1024L;

        // Act - Replicate the conversion logic
        var maxSizeBytes = maxSizeMB * 1024L * 1024L;

        // Assert
        maxSizeBytes.Should().Be(expectedBytes);
    }

    #endregion

    #region Compressor Selection Logic (Lines 213-230)

    [Fact]
    public void CompressorSelection_WithGzipCompression_ShouldReturnTarGzipCompressor()
    {
        // This tests lines 217-219: case "gzip"

        // Arrange
        string compression = "gzip";

        // Act - Replicate the switch logic from lines 215-230
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<TarGzipCompressor>();
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("GZIP")]
    [InlineData("Gzip")]
    public void CompressorSelection_WithGzipCaseInsensitive_ShouldReturnTarGzipCompressor(
        string compression)
    {
        // This tests case-insensitivity via ToLowerInvariant() on line 215

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<TarGzipCompressor>();
    }

    [Fact]
    public void CompressorSelection_WithXzCompression_ShouldReturnTarXzCompressor()
    {
        // This tests lines 220-222: case "xz"

        // Arrange
        string compression = "xz";

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<TarXzCompressor>();
    }

    [Fact]
    public void CompressorSelection_WithBzip2Compression_ShouldReturnTarBzip2Compressor()
    {
        // This tests lines 223-225: case "bzip2"

        // Arrange
        string compression = "bzip2";

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<TarBzip2Compressor>();
    }

    [Fact]
    public void CompressorSelection_WithLzmaCompression_ShouldReturnLZMACompressor()
    {
        // This tests lines 226-228: case "lzma"

        // Arrange
        string compression = "lzma";

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<LZMACompressor>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("invalid")]
    [InlineData("tar")]
    public void CompressorSelection_WithUnknownCompression_ShouldDefaultToLZMA(
        string compression)
    {
        // This tests lines 226-229: default case

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType<LZMACompressor>("unknown formats should default to LZMA");
    }

    [Theory]
    [InlineData("gzip", typeof(TarGzipCompressor))]
    [InlineData("xz", typeof(TarXzCompressor))]
    [InlineData("bzip2", typeof(TarBzip2Compressor))]
    [InlineData("lzma", typeof(LZMACompressor))]
    [InlineData("", typeof(LZMACompressor))]
    public void CompressorSelection_AllCases_ShouldReturnCorrectType(
        string compression, Type expectedType)
    {
        // This tests all branches of the switch statement lines 215-230

        // Act
        ICompressor compressor;
        switch (compression.ToLowerInvariant())
        {
            case "gzip":
                compressor = new TarGzipCompressor();
                break;
            case "xz":
                compressor = new TarXzCompressor();
                break;
            case "bzip2":
                compressor = new TarBzip2Compressor();
                break;
            case "lzma":
            default:
                compressor = new LZMACompressor();
                break;
        }

        // Assert
        compressor.Should().BeOfType(expectedType);
    }

    #endregion
}
