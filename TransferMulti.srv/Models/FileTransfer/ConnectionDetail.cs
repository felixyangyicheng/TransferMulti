namespace TransferMulti.srv.Models.FileTransfer;
internal class ConnectionDetail
{
    public int RoomId { get; set; }
    public SenderInfo Sender { get; set; }
    public ReceiverInfo? Receiver { get; set; }
    public DateTime ExpirationTime { get; set; }

    /// <summary>Verrou par salle : rend atomique le couple (controle « libre » / affectation du receveur).</summary>
    public object SyncRoot { get; } = new();
    public ConnectionDetail(int roomId, SenderInfo sender, ReceiverInfo? receiver, DateTime? expiration)
    {
        RoomId = roomId;
        Sender = sender;
        Receiver = receiver;
        ExpirationTime = expiration ?? DateTime.Now.AddMinutes(30);
    }
}

internal class SenderInfo
{
    public string Id { get; set; }
    public string? Offer { get; set; }
    public string? Candidate { get; set; }
    public SenderInfo(string id)
    {
        Id = id;
    }
}

internal class ReceiverInfo
{
    public string Id { get; set; }
    public string? Answer { get; set; }
    public string? Candidate { get; set; }
    public ReceiverInfo(string id)
    {
        Id = id;
    }
}
