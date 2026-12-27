using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using ArchivalSupport;
using Shared;

namespace GMailThreadExtractor
{
    /// <summary>
    /// This class is responsible for extracting email threads from a Gmail account using IMAP.
    /// It connects to the Gmail server, authenticates the user, and retrieves emails based on
    /// the specified search criteria and label.
    /// </summary>
    internal class GMailThreadExtractor
    {
        private readonly string _email;
        private readonly string _password;
        private readonly string _imapServer;
        private readonly int _imapPort;
        private readonly TimeSpan _timeout;
        internal Func<IImapClient> CreateClient { get; init; } = () => new ImapClient();

        public GMailThreadExtractor(string email, string password, string imapServer, int imapPort, TimeSpan? timeout = null)
        {
            _email = email;
            _password = password;
            _imapServer = imapServer;
            _imapPort = imapPort;
            _timeout = timeout ?? TimeSpan.FromMinutes(5); // Default 5 minute timeout
        }

        private static string EnsureExpectedExtension(string? outputPath, string expectedExtension)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return expectedExtension.TrimStart('.');
            }

            var normalizedExpected = expectedExtension.StartsWith('.') ? expectedExtension : "." + expectedExtension;

            if (outputPath.EndsWith(normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                return outputPath;
            }

            var basePath = outputPath;
            if (normalizedExpected.Equals(".tar.gz", StringComparison.OrdinalIgnoreCase))
            {
                basePath = RemoveSuffix(basePath, ".tar.gz") ?? RemoveSuffix(basePath, ".tar.lzma") ?? RemoveSuffix(basePath, ".gz") ?? RemoveSuffix(basePath, ".lzma") ?? basePath;
                return basePath + ".tar.gz";
            }

            if (normalizedExpected.Equals(".tar.lzma", StringComparison.OrdinalIgnoreCase))
            {
                basePath = RemoveSuffix(basePath, ".tar.lzma") ?? RemoveSuffix(basePath, ".tar.gz") ?? RemoveSuffix(basePath, ".lzma") ?? RemoveSuffix(basePath, ".gz") ?? basePath;
                return basePath + ".tar.lzma";
            }

            if (normalizedExpected.Equals(".tar.xz", StringComparison.OrdinalIgnoreCase))
            {
                basePath = RemoveSuffix(basePath, ".tar.xz") ??
                           RemoveSuffix(basePath, ".tar.lzma") ??
                           RemoveSuffix(basePath, ".tar.gz") ??
                           RemoveSuffix(basePath, ".txz") ??
                           RemoveSuffix(basePath, ".xz") ??
                           basePath;
                return basePath + ".tar.xz";
            }

            basePath = Path.ChangeExtension(outputPath, normalizedExpected.TrimStart('.'));
            return basePath.EndsWith(normalizedExpected, StringComparison.OrdinalIgnoreCase)
                ? basePath
                : basePath + normalizedExpected;
        }

