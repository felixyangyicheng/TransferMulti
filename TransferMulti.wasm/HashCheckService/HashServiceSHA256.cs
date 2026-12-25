

namespace TransferMulti.wasm.HashCheckService;
public class HashServiceSHA256 : IHashService
{
    private readonly IJSRuntime _jSRuntime;
    public HashServiceSHA256(IJSRuntime jSRuntime)
    {
        _jSRuntime = jSRuntime;
    }

    public async Task<string> ComputeHashAsync(string text, bool isToUpper)
    {
        string value;
        try
        {
            value = await _jSRuntime.InvokeAsync<string>("GetTextSHA256", text);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("L'appel JS «GetTextSHA256» a échoué (fonction indisponible).", ex);
        }
        return value.ToUpperOrLower(isToUpper);
    }

    public async Task<string> ComputeHashAsync(byte[] buffer, bool isToUpper)
    {
        string value;
        try
        {
            value = await _jSRuntime.InvokeAsync<string>("GetFileSHA256", buffer);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("L'appel JS «GetFileSHA256» a échoué (fonction indisponible).", ex);
        }
        return value.ToUpperOrLower(isToUpper);
    }
}
