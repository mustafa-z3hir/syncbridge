using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Host;

/// <summary>
/// Wraps a single authenticated WebSocket connection from a phone, providing
/// a single-writer send queue, 2 MiB frame limit, and 60s silence detection.
/// </summary>
public sealed class DeviceConnection : IAsyncDisposable
{
    private readonly WebSocket _socket;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<(WebSocketMessageType Type, byte[] Data)> _sendQueue;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _closeLock = new(1, 1);
    private int _closed;

    public DeviceConnection(
        string deviceId,
        WebSocket socket,
        string remoteAddress,
        TimeProvider? timeProvider = null)
    {
        DeviceId = deviceId;
        _socket = socket;
        RemoteAddress = remoteAddress;
        _timeProvider = timeProvider ?? TimeProvider.System;
        LastMessageAt = _timeProvider.GetUtcNow();
        _sendQueue = Channel.CreateUnbounded<(WebSocketMessageType, byte[])>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    }

    public string DeviceId { get; }
    public string RemoteAddress { get; }
    public DateTimeOffset LastMessageAt { get; private set; }
    public bool IsOpen => _closed == 0 && _socket.State == WebSocketState.Open;

    public void Touch() => LastMessageAt = _timeProvider.GetUtcNow();

    public ValueTask EnqueueJsonAsync<T>(T message, CancellationToken ct = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
        return EnqueueFrameAsync(WebSocketMessageType.Text, json, ct);
    }

    public ValueTask EnqueueBinaryAsync(byte[] data, CancellationToken ct = default)
    {
        return EnqueueFrameAsync(WebSocketMessageType.Binary, data, ct);
    }

    private ValueTask EnqueueFrameAsync(WebSocketMessageType type, byte[] data, CancellationToken ct)
    {
        if (_closed != 0)
            return ValueTask.CompletedTask;

        return _sendQueue.Writer.WriteAsync((type, data), ct);
    }

    public async Task RunSendLoopAsync()
    {
        try
        {
            await foreach (var (type, data) in _sendQueue.Reader.ReadAllAsync(_cts.Token))
            {
                if (_socket.State != WebSocketState.Open)
                    break;

                await _socket.SendAsync(data, type, endOfMessage: true, _cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
    }

    public static async Task<(WebSocketMessageType? MessageType, byte[]? Payload, bool TooBig)> ReceiveFullMessageAsync(
        WebSocket socket,
        int maxBytes,
        CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        using var ms = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return (WebSocketMessageType.Close, null, false);
                }

                if (ms.Length + result.Count > maxBytes)
                {
                    return (result.MessageType, null, true);
                }

                ms.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return (result.MessageType, ms.ToArray(), false);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task CloseAsync(int closeCode, string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        _sendQueue.Writer.TryComplete();

        await _closeLock.WaitAsync();
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await _socket.CloseOutputAsync((WebSocketCloseStatus)closeCode, reason, timeout.Token);
                }
                catch
                {
                    try { _socket.Abort(); } catch { }
                }
            }
        }
        finally
        {
            _closeLock.Release();
            _cts.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync((int)WebSocketCloseStatus.NormalClosure, "Disposing");
        _cts.Dispose();
        _closeLock.Dispose();
        _socket.Dispose();
    }
}
