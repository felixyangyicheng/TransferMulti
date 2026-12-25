using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace TransferMulti.wasm.Services;

public enum WebRtcRole
{
    Sender,
    Receiver,
}

/// <summary>
/// Canal de signalisation WebRTC partage par l'emetteur et le recepteur : connexion au hub,
/// echanges ICE/Offer/Answer avec le module JS file-transfer.js, et remontee des evenements
/// metier (progression, fin de transfert) vers la page. L'objet passe a initialization() est
/// cette instance : les [JSInvokable] doivent porter exactement les noms appels par le JS.
/// </summary>
public sealed class WebRtcSignalingChannel : IDisposable
{
    private readonly HubConnection _hub;
    private readonly IJSRuntime _jsRuntime;
    private readonly string _stunServer;
    private readonly WebRtcRole _role;
    private readonly ILogger _logger;
    private DotNetObjectReference<WebRtcSignalingChannel>? _selfRef;

    public WebRtcSignalingChannel(
        HubConnection hub,
        IJSRuntime jsRuntime,
        string stunServer,
        WebRtcRole role,
        ILogger logger)
    {
        _hub = hub;
        _jsRuntime = jsRuntime;
        _stunServer = stunServer;
        _role = role;
        _logger = logger;
    }

    public HubConnection Hub => _hub;

    /// <summary>Identifiant de salle ; doit etre positionne avant les echanges ICE.</summary>
    public int RoomId { get; set; }

    /// <summary>Options de transport optionnelles transmises au module JS (null = defauts JS).</summary>
    public object? JsInitTransportOptions { get; init; }

    public event Action? PeerConnected;
    public event Func<string, int, Task>? SendProgress;
    public event Func<string, Task>? SendComplete;
    public event Func<string, string, Task>? FileMetadataArrived;
    public event Func<byte[], string, Task>? FileDataArrived;
    public event Func<string, Task>? FileReceiveComplete;
    public event Func<string, long, Task>? ChunkStreamedProgress;
    public event Func<string, string?, Task>? StreamVerificationArrived;

    /// <summary>Branche les evenements de signalisation, demarre le hub et initialise le module JS.</summary>
    public async Task StartAsync()
    {
        if (_role == WebRtcRole.Sender)
        {
            _hub.On<string>("ReceiveReceiverIceCandidate", candidate =>
            {
                _logger.LogDebug("收到接收方 ICE 候选");
                return InvokeJsLoggedAsync("receiveIceCandidate", candidate);
            });
            _hub.On<string>("ReceiveAnswer", answer =>
            {
                _logger.LogDebug("收到 WebRTC Answer");
                return InvokeJsLoggedAsync("receiveAnswer", answer);
            });
        }
        else
        {
            _hub.On<string>("ReceiveSenderIceCandidate", candidate =>
            {
                _logger.LogDebug("收到发送方 ICE 候选");
                return InvokeJsLoggedAsync("receiveIceCandidate", candidate);
            });
            _hub.On<string>("ReceiveOffer", offer =>
            {
                _logger.LogDebug("收到 WebRTC Offer");
                return InvokeJsLoggedAsync("createReceiverConnection", offer);
            });
        }

        await _hub.StartAsync();

        _selfRef = DotNetObjectReference.Create(this);
        await InvokeJsLoggedAsync("initialization", _selfRef, _stunServer, JsInitTransportOptions);
    }

    /// <summary>Cote emetteur : declenche l'offer WebRTC (appele quand le receveur rejoint la salle).</summary>
    public Task StartSenderNegotiationAsync() => InvokeJsLoggedAsync("createSenderConnection");

    /// <summary>Contrat hub verrouille par test : la methode ICE relayee depend du role.</summary>
    public static string GetIceCandidateHubMethod(WebRtcRole role)
        => role == WebRtcRole.Sender ? "SendSenderIceCandidate" : "SendReceiverIceCandidate";

    private Task InvokeJsLoggedAsync(string identifier, params object?[] args)
        => JsInteropGuard.InvokeVoidLoggedAsync(_jsRuntime, _logger, identifier, args);

    // ---- callbacks JS (nom = contrat avec file-transfer.js) ----

    [JSInvokable]
    public async Task SendIceCandidateToServer(string candidate)
    {
        _logger.LogDebug("发送 ICE 候选到服务器");
        var hubMethod = GetIceCandidateHubMethod(_role);
        var result = await _hub.InvokeAsync<string>(hubMethod, RoomId, candidate);
        _logger.LogDebug("服务器响应: {Result}", result);
    }

    [JSInvokable]
    public async Task SendOfferToServer(string offer)
    {
        _logger.LogDebug("发送 WebRTC Offer");
        var result = await _hub.InvokeAsync<string>("SendOffer", RoomId, offer);
        _logger.LogDebug("服务器响应: {Result}", result);
    }

    [JSInvokable]
    public async Task SendAnswerToServer(string answer)
    {
        _logger.LogDebug("发送 WebRTC Answer");
        var result = await _hub.InvokeAsync<string>("SendAnswer", RoomId, answer);
        _logger.LogDebug("服务器响应: {Result}", result);
    }

    [JSInvokable]
    public void WebRtcConnectionEstablished()
    {
        _logger.LogInformation("WebRTC 连接已建立");
        PeerConnected?.Invoke();
    }

    [JSInvokable]
    public Task FileSending(string fileId, int remainingBytes)
        => SendProgress?.Invoke(fileId, remainingBytes) ?? Task.CompletedTask;

    [JSInvokable]
    public Task FileSent(string fileId)
        => SendComplete?.Invoke(fileId) ?? Task.CompletedTask;

    [JSInvokable]
    public Task FileInfoReceived(string fileId, string fileInfo)
        => FileMetadataArrived?.Invoke(fileId, fileInfo) ?? Task.CompletedTask;

    [JSInvokable]
    public Task FileReceivingWithWebRTC(byte[] buffer, string fileId)
        => FileDataArrived?.Invoke(buffer, fileId) ?? Task.CompletedTask;

    [JSInvokable]
    public Task FileReceivedWithWebRTC(string fileId)
        => FileReceiveComplete?.Invoke(fileId) ?? Task.CompletedTask;

    /// <summary>Progression d'un fichier ecrit en flux disque (JS -> C#, sans les donnes).</summary>
    [JSInvokable]
    public Task FileChunkStreamed(string fileId, long receivedBytes)
        => ChunkStreamedProgress?.Invoke(fileId, receivedBytes) ?? Task.CompletedTask;

    /// <summary>SHA-1 re-hache depuis le disque par le JS apres fermeture du flux (null = echec).</summary>
    [JSInvokable]
    public Task FileStreamVerified(string fileId, string? sha1)
        => StreamVerificationArrived?.Invoke(fileId, sha1) ?? Task.CompletedTask;

    public void Dispose()
    {
        _selfRef?.Dispose();
    }
}
