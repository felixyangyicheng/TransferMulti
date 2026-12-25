namespace TransferMulti.srv.Models.FileTransfer;

/// <summary>
/// Reglages de la salle de transfert, alimentes par la section de configuration « Rooms ».
/// Statique par conception : le hub SignalR est instancie par message et l'etat des salles
/// est deja statique; les tests unitaires peuvent remplacer ces valeurs librement.
/// </summary>
public sealed class RoomSettings
{
    public static RoomSettings Default { get; } = new();

    /// <summary>Current instance used by <see cref="Hubs.FileTransferHub"/>.</summary>
    public static RoomSettings Active { get; set; } = new();

    /// <summary>Duree de vie d'une salle sans activite, en minutes (expiration + rafraichissement).</summary>
    public int ExpirationMinutes { get; init; } = 5;

    /// <summary>Identifiant minimal inclus des salles a 4 chiffres.</summary>
    public int MinRoomId { get; init; } = 1000;

    /// <summary>Identifiant maximal inclus.</summary>
    public int MaxRoomId { get; init; } = 9998;

    public static void ResetToDefault() => Active = new RoomSettings();
}
