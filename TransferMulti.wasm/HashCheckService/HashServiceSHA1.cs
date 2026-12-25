

namespace TransferMulti.wasm.HashCheckService;
public class HashServiceSHA1 : IHashService
{
    private readonly IJSRuntime _jSRuntime;
    public HashServiceSHA1(IJSRuntime jSRuntime)
    {
        _jSRuntime = jSRuntime;
    }

    public async Task<string> ComputeHashAsync(string text, bool isToUpper)
    {
        string value;
        try
        {
            value = await _jSRuntime.InvokeAsync<string>("GetTextSHA1", text);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("L'appel JS «GetTextSHA1» a échoué (fonction indisponible).", ex);
        }
        return value.ToUpperOrLower(isToUpper);
    }

    public async Task<string> ComputeHashAsync(byte[] buffer, bool isToUpper)
    {
        string value;
        try
        {
            value = await _jSRuntime.InvokeAsync<string>("GetFileSHA1", buffer);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException("L'appel JS «GetFileSHA1» a échoué (fonction indisponible).", ex);
        }
        return value.ToUpperOrLower(isToUpper);
    }
}
