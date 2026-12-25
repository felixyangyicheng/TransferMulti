using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using TransferMulti.wasm.Enums;
using TransferMulti.wasm.Models;
using TransferMulti.wasm.Services;

namespace TransferMulti.wasm.Test;

/// <summary>
/// Tests du contrat JS -> C# du canal WebRTC : les noms [JSInvokable] et la route des
/// evenements vers la page sont la seule colle entre file-transfer.js et le client.
/// Le HubConnection n'est pas utilise par ces callbacks, un null! suffit.
/// </summary>
public sealed class WebRtcSignalingChannelTests
{
    private static WebRtcSignalingChannel CreateChannel(WebRtcRole role)
        => new(null!, new RecordingJsRuntime(), "stun:test", role, NullLogger.Instance);

    [Fact]
    public void IceCandidateHubMethod_DependsOnRole()
    {
        Assert.Equal("SendSenderIceCandidate", WebRtcSignalingChannel.GetIceCandidateHubMethod(WebRtcRole.Sender));
        Assert.Equal("SendReceiverIceCandidate", WebRtcSignalingChannel.GetIceCandidateHubMethod(WebRtcRole.Receiver));
    }

    [Fact]
    public async Task FileSending_ForwardsProgressToSubscriber()
    {
        var channel = CreateChannel(WebRtcRole.Sender);
        var received = new List<(string, int)>();
        channel.SendProgress += (fileId, remaining) =>
        {
            received.Add((fileId, remaining));
            return Task.CompletedTask;
        };

        await channel.FileSending("file-1", 4096);

        Assert.Equal([("file-1", 4096)], received);
    }

    [Fact]
    public async Task FileSent_ForwardsCompletion()
    {
        var channel = CreateChannel(WebRtcRole.Sender);
        var completed = new List<string>();
        channel.SendComplete += fileId =>
        {
            completed.Add(fileId);
            return Task.CompletedTask;
        };

        await channel.FileSent("file-1");
        await channel.FileSent("file-2");

        Assert.Equal(["file-1", "file-2"], completed);
    }

    [Fact]
    public async Task ReceiverCallbacks_ForwardMetadataDataAndEnd()
    {
        var channel = CreateChannel(WebRtcRole.Receiver);
        var events = new List<string>();
        channel.FileMetadataArrived += (fileId, meta) =>
        {
            events.Add($"meta:{fileId}:{meta}");
            return Task.CompletedTask;
        };
        channel.FileDataArrived += (buffer, fileId) =>
        {
            events.Add($"data:{fileId}:{buffer.Length}");
            return Task.CompletedTask;
        };
        channel.FileReceiveComplete += fileId =>
        {
            events.Add($"end:{fileId}");
            return Task.CompletedTask;
        };

        await channel.FileInfoReceived("f1", "{}");
        await channel.FileReceivingWithWebRTC([1, 2, 3], "f1");
        await channel.FileReceivedWithWebRTC("f1");

        Assert.Equal(["meta:f1:{}", "data:f1:3", "end:f1"], events);
    }

    [Fact]
    public void WebRtcConnectionEstablished_RaisesPeerConnected()
    {
        var channel = CreateChannel(WebRtcRole.Sender);
        var raised = 0;
        channel.PeerConnected += () => raised++;

        channel.WebRtcConnectionEstablished();

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task CallbacksWithoutSubscribers_DoNotThrow()
    {
        var channel = CreateChannel(WebRtcRole.Sender);

        channel.WebRtcConnectionEstablished();
        var tasks = new[]
        {
            channel.FileSending("f", 1),
            channel.FileSent("f"),
            channel.FileInfoReceived("f", "m"),
            channel.FileReceivingWithWebRTC([], "f"),
            channel.FileReceivedWithWebRTC("f"),
        };

        await Task.WhenAll(tasks);
    }

    /// <summary>Le canal n'appelle jamais l'IAuxJSRuntime dans les callbacks testes ici.</summary>
    #pragma warning disable BL0016 // idem : le stub implemente l'interface, il n'est pas un site d'appel
    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public List<string> CalledIdentifiers { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            CalledIdentifiers.Add(identifier);
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);
    #pragma warning restore BL0016
    }
}
