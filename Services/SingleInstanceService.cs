using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace EzShare.Services;

public class InstanceCommandMessage
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "activate"; // activate | quick-send

    [JsonPropertyName("targetDeviceId")]
    public string TargetDeviceId { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";
}

public class SingleInstanceService : IDisposable
{
    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsPrimaryInstance { get; private set; }

    public event Action<InstanceCommandMessage>? CommandReceived;

    public SingleInstanceService()
    {
        var safeUser = SanitizeName(Environment.UserName);
        _mutexName = $"Local\\EzShare_SingleInstance_{safeUser}";
        _pipeName = $"EzShare_IPC_{safeUser}";
    }

    public bool TryAcquirePrimary()
    {
        try
        {
            _mutex = new Mutex(true, _mutexName, out bool createdNew);
            IsPrimaryInstance = createdNew;
            return createdNew;
        }
        catch
        {
            IsPrimaryInstance = true;
            return true;
        }
    }

    public void StartListening()
    {
        if (!IsPrimaryInstance) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await Task.Factory.FromAsync(server.BeginWaitForConnection, server.EndWaitForConnection, null);
                    if (token.IsCancellationRequested) break;

                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var payload = await reader.ReadToEndAsync();
                    if (!string.IsNullOrWhiteSpace(payload))
                    {
                        var msg = JsonSerializer.Deserialize<InstanceCommandMessage>(payload);
                        if (msg != null)
                        {
                            CommandReceived?.Invoke(msg);
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    await Task.Delay(120);
                }
            }
        });
    }

    public bool SendToPrimaryInstance(InstanceCommandMessage message, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect(timeoutMs);
            var json = JsonSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeName(string raw)
    {
        var sb = new StringBuilder();
        foreach (char c in raw ?? "user")
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.Length > 0 ? sb.ToString() : "user";
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try
        {
            if (IsPrimaryInstance && _mutex != null)
            {
                _mutex.ReleaseMutex();
            }
            _mutex?.Dispose();
        }
        catch { }
    }
}
