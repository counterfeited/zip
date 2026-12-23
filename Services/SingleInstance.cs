using System.IO.Pipes;

namespace FlowCut.Services;

public static class SingleInstance
{
    private static readonly string Name = "FlowCut." + Environment.UserName;
    private static Mutex? _mutex;

    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(true, @"Local\" + Name, out bool created);
        return created;
    }

    public static void Listen(Action<string[]> onFiles) => Task.Run(async () =>
    {
        while (true)
        {
            var server = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync();
            _ = Task.Run(async () =>
            {
                using (server)
                using (var reader = new StreamReader(server))
                {
                    var files = new List<string>();
                    string? line;
                    while ((line = await reader.ReadLineAsync()) != null) if (line.Length > 0) files.Add(line);
                    onFiles(files.ToArray());
                }
            });
        }
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public static void Send(string[] files)
    {
        AllowSetForegroundWindow(-1);
        for (int i = 0; i < 100; i++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out);
                client.Connect(200);
                using var writer = new StreamWriter(client);
                foreach (var f in files) writer.WriteLine(f);
                writer.WriteLine();
                return;
            }
            catch { Thread.Sleep(50); }
        }
    }
}