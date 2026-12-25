using Microsoft.JSInterop;
using TransferMulti.wasm.HashCheckService;

namespace TransferMulti.wasm.Test;

/// <summary>
/// Les services de hash sont la colle C# -> crypto-js-inner.js : ces tests verrouillent
/// les identifiants JS appelles (contrat avec window.GetXxx) et l'enrobage d'erreurs.
/// </summary>
public sealed class HashServiceTests
{
    [Theory]
    [InlineData("MD5", "GetTextMD5", "GetFileMD5")]
    [InlineData("SHA1", "GetTextSHA1", "GetFileSHA1")]
    [InlineData("SHA256", "GetTextSHA256", "GetFileSHA256")]
    public async Task ComputeHashAsync_CallsExpectedJsFunction(string algo, string textFn, string fileFn)
    {
        var js = new StubJsRuntime("abcd");
        IHashService service = algo switch
        {
            "MD5" => new HashServiceMD5(js),
            "SHA1" => new HashServiceSHA1(js),
            _ => new HashServiceSHA256(js),
        };

        var textHash = await service.ComputeHashAsync("texte", isToUpper: false);
        var fileHash = await service.ComputeHashAsync([1, 2, 3], isToUpper: false);

        Assert.Equal("abcd", textHash);
        Assert.Equal("abcd", fileHash);
        Assert.Equal([textFn, fileFn], js.Called.Select(c => c.Identifier).ToList());
        Assert.Equal("texte", js.Called[0].Args![0]);
        Assert.IsType<byte[]>(js.Called[1].Args![0]);
    }

    [Fact]
    public async Task ComputeHashAsync_AppliesUpperCaseFlag()
    {
        var service = new HashServiceSHA1(new StubJsRuntime("a9993e36"));

        Assert.Equal("A9993E36", await service.ComputeHashAsync("abc", isToUpper: true));
        Assert.Equal("a9993e36", await service.ComputeHashAsync("abc", isToUpper: false));
    }

    [Fact]
    public async Task ComputeHashAsync_WhenJsFunctionFails_WrapsJsException()
    {
        var service = new HashServiceSHA256(new StubJsRuntime(thrower: new JSException("missing function")));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ComputeHashAsync("x", false));
        Assert.Contains("GetTextSHA256", ex.Message);
        Assert.IsType<JSException>(ex.InnerException);
    }

    private sealed record JsCall(string Identifier, object?[]? Args);

    // Le stub IMPLEMENTE l'interop (il n'est pas un site d'appel) : BL0016 declenche a tort
    // sur le nom de methure InvokeAsync.
    #pragma warning disable BL0016
    private sealed class StubJsRuntime(string result = "", JSException? thrower = null) : IJSRuntime
    {
        public List<JsCall> Called { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Called.Add(new JsCall(identifier, args));
            if (thrower is not null)
            {
                return ValueTask.FromException<TValue>(thrower);
            }

            return ValueTask.FromResult((TValue)(object)result);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);
    #pragma warning restore BL0016
    }
}
