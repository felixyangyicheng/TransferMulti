using Microsoft.AspNetCore.SignalR;
using TransferMulti.srv.Models.FileTransfer;

namespace TransferMulti.srv.Hubs;

public class FileTransferHub : Hub
{
    private readonly RoomRegistry _rooms;

    public FileTransferHub(RoomRegistry rooms) => _rooms = rooms;

    [HubMethodName("CreateConversation")]
    public Task<int> CreateConversationAsync()
        => Task.FromResult(_rooms.Create(Context.ConnectionId));

    [HubMethodName("JoinConversation")]
    public async Task<string> JoinConversationAsync(int conversationId)
    {
        _rooms.CleanExpired();

        var connection = _rooms.Find(conversationId);
        if (connection is null)
            return "对话不存在";

        if (!_rooms.TryAttachReceiver(conversationId, Context.ConnectionId))
            return "对话已被占用";

        await Clients.Client(connection.Sender.Id).SendAsync("ReceiverJoined", conversationId);
        return "ok";
    }

    [HubMethodName("SendSenderIceCandidate")]
    public async Task<string> SendSenderIceCandidateAsync(int conversationId, string candidate)
    {
        var connection = _rooms.Find(conversationId);
        if (connection is null)
            return "对话不存在";

        if (connection.Receiver == null)
            return "接收方未加入";

        await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveSenderIceCandidate", candidate);
        return "ok";
    }

    [HubMethodName("SendReceiverIceCandidate")]
    public async Task<string> SendReceiverIceCandidateAsync(int conversationId, string candidate)
    {
        var connection = _rooms.Find(conversationId);
        if (connection is null)
            return "对话不存在";

        await Clients.Client(connection.Sender.Id).SendAsync("ReceiveReceiverIceCandidate", candidate);
        return "ok";
    }

    [HubMethodName("SendOffer")]
    public async Task<string> SendOfferAsync(int conversationId, string offer)
    {
        var connection = _rooms.Find(conversationId);
        if (connection is null || connection.Receiver == null)
            return "对话不存在";

        await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveOffer", offer);
        return "ok";
    }

    [HubMethodName("SendAnswer")]
    public async Task<string> SendAnswerAsync(int conversationId, string answer)
    {
        var connection = _rooms.Find(conversationId);
        if (connection is null)
            return "对话不存在";

        await Clients.Client(connection.Sender.Id).SendAsync("ReceiveAnswer", answer);
        return "ok";
    }

    [HubMethodName("SwitchConnectionType")]
    public async Task<string> SwitchConnectionTypeAsync(int conversationId)
    {
        var connection = _rooms.Find(conversationId);
        if (connection is null)
            return "对话不存在";

        if (connection.Receiver == null)
            return "接收方未加入";

        await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveSwitchConnectionType");
        return "ok";
    }

    [HubMethodName("SendFileInfo")]
    public async Task SendFileInfoAsync(int conversationId, string fileId, string fileInfo)
    {
        var connection = _rooms.Find(conversationId);
        if (connection?.Receiver is not null)
        {
            await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveFileInfo", fileId, fileInfo);
        }
    }

    [HubMethodName("SendFile")]
    public async Task SendFileAsync(int conversationId, string fileId, byte[] buffer)
    {
        var connection = _rooms.Find(conversationId);
        if (connection?.Receiver is not null)
        {
            // Le hub relaie les chunks avec leur fileId.
            // Les messages de plusieurs fichiers peuvent donc s'entrelacer sans être confondus côté client.
            await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveFile", fileId, buffer);
        }
    }

    [HubMethodName("SendFileSent")]
    public async Task SendFileSentAsync(int conversationId, string fileId)
    {
        var connection = _rooms.Find(conversationId);
        if (connection?.Receiver is not null)
        {
            await Clients.Client(connection.Receiver.Id).SendAsync("ReceiveFileSent", fileId);
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // Nettoyage a la deconnexion : le depart de l'emetteur invalide la salle entiere,
        // celui du receveur libere la place pour une nouvelle jointure. Sans cela, une salle
        // orpheline resterait reservee jusqu'a son expiration.
        _rooms.OnDisconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
