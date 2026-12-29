using System.IO.Pipes;

namespace zip.Services;

public static class SingleInstance
{
    private static readonly string Name = "zip." + Environment.UserName;
    private static readonly CancellationTokenSource Closing = new();
    private static Mutex? _mutex;

    // Hands the files to the window that's already open, or returns true if there is none and this one should open.
    public static bool TryBecomePrimary(string[] files)
    {
        // The other window may be closing, so keep checking whether it's still there. One that doesn't answer for 5 seconds is stuck.
        for (var end = Environment.TickCount64 + 5000; Environment.TickCount64 < end; Thread.Sleep(30))
        {
            var mutex = new Mutex(false, @"Local\" + Name, out bool first);
            if (first) { _mutex = mutex; return true; }
            mutex.Dispose();
            if (Send(files)) return false;
        }
        return true;
    }

    // Lets a new window open while this one finishes closing.
    public static void Release()
    {
        Closing.Cancel();
        _mutex?.Dispose();
        _mutex = null;
    }

    public static void Listen(Action<string[]> onFiles) => Task.Run(async () =>
    {
        while (!Closing.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try { await server.WaitForConnectionAsync(Closing.Token); }
            catch { server.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try
                {
                    using (server)
                    using (var reader = new StreamReader(server))
                    {
                        var files = new List<string>();
                        string? line;
                        while ((line = await reader.ReadLineAsync(Closing.Token)) is { Length: > 0 }) files.Add(line);
                        if (line == null || Closing.IsCancellationRequested) return;
                        onFiles(files.ToArray());
                        server.WriteByte(1);
                        server.WaitForPipeDrain();
                    }
                }
                catch { }
            });
        }
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static bool Send(string[] files)
    {
        AllowSetForegroundWindow(-1);
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(200);
            client.Write(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", files) + (files.Length > 0 ? "\n\n" : "\n")));
            // The answer says the files were taken, not just that something was listening.
            var answer = new byte[1];
            return client.ReadAsync(answer).AsTask() is var reading && reading.Wait(1000) && reading.Result == 1;
        }
        catch { return false; }
    }
}
