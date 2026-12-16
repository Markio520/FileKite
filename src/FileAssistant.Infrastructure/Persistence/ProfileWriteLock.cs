using System.Security.Cryptography;
using System.Text;

namespace FileAssistant.Infrastructure.Persistence;

// Desktop and workbench processes can update the same ledger. Keep the read/modify/write
// transaction under one mutex; atomic replacement alone cannot preserve competing updates.
internal sealed class ProfileWriteLock : IDisposable
{
    private readonly Mutex mutex;

    public ProfileWriteLock(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        mutex = new(false, @"Local\FileKite.ProfileWrite." + key);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("The profile ledger is busy.");
        }
        catch (AbandonedMutexException) { /* Last committed data was atomically published. */ }
        catch { mutex.Dispose(); throw; }
    }

    public void Dispose()
    {
        mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
