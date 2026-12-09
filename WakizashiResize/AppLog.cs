using System.Diagnostics;
using System.Threading.Channels;

namespace WakizashiResize;

internal static class AppLog
{
#if DEBUG
    private const string LogFileName = "debug.log";
#else
    private const string LogFileName = "app.log";
#endif

    private static Channel<string>? s_entries;
    private static StreamWriter? s_writer;
    private static Task? s_writerTask;

    internal static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WakizashiResize",
        LogFileName);

    internal static void Initialize(bool enabled, string? logPath = null)
    {
        if (!enabled || s_writer is not null) return;

        logPath ??= LogPath;
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var writer = new StreamWriter(new FileStream(
            logPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.ReadWrite));
        s_writer = writer;
        var entries = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true });
        s_writerTask = Task.Run(() => WriteEntriesAsync(entries, writer));
        Volatile.Write(ref s_entries, entries);

        WriteLine($"[Program] Log file: {logPath}");
    }

    internal static void WriteLine(string message)
    {
        var entries = Volatile.Read(ref s_entries);
        if (entries is null) return;
        entries.Writer.TryWrite($"{DateTimeOffset.Now:O} {message}");
    }

    internal static void Shutdown()
    {
        var entries = Interlocked.Exchange(ref s_entries, null);
        entries?.Writer.TryComplete();
        try
        {
            s_writerTask?.GetAwaiter().GetResult();
        }
        finally
        {
            s_writer?.Dispose();
            s_writer = null;
        }
    }

    private static async Task WriteEntriesAsync(Channel<string> entries, StreamWriter writer)
    {
        await foreach (string line in entries.Reader.ReadAllAsync())
        {
            Debug.WriteLine(line);
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
        }
    }
}
