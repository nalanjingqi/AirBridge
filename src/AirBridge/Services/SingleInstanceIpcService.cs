using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AirBridge.Services;

public sealed class IpcMessage
{
    public string Action { get; set; } = "activate"; // "activate" or "send"
    public List<string> Paths { get; set; } = new();
}

/// <summary>
/// Single-instance Mutex + Named Pipe IPC server so Windows Explorer right-click "--send"
/// immediately hands files to the already-running AirBridge window without launching duplicate instances.
/// </summary>
public sealed class SingleInstanceIpcService : IDisposable
{
    public const string DefaultPipeName = "AirBridge_SingleInstance_Pipe_v1";
    private const string MutexName = "Local\\AirBridge_SingleInstance_Mutex_v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public event Action<IpcMessage>? MessageReceived;

    public SingleInstanceIpcService(string pipeName = DefaultPipeName)
    {
        _pipeName = pipeName;
    }

    public bool TryAcquirePrimaryInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, name: MutexName, createdNew: out bool createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            return false;
        }
        return true;
    }

    public void StartListening()
    {
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public static bool TrySendToRunningInstance(IpcMessage message, string pipeName = DefaultPipeName, int timeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);
            string json = JsonSerializer.Serialize(message, JsonOptions);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static List<string> ExtractSendPathsFromArgs(string[] args)
    {
        var paths = new List<string>();
        if (args == null || args.Length == 0) return paths;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (string.Equals(a, "--send", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                string next = args[++i];
                if (!string.IsNullOrWhiteSpace(next)) paths.Add(next);
            }
            else if (!a.StartsWith("--", StringComparison.Ordinal) && (File.Exists(a) || Directory.Exists(a)))
            {
                paths.Add(a);
            }
        }
        return paths;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                // Handle client payload on a separate task so simultaneous multi-select Explorer invocations don't block
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct), ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                try { await Task.Delay(150, ct); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                string json = await reader.ReadToEndAsync(ct);
                if (string.IsNullOrWhiteSpace(json)) return;

                var msg = JsonSerializer.Deserialize<IpcMessage>(json, JsonOptions);
                if (msg != null)
                {
                    MessageReceived?.Invoke(msg);
                }
            }
            catch
            {
                // Ignore malformed IPC payload
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        if (_mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
            _mutex = null;
        }
    }
}
