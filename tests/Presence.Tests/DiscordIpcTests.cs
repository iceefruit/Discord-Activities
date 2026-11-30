using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using Presence.Core;
using Xunit;

namespace Presence.Tests;

public class DiscordIpcTests
{
    [Fact]
    public void EncodeFrame_WritesLittleEndianHeaderAndUtf8Payload()
    {
        const string json = "{\"v\":1,\"client_id\":\"12345\"}";
        var frame = DiscordIpcClient.EncodeFrame(0, json);

        var expectedPayload = Encoding.UTF8.GetBytes(json);
        Assert.Equal(8 + expectedPayload.Length, frame.Length);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(0, 4)));
        Assert.Equal((uint)expectedPayload.Length, BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4, 4)));
        Assert.Equal(json, Encoding.UTF8.GetString(frame, 8, expectedPayload.Length));
    }

    [Fact]
    public void ClampDiscordString_HandlesEmptySingleCharAndLongStrings()
    {
        Assert.Null(DiscordIpcClient.ClampDiscordString(null));
        Assert.Null(DiscordIpcClient.ClampDiscordString("   "));
        Assert.Equal("a ", DiscordIpcClient.ClampDiscordString("a"));

        var longInput = new string('x', 150);
        var clamped = DiscordIpcClient.ClampDiscordString(longInput);
        Assert.NotNull(clamped);
        Assert.Equal(128, clamped!.Length);
        Assert.EndsWith("...", clamped);
    }

    [Fact]
    public async Task RefreshConnectionStateAsync_DetectsClosedServerPipe_AndReconnectsWhenServerReopens()
    {
        var prefix = $"presence-test-ipc-{Guid.NewGuid():N}-";
        var pipeName = $"{prefix}0";
        var activity = new DetectedActivity(
            "vscode",
            "Visual Studio Code",
            ActivityKind.Watching,
            "Visual Studio Code",
            "In Discord RDP",
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "1576874609507049613",
            123,
            "vscode:Discord RDP");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new DiscordIpcClient(prefix, maxSlot: 0);

        using (var server1 = CreateServerPipe(pipeName))
        {
            var server1Task = HandleHandshakeAndOneActivityAsync(server1, cts.Token);
            var firstResult = await client.SetActivityAsync(activity, 1700000000, cts.Token);
            Assert.True(firstResult.Ok);
            Assert.True(client.IsConnected);
            Assert.Equal(2, await server1Task);
        }

        // Server pipe was disposed (Discord closed). Client should detect broken pipe immediately.
        var aliveAfterClose = await client.RefreshConnectionStateAsync(cts.Token);
        Assert.False(aliveAfterClose);
        Assert.False(client.IsConnected);

        // Start a new server pipe (Discord reopened) and verify client reconnects cleanly.
        using (var server2 = CreateServerPipe(pipeName))
        {
            var server2Task = HandleHandshakeAndOneActivityAsync(server2, cts.Token);
            var secondResult = await client.SetActivityAsync(activity, 1700000000, cts.Token);
            Assert.True(secondResult.Ok);
            Assert.True(client.IsConnected);
            Assert.Equal(2, await server2Task);
        }
    }

    [Fact]
    public async Task RefreshConnectionStateAsync_DisconnectsWhenServerSendsOpClose()
    {
        var prefix = $"presence-test-close-{Guid.NewGuid():N}-";
        var pipeName = $"{prefix}0";
        var activity = new DetectedActivity(
            "vscode",
            "Visual Studio Code",
            ActivityKind.Watching,
            "Visual Studio Code",
            "In Discord RDP",
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "1576874609507049613",
            123,
            "vscode:Discord RDP");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new DiscordIpcClient(prefix, maxSlot: 0);
        using var server = CreateServerPipe(pipeName);

        var serverTask = HandleHandshakeAndOneActivityAsync(server, cts.Token);
        var setResult = await client.SetActivityAsync(activity, 1700000000, cts.Token);
        Assert.True(setResult.Ok);
        Assert.Equal(2, await serverTask);

        // Server sends unsolicited OpClose (opcode 2).
        var closeFrame = DiscordIpcClient.EncodeFrame(2, "{\"code\":4000,\"message\":\"Closing\"}");
        await server.WriteAsync(closeFrame, cts.Token);
        await server.FlushAsync(cts.Token);

        var alive = await client.RefreshConnectionStateAsync(cts.Token);
        Assert.False(alive);
        Assert.False(client.IsConnected);
    }

    private static NamedPipeServerStream CreateServerPipe(string pipeName) =>
        new(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            4096,
            4096);

    private static async Task<int> HandleHandshakeAndOneActivityAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        await server.WaitForConnectionAsync(ct);

        var framesHandled = 0;
        for (var i = 0; i < 2; i++)
        {
            var header = new byte[8];
            await ReadExactAsync(server, header, ct);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            var body = new byte[length];
            if (length > 0)
            {
                await ReadExactAsync(server, body, ct);
            }

            framesHandled++;
            var reply = i == 0
                ? DiscordIpcClient.EncodeFrame(1, "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\"}")
                : DiscordIpcClient.EncodeFrame(1, "{\"cmd\":\"SET_ACTIVITY\",\"evt\":null}");
            await server.WriteAsync(reply, ct);
            await server.FlushAsync(ct);
        }

        return framesHandled;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }
}
