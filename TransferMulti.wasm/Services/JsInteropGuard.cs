using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace TransferMulti.wasm.Services;

/// <summary>
/// Garde d'appels JS interop (BL0016) : un echec d'appel JS (fonction absente, page en cours de
/// fermeture) ne doit pas cass silencieusement un callback SignalR ni le cycle de vie de la page.
/// L'exception est capture et journalisee ; le flux appelant continue.
/// </summary>
public static class JsInteropGuard
{
    public static async Task InvokeVoidLoggedAsync(IJSRuntime js, ILogger logger, string identifier, params object?[] args)
    {
        try
        {
            await js.InvokeVoidAsync(identifier, args);
        }
        catch (JSException ex)
        {
            logger.LogWarning(ex, "Échec de l'appel JS {Identifier}", identifier);
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("Appel JS {Identifier} annulé (composant/page fermé)", identifier);
        }
    }
}
