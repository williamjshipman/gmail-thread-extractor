using System.Text;
using ICSharpCode.SharpZipLib.Tar;
using MailKit;
using Shared;

namespace ArchivalSupport;

/// <summary>Writes threads to TAR and publishes only a fully closed, compressed archive.</summary>
public abstract class BaseCompressor : ICompressor
{
    public Task Compress(string outputPath, Dictionary<ulong, List<MessageBlob>> threads) =>
        WriteArchiveAsync(outputPath, tar => WriteThreadsToTar(outputPath, tar, threads));

    public Task CompressStreaming(string outputPath, Dictionary<ulong, List<IMessageSummary>> threads,
        MessageFetcher messageFetcher, int maxMessageSizeMB = 10) =>
        WriteArchiveAsync(outputPath, tar =>
            WriteThreadsToTarStreaming(outputPath, tar, threads, messageFetcher, maxMessageSizeMB));

    protected abstract Task CompressAsync(Stream output, Func<Stream, Task> writeTar);

    private async Task WriteArchiveAsync(string outputPath, Func<TarOutputStream, Task> writeThreads)
    {
        // Keep the staging file on the destination filesystem. Never truncate an earlier backup.
        var destination = Path.GetFullPath(outputPath);
        var staging = Path.Combine(Path.GetDirectoryName(destination)!, $".gmail-thread-extractor-{Guid.NewGuid():N}.partial");
        var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                SecureIOUtilities.SetSecureFilePermissions(staging);
                await CompressAsync(output, stream => WriteTarAsync(stream, writeThreads));
            }

            File.Move(staging, destination, overwrite: true);
        }
        catch (Exception ex)
        {
            SecureIOUtilities.SafeDeleteFile(staging);
            if (ex is not ApplicationException)
                LoggingConfiguration.Logger.Error(ex, "Failed to create archive {OutputPath}", destination);
            throw;
        }
    }

    private static async Task WriteTarAsync(Stream stream, Func<TarOutputStream, Task> writeThreads)
    {
        var tar = new TarOutputStream(stream, Encoding.UTF8) { IsStreamOwner = false };
        try
        {
            await writeThreads(tar);
        }
        catch
        {
            // Dispose can try to close an unfinished entry. Preserve the original message failure.
            try
            {
                tar.Dispose();
            }
            catch (Exception closeError)
            {
                LoggingConfiguration.Logger.Warning(closeError, "Could not close the incomplete TAR stream");
            }

            throw;
        }

        tar.Dispose();
    }

    // LZMA and XZ compress a completed, seekable TAR. Keep the temporary file open until both passes finish.
    protected static async Task WithTemporaryTarAsync(Func<Stream, Task> writeTar, Func<Stream, Task> compress)
    {
        var (temp, path) = SecureIOUtilities.CreateSecureTempFile("mail", ".tar");
        try
        {
            using (temp)
            {
                await writeTar(temp);
                temp.Position = 0;
                await compress(temp);
            }
        }
        finally
        {
            SecureIOUtilities.SafeDeleteFile(path);
        }
    }

    public static Task WriteThreadsToTar(string outputPath, TarOutputStream tarStream,
        Dictionary<ulong, List<MessageBlob>> threads) =>
        WriteThreadsAsync(outputPath, tarStream, threads, m => m.Subject, m => m.UniqueId, Task.FromResult);

    public static Task WriteThreadsToTarStreaming(string outputPath, TarOutputStream tarStream,
        Dictionary<ulong, List<IMessageSummary>> threads, MessageFetcher messageFetcher, int maxMessageSizeMB = 10) =>
        WriteThreadsAsync(outputPath, tarStream, threads, m => m.Envelope?.Subject,
            m => m.UniqueId.ToString(), messageFetcher.Invoke);

    private static async Task WriteThreadsAsync<T>(string outputPath, TarOutputStream tar,
        Dictionary<ulong, List<T>> threads, Func<T, string?> subject, Func<T, string> uid,
        Func<T, Task<MessageBlob>> fetch)
    {
        foreach (var (threadId, messages) in threads)
        {
            if (messages.Count == 0)
            {
                LoggingConfiguration.Logger.Warning("Thread ID: {ThreadId} contained no messages. Skipping.", threadId);
                continue;
            }

            var title = messages.Select(subject).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            var folder = SafeNameBuilder.BuildThreadDirectoryName(threadId, title) + "/";
            tar.PutNextEntry(TarEntry.CreateTarEntry(folder));
            tar.CloseEntry();

            foreach (var message in messages)
            {
                var operation = "fetching";
                try
                {
                    var blob = await fetch(message) ?? throw new InvalidDataException("No message was returned.");
                    operation = "writing";
                    await WriteMessageAsync(tar, folder, blob);
                }
                catch (Exception ex)
                {
                    var detail = $"Failed while {operation} message \"{DisplaySubject(subject(message))}\" " +
                        $"(UID {uid(message)}) in thread \"{DisplaySubject(title)}\" (ID {threadId}): {ex.Message}";
                    ErrorHandler.Handle(ErrorCategory.EmailProcessing, detail, ex, outputPath, ErrorHandlingStrategy.LogAndThrow);
                    throw;
                }
            }

            LoggingConfiguration.Logger.Information("Wrote thread {ThreadId} to TAR", threadId);
        }

        await tar.FlushAsync();
    }

    private static string DisplaySubject(string? subject) =>
        string.IsNullOrWhiteSpace(subject) ? "(no subject)" : subject.Replace('\r', ' ').Replace('\n', ' ');

    private static async Task WriteMessageAsync(TarOutputStream tar, string folder, MessageBlob message)
    {
        if (message.Size < 0)
            throw new InvalidDataException("Cannot write a TAR entry without the message size.");

        var entry = TarEntry.CreateTarEntry(folder + message.FileName);
        entry.Size = message.Size;
        entry.ModTime = message.Date.ToUniversalTime();
        tar.PutNextEntry(entry);

        if (message.StreamFunc != null)
            await message.StreamFunc(tar);
        else if (message.Blob != null)
            await tar.WriteAsync(message.Blob);
        else
            throw new InvalidDataException("Message content is missing.");

        tar.CloseEntry();
    }
}
