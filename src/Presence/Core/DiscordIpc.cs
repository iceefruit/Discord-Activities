using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Presence.Core;

internal interface IDiscordIpcClient : IDisposable
{
    bool IsConnected { get; }
    Task<bool> RefreshConnectionStateAsync(CancellationToken ct);
    Task<(bool Ok, string StatusMessage)> SetActivityAsync(DetectedActivity activity, long startUnixSeconds, CancellationToken ct);
    Task ClearActivityAsync(CancellationToken ct);
}

public sealed class DiscordIpcClient : IDiscordIpcClient
{
    private const uint OpHandshake = 0;
    private const uint OpFrame = 1;
    private const uint OpClose = 2;
    private const uint OpPing = 3;
    private const uint OpPong = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _pipeNamePrefix;
    private readonly int _maxSlot;
    private NamedPipeClientStream? _pipe;
    private string _connectedClientId = string.Empty;

    public DiscordIpcClient()
        : this("discord-ipc-", 9)
    {
    }

    internal DiscordIpcClient(string pipeNamePrefix, int maxSlot)
    {
        _pipeNamePrefix = string.IsNullOrWhiteSpace(pipeNamePrefix) ? "discord-ipc-" : pipeNamePrefix;
        _maxSlot = Math.Max(0, maxSlot);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekNamedPipe(
        SafePipeHandle hNamedPipe,
        nint lpBuffer,
        uint nBufferSize,
        nint lpBytesRead,
        out uint lpTotalBytesAvail,
        nint lpBytesLeftThisMessage);

    public bool IsConnected => _pipe is { IsConnected: true };
    public string ConnectedClientId => _connectedClientId;

    public static byte[] EncodeFrame(uint opcode, string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), (uint)payload.Length);
        payload.CopyTo(frame, 8);
        return frame;
    }

    public static string? ClampDiscordString(string? input, int maxLength = 128)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var trimmed = input.Trim();
        if (trimmed.Length == 1)
        {
            return trimmed + " ";
        }

        if (trimmed.Length > maxLength)
        {
            return trimmed[..(maxLength - 3)] + "...";
        }

        return trimmed;
    }

    public async Task<(bool Ok, string StatusMessage)> SetActivityAsync(
        DetectedActivity activity,
        long startUnixSeconds,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(activity.ClientId))
            {
                DisconnectLocked();
                return (false, "No Client ID configured");
            }

            var ensure = await EnsureConnectedLockedAsync(activity.ClientId, ct).ConfigureAwait(false);
            if (!ensure.Ok)
            {
                return ensure;
            }

            var details = ClampDiscordString(activity.Details);
            var state = ClampDiscordString(activity.State);
            var largeImage = string.IsNullOrWhiteSpace(activity.LargeImage) ? null : activity.LargeImage.Trim();
            var largeText = largeImage is not null ? ClampDiscordString(activity.LargeText) : null;
            var smallImage = string.IsNullOrWhiteSpace(activity.SmallImage) ? null : activity.SmallImage.Trim();
            var smallText = smallImage is not null ? ClampDiscordString(activity.SmallText) : null;

            Dictionary<string, object?>? assets = null;
            if (largeImage is not null || smallImage is not null)
            {
                assets = new Dictionary<string, object?>();
                if (largeImage is not null) assets["large_image"] = largeImage;
                if (largeText is not null) assets["large_text"] = largeText;
                if (smallImage is not null) assets["small_image"] = smallImage;
                if (smallText is not null) assets["small_text"] = smallText;
            }

            object timestamps = activity.StartUnixOverride.HasValue &&
                                activity.EndUnixSeconds.HasValue &&
                                activity.EndUnixSeconds.Value > activity.StartUnixOverride.Value
                ? new { start = activity.StartUnixOverride.Value, end = activity.EndUnixSeconds.Value }
                : new { start = startUnixSeconds };

            var actPayload = new Dictionary<string, object?>
            {
                ["type"] = (int)activity.Kind,
                ["status_display_type"] = activity.StatusDisplayType,
                ["details"] = details,
                ["state"] = state,
                ["timestamps"] = timestamps,
                ["assets"] = assets
            };

            var command = new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = Environment.ProcessId,
                    activity = actPayload
                },
                nonce = Guid.NewGuid().ToString("N")
            };

            await SendAndReadFrameLockedAsync(OpFrame, JsonSerializer.Serialize(command, JsonOptions), ct).ConfigureAwait(false);
            return (true, "Connected");
        }
        catch (Exception ex)
        {
            DisconnectLocked();
            return (false, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearActivityAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pipe is not { IsConnected: true })
            {
                return;
            }

            var command = new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = Environment.ProcessId,
                    activity = (object?)null
                },
                nonce = Guid.NewGuid().ToString("N")
            };

            await SendAndReadFrameLockedAsync(OpFrame, JsonSerializer.Serialize(command, JsonOptions), ct).ConfigureAwait(false);
        }
        catch
        {
            DisconnectLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RefreshConnectionStateAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pipe is null || !_pipe.IsConnected || _pipe.SafePipeHandle.IsInvalid || _pipe.SafePipeHandle.IsClosed)
            {
                DisconnectLocked();
                return false;
            }

            for (var i = 0; i < 8; i++)
            {
                if (!PeekNamedPipe(_pipe.SafePipeHandle, 0, 0, 0, out var available, 0))
                {
                    DisconnectLocked();
                    return false;
                }

                if (available < 8)
                {
                    return true;
                }

                var (respOpcode, body) = await ReadFrameLockedAsync(500, ct).ConfigureAwait(false);
                if (respOpcode == OpClose)
                {
                    DisconnectLocked();
                    return false;
                }

                if (respOpcode == OpPing)
                {
                    var pong = EncodeFrame(OpPong, body);
                    await _pipe.WriteAsync(pong, ct).ConfigureAwait(false);
                    await _pipe.FlushAsync(ct).ConfigureAwait(false);
                }
            }

            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            DisconnectLocked();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(bool Ok, string Message)> EnsureConnectedLockedAsync(string clientId, CancellationToken ct)
    {
        if (_pipe is { IsConnected: true } && string.Equals(_connectedClientId, clientId, StringComparison.Ordinal))
        {
            return (true, "Connected");
        }

        DisconnectLocked();

        for (var slot = 0; slot <= _maxSlot; slot++)
        {
            ct.ThrowIfCancellationRequested();
            var pipe = new NamedPipeClientStream(".", $"{_pipeNamePrefix}{slot}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(250, ct).ConfigureAwait(false);
                _pipe = pipe;

                var handshake = JsonSerializer.Serialize(new { v = 1, client_id = clientId });
                var (op, body) = await SendAndReadFrameLockedAsync(OpHandshake, handshake, ct).ConfigureAwait(false);

                if (op == OpClose || body.Contains("\"ERROR\"", StringComparison.OrdinalIgnoreCase))
                {
                    DisconnectLocked();
                    return (false, "Discord rejected Client ID");
                }

                _connectedClientId = clientId;
                return (true, "Connected");
            }
            catch
            {
                pipe.Dispose();
                _pipe = null;
                _connectedClientId = string.Empty;
            }
        }

        return (false, "Waiting for Discord");
    }

    private async Task<(uint Opcode, string Json)> SendAndReadFrameLockedAsync(uint opcode, string json, CancellationToken ct)
    {
        if (_pipe is null || !_pipe.IsConnected)
        {
            throw new IOException("Discord IPC pipe is not connected.");
        }

        var frame = EncodeFrame(opcode, json);
        await _pipe.WriteAsync(frame, ct).ConfigureAwait(false);
        await _pipe.FlushAsync(ct).ConfigureAwait(false);

        return await ReadFrameLockedAsync(2500, ct).ConfigureAwait(false);
    }

    private async Task<(uint Opcode, string Json)> ReadFrameLockedAsync(int timeoutMs, CancellationToken ct)
    {
        if (_pipe is null || !_pipe.IsConnected)
        {
            throw new IOException("Discord IPC pipe is not connected.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));

        var header = new byte[8];
        await ReadExactAsync(_pipe, header, timeoutCts.Token).ConfigureAwait(false);

        var respOpcode = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
        if (length > 1024 * 1024)
        {
            throw new InvalidDataException("Discord IPC frame too large.");
        }

        var payload = new byte[length];
        if (length > 0)
        {
            await ReadExactAsync(_pipe, payload, timeoutCts.Token).ConfigureAwait(false);
        }

        return (respOpcode, Encoding.UTF8.GetString(payload));
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Discord IPC pipe closed.");
            }

            offset += read;
        }
    }

    private void DisconnectLocked()
    {
        _connectedClientId = string.Empty;
        if (_pipe is not null)
        {
            try
            {
                _pipe.Dispose();
            }
            catch
            {
                // Ignore dispose errors on broken pipe.
            }

            _pipe = null;
        }
    }

    public void Dispose()
    {
        DisconnectLocked();
        _gate.Dispose();
    }
}
