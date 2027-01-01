namespace Poc.Shipping;

/// <summary>A named entry point, not top-level statements: those would add a second <c>Program</c> type beside the API's.</summary>
internal static class ShippingEntryPoint
{
    private static async Task Main(string[] args)
    {
        var app = await ShippingApp.BuildAsync(args);
        await app.RunAsync();
    }
}
