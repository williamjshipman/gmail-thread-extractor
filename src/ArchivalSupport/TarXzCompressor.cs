using Joveler.Compression.XZ;
using Shared;

namespace ArchivalSupport;

/// <summary>
/// Provides functionality to compress email threads into tar.xz archives using Joveler.Compression.XZ.
/// </summary>
public class TarXzCompressor : BaseCompressor
{
    static TarXzCompressor()
    {
        // Initialize Joveler.Compression.XZ library with platform-specific path resolution
        try
        {
            // Try to locate the correct native library based on platform
            var baseDir = Path.GetDirectoryName(typeof(TarXzCompressor).Assembly.Location);
            var runtimeDir = Path.Combine(baseDir!, "runtimes");

            string? nativeLibPath = null;
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            {
                if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64)
                {
                    nativeLibPath = Path.Combine(runtimeDir, "win-x64", "native", "liblzma.dll");
                }
                else if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X86)
                {
                    nativeLibPath = Path.Combine(runtimeDir, "win-x86", "native", "liblzma.dll");
                }
                else if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64)
                {
                    nativeLibPath = Path.Combine(runtimeDir, "win-arm64", "native", "liblzma.dll");
                }
            }

            if (nativeLibPath != null && File.Exists(nativeLibPath))
            {
                XZInit.GlobalInit(nativeLibPath);
            }
            else
            {
                // Fallback to default initialization
                XZInit.GlobalInit();
            }
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("already initialized"))
        {
            // Library is already initialized, this is fine - no need to re-initialize
            return;
        }
        catch (Exception ex)
        {
            // Log error and attempt default initialization as fallback
            try
            {
                LoggingConfiguration.Logger?.Warning("XZ library initialization with explicit path failed: {ErrorMessage}", ex.Message);
            }
            catch
            {
                // Ignore logging errors during static constructor
            }

            try
            {
                XZInit.GlobalInit();
            }
            catch (InvalidOperationException fallbackEx) when (fallbackEx.Message.Contains("already initialized"))
            {
                // Library is already initialized, this is fine
                return;
            }
            catch (Exception fallbackEx)
            {
                try
                {
                    LoggingConfiguration.Logger?.Error("XZ library initialization failed completely: {ErrorMessage}", fallbackEx.Message);
                }
                catch
                {
                    // Ignore logging errors during static constructor
                }
                throw;
            }
        }
    }

    protected override Task CompressAsync(Stream output, Func<Stream, Task> writeTar) =>
        WithTemporaryTarAsync(writeTar, async input =>
        {
            var options = new XZCompressOptions { Level = LzmaCompLevel.Level9, ExtremeFlag = false };
            using var xz = new XZStream(output, options);
            await input.CopyToAsync(xz);
        });
}
