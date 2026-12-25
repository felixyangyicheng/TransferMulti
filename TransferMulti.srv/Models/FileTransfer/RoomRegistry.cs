using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace TransferMulti.srv.Models.FileTransfer;

/// <summary>Options de la section de configuration « Rooms ».</summary>
public sealed class RoomOptions
{
    /// <summary>Duree de vie d'une salle sans activite, en minutes.</summary>
    public int ExpirationMinutes { get; set; } = 5;

    /// <summary>Identifiant minimal inclus des salles a 4 chiffres.</summary>
    public int MinRoomId { get; set; } = 1000;

    /// <summary>Identifiant maximal inclus.</summary>
    public int MaxRoomId { get; set; } = 9998;
}

/// <summary>
/// Registre des salles de transfert : etat partagé entre connexions hub, verrouille par salle
/// pour une jointure atomique, expire a la configuration. Singleton DI : le hub (instance par
/// message) ne porte plus d'etat statique, ce qui rend chaque test isolable sans reflexion.
/// </summary>
public sealed class RoomRegistry
{
    private readonly ConcurrentDictionary<int, ConnectionDetail> _rooms = new();
    private readonly RoomOptions _options;

    public RoomRegistry(IOptions<RoomOptions> options) => _options = options.Value;

    public int Count => _rooms.Count;

    /// <summary>Cree une salle avec l'emetteur courant ; relance le ramasse-miettes d'expiration.</summary>
    public int Create(string senderConnectionId)
    {
        CleanExpired();

        while (true)
        {
            var roomId = Random.Shared.Next(_options.MinRoomId, _options.MaxRoomId + 1);
            var room = new ConnectionDetail(roomId, new SenderInfo(senderConnectionId), null, DateTime.Now.AddMinutes(_options.ExpirationMinutes));

            // La simultaneite des transferts ne doit pas etre bloquee par la creation de salle :
            // TryAdd garantit un identifiant unique sans serialiser tout le registre.
            if (_rooms.TryAdd(roomId, room))
            {
                return roomId;
            }
        }
    }

    public ConnectionDetail? Find(int roomId) => _rooms.TryGetValue(roomId, out var room) ? room : null;

    /// <summary>Occupe la place du receveur de facon atomique. Faux si la salle a disparu ou est prise.</summary>
    public bool TryAttachReceiver(int roomId, string receiverConnectionId)
    {
        if (!_rooms.TryGetValue(roomId, out var room))
        {
            return false;
        }

        lock (room.SyncRoot)
        {
            if (room.Receiver is not null)
            {
                return false;
            }

            room.Receiver = new ReceiverInfo(receiverConnectionId);
            room.ExpirationTime = DateTime.Now.AddMinutes(_options.ExpirationMinutes);
            return true;
        }
    }

    /// <summary>Depart de l'emetteur : la salle entiere est retiree. Depart du receveur : place liberee.</summary>
    public void OnDisconnected(string connectionId)
    {
        foreach (var (roomId, room) in _rooms)
        {
            lock (room.SyncRoot)
            {
                if (room.Sender.Id == connectionId)
                {
                    _rooms.TryRemove(roomId, out _);
                }
                else if (room.Receiver?.Id == connectionId)
                {
                    room.Receiver = null;
                    room.ExpirationTime = DateTime.Now.AddMinutes(_options.ExpirationMinutes);
                }
            }
        }
    }

    public void CleanExpired()
    {
        var expiredIds = _rooms
            .Where(x => x.Value.ExpirationTime < DateTime.Now)
            .Select(x => x.Key)
            .ToList();

        foreach (var id in expiredIds)
        {
            _rooms.TryRemove(id, out _);
        }
    }
}
