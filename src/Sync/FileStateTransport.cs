using System.Text;
using LobbyBeacon.Core;

namespace LobbyBeacon.Sync;

public static class FileStateTransport
{
    public static bool TryWriteAtomic(string path, BeaconState state, out string? error) =>
        TryWriteAtomic(path, () => BeaconStateJson.Serialize(state), allowCopyFallback: true, out error);

    internal static bool TryWriteAtomic(string path, string json) =>
        TryWriteAtomic(path, () => json, allowCopyFallback: false, out _);

    private static bool TryWriteAtomic(string path, Func<string> getJson, bool allowCopyFallback, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string tmpPath = string.Empty;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = getJson();
            tmpPath = Path.Combine(dir ?? ".", $".state.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            try
            {
                File.Move(tmpPath, path, overwrite: true);
            }
            catch (IOException) when (allowCopyFallback)
            {
                // Android FUSE/sdcard can occasionally reject File.Move overwrite; fallback to Copy+Delete.
                File.Copy(tmpPath, path, overwrite: true);
                File.Delete(tmpPath);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try
            {
                if (!string.IsNullOrEmpty(tmpPath) && File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch
            {
                // Ignore cleanup failure.
            }
            return false;
        }
    }

    public static bool TryPollIfChanged(string path, ref DateTime lastObservedWriteUtc, out BeaconState? state)
    {
        state = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            DateTime writeUtc = File.GetLastWriteTimeUtc(path);
            if (writeUtc <= lastObservedWriteUtc)
                return false;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string json = reader.ReadToEnd();
            if (!BeaconStateJson.TryDeserialize(json, out var parsed) || parsed is null)
                return false;

            lastObservedWriteUtc = writeUtc;
            state = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
