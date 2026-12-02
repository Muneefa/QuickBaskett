using System.Text.Json;
using QuickBasket.Application.Abstractions.Services;

namespace QuickBasket.Infrastructure.Assistant;

public sealed class FakeLlmClient : ILlmClient
{
    private static readonly string[] ProductWords =
    [
        "milk", "bread", "rice", "apple", "apples", "banana", "bananas", "tomato", "tomatoes", "potato", "potatoes",
        "onion", "onions", "egg", "eggs", "cheese", "yogurt", "curd", "water", "juice", "oil", "sugar", "flour",
        "coffee", "tea", "chicken", "paneer", "dal", "lentils", "biscuit", "biscuits"
    ];

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mostRecent = request.Messages.LastOrDefault(m => m.Role == "user");
        if (mostRecent?.Blocks?.Any(b => b.Type == "tool_result") == true)
        {
            var hadProductSearch = request.Messages.Any(m => m.Blocks?.Any(b => b.Type == "tool_use" && b.Name == "search_products") == true);
            var hadOrders = request.Messages.Any(m => m.Blocks?.Any(b => b.Type == "tool_use" && b.Name == "get_my_orders") == true);
            var reply = hadProductSearch && hadOrders
                ? "I found matching products and checked your recent orders. See the details above."
                : hadProductSearch
                    ? "I found matching products for you. See the product cards above."
                    : "Here are your recent order details. See the information above.";
            return Task.FromResult(new LlmResponse(reply, []));
        }

        var text = mostRecent?.Text ?? string.Empty;
        var lower = text.ToLowerInvariant();
        var calls = new List<LlmToolCall>();
        var productWord = ProductWords.FirstOrDefault(word => lower.Contains(word, StringComparison.Ordinal));
        if (productWord is not null)
            calls.Add(Call("search_products", new { query = productWord }));
        if (lower.Contains("order", StringComparison.Ordinal))
            calls.Add(Call("get_my_orders", new { limit = 5 }));

        return Task.FromResult(calls.Count > 0
            ? new LlmResponse(null, calls)
            : new LlmResponse("Hello! I'm QuickBasket's shopping helper. I can help with products, your orders, and shop policies.", []));
    }

    private static LlmToolCall Call(string name, object args) =>
        new(Guid.NewGuid().ToString("N"), name, JsonSerializer.SerializeToElement(args));
}