        private static string? RemoveSuffix(string value, string suffix)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return value[..^suffix.Length];
            }

            return null;
        }

        private static List<IMessageSummary> RequireSummaries(IEnumerable<UniqueId> requested,
            IList<IMessageSummary> returned, IMessageSummary? match = null)
        {
            // IMAP may include unsolicited updates. Check each requested UID, not just the count.
            var byUid = returned.ToLookup(m => m.UniqueId);
            var result = new List<IMessageSummary>();
            foreach (var uid in requested)
            {
                var summary = byUid[uid].FirstOrDefault();
                if (summary == null)
                {
                    var thread = match == null ? " (thread unknown)" :
                        $" in thread \"{match.Envelope?.Subject ?? "(no subject)"}\" (ID {match.GMailThreadId})";
                    ErrorHandler.Handle(ErrorCategory.EmailProcessing,
                        $"Missing message summary for UID {uid}{thread}.",
                        strategy: ErrorHandlingStrategy.LogAndThrow);
                    throw new InvalidDataException("Missing message summary.");
                }

                result.Add(summary);
            }

            return result;
        }

        public async Task ExtractThreadsAsync(string outputPath, string searchQuery, string label, string compression = "lzma", int? maxMessageSizeMB = null)
        {
            // Connect to the IMAP server and authenticate
            using (var client = CreateClient())
            {
                // Configure timeout for all IMAP operations
                client.Timeout = (int)_timeout.TotalMilliseconds;
                LoggingConfiguration.Logger.Information("IMAP Timeout set to: {TimeoutMs} ms", client.Timeout);

                // Connect with retry logic
                await RetryHelper.ExecuteWithRetryAsync(
                    async () => await client.ConnectAsync(_imapServer, _imapPort, MailKit.Security.SecureSocketOptions.SslOnConnect),
                    maxAttempts: 3,
                    baseDelay: TimeSpan.FromSeconds(2),
                    operationName: "IMAP connection");

                // Authenticate with retry logic
                await RetryHelper.ExecuteWithRetryAsync(
                    async () => await client.AuthenticateAsync(_email, _password),
                    maxAttempts: 2, // Fewer attempts for auth to avoid account lockout
                    baseDelay: TimeSpan.FromSeconds(1),
                    operationName: "IMAP authentication");

                var allMail = client.GetFolder(SpecialFolder.All)
                    ?? throw new InvalidOperationException("Gmail did not return the All Mail folder.");

                // Open folder with retry logic
                await RetryHelper.ExecuteWithRetryAsync(
                    async () => await allMail.OpenAsync(FolderAccess.ReadOnly),
                    maxAttempts: 3,
                    baseDelay: TimeSpan.FromSeconds(1),
                    operationName: "opening All Mail folder");

                // Search for emails based on the provided criteria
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
                // Search for emails with retry logic
                var uids = await RetryHelper.ExecuteWithRetryAsync(
                    async () => await allMail.SearchAsync(query),
                    maxAttempts: 3,
                    baseDelay: TimeSpan.FromSeconds(1),
                    operationName: "searching for emails");

                // Fetch message summaries with retry logic
                var messages = await RetryHelper.ExecuteWithRetryAsync(
                    async () => await allMail.FetchAsync(uids,
                        MessageSummaryItems.BodyStructure |
                        MessageSummaryItems.Envelope |
                        MessageSummaryItems.UniqueId |
                        MessageSummaryItems.GMailThreadId |
                        MessageSummaryItems.Size),
                    maxAttempts: 3,
                    baseDelay: TimeSpan.FromSeconds(2),
                    operationName: "fetching message summaries");

                var threads = new Dictionary<ulong, List<IMessageSummary>>();
                var matches = RequireSummaries(uids, messages);
                foreach (var group in matches.GroupBy(m => m.GMailThreadId))
                {
                    var match = group.First();
                    if (group.Key is not ulong threadId)
                    {
                        ErrorHandler.Handle(ErrorCategory.EmailProcessing,
                            $"Missing Gmail thread ID for message \"{match.Envelope?.Subject ?? "(no subject)"}\" (UID {match.UniqueId}).",
                            strategy: ErrorHandlingStrategy.LogAndThrow);
                        throw new InvalidDataException("Missing Gmail thread ID.");
                    }

                    var threadUids = await RetryHelper.ExecuteWithRetryAsync(
                        async () => await allMail.SearchAsync(SearchQuery.GMailThreadId(threadId)),
                        maxAttempts: 3,
                        baseDelay: TimeSpan.FromSeconds(1),
                        operationName: $"searching thread {threadId}");

                    // A message can disappear between the initial search and thread expansion.
                    var expected = threadUids.Union(group.Select(m => m.UniqueId)).ToList();
                    var threadList = await RetryHelper.ExecuteWithRetryAsync(
                        async () => await allMail.FetchAsync(expected,
                            MessageSummaryItems.BodyStructure |
                            MessageSummaryItems.Envelope |
                            MessageSummaryItems.UniqueId |
                            MessageSummaryItems.GMailThreadId |
                            MessageSummaryItems.Size),
                        maxAttempts: 3,
                        baseDelay: TimeSpan.FromSeconds(1),
                        operationName: $"fetching thread {threadId} messages");
                    threads[threadId] = RequireSummaries(expected, threadList, match);
                }

                LoggingConfiguration.Logger.Information("Found {ThreadCount} threads.", threads.Count);

                // Determine file extension based on compression method
                var expectedExtension = compression.ToLowerInvariant() switch
                {
                    "gzip" => ".tar.gz",
                    "xz" => ".tar.xz",
                    "bzip2" => ".tar.bz2",
                    _ => ".tar.lzma" // Default to LZMA
                };

                outputPath = EnsureExpectedExtension(outputPath, expectedExtension);

                // Use streaming compression to minimize memory usage
                var maxSizeMB = maxMessageSizeMB ?? 10; // Default 10MB limit

                // Create message fetcher delegate for streaming
                MessageFetcher messageFetcher = async (messageSummary) =>
                {
                    // Download email message with retry logic
                    var mimeEmail = await RetryHelper.ExecuteWithRetryAsync(
                        async () => await allMail.GetMessageAsync(messageSummary.UniqueId),
                        maxAttempts: 3,
                        baseDelay: TimeSpan.FromSeconds(1),
                        operationName: $"downloading message {messageSummary.UniqueId}");

                    var maxSizeBytes = maxSizeMB * 1024L * 1024L;
                    return MessageWriter.MessageToBlob(messageSummary, mimeEmail, maxSizeBytes);
                };

                // Select compressor based on compression method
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

                // Use streaming compression instead of pre-loading all messages
                LoggingConfiguration.Logger.Information("Starting streaming compression to minimize memory usage...");
                await compressor.CompressStreaming(outputPath, threads, messageFetcher, maxSizeMB);
                LoggingConfiguration.Logger.Information("All done! Emails saved to {OutputPath}", outputPath);
            }
        }
    }
}
