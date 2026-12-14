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
            var hadCart = request.Messages.Any(m => m.Blocks?.Any(b => b.Type == "tool_use" && b.Name == "get_my_cart") == true);
            var searchedQueries = request.Messages
                .SelectMany(m => m.Blocks ?? [])
                .Where(b => b.Type == "tool_use" && b.Name == "search_products" && b.Input.HasValue)
                .Select(b => b.Input!.Value.TryGetProperty("query", out var query) ? query.GetString() : null)
                .Where(query => !string.IsNullOrWhiteSpace(query))
                .Select(query => query!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var reply = hadOrders
                ? FormatOrderResult(request.Messages)
                : hadProductSearch && searchedQueries.Contains("milk")
                ? "Here's an easy breakfast plan with suggested items. Choose what you need below."
                : hadProductSearch && searchedQueries.Contains("rice")
                    ? "Here's a simple dinner plan with suggested items. Choose what you need below."
                    : hadProductSearch && searchedQueries.Contains("dish")
                        ? "Here are basic home-cleaning items to get started. Choose what you need below."
                        : hadProductSearch && searchedQueries.Contains("biscuit")
                            ? "Here are some snack ideas for guests. Choose what you need below."
                            : hadProductSearch && hadOrders
                                ? "I found matching products and checked your recent orders. See the details above."
                                : hadProductSearch && hadCart
                                    ? "I found matching products and checked your cart. See the details above."
                                    : hadOrders && hadCart
                                        ? "I checked your recent orders and cart. See the details above."
                                        : hadProductSearch
                                            ? "I found matching products for you. See the product cards above."
                                            : "Here are the items in your cart. See the details above.";
            return Task.FromResult(new LlmResponse(reply, []));
        }

        var text = mostRecent?.Text ?? string.Empty;
        var lower = text.ToLowerInvariant();
        var calls = new List<LlmToolCall>();

        if (lower.Contains("breakfast", StringComparison.Ordinal) || lower.Contains("morning", StringComparison.Ordinal))
            calls.AddRange(new[] { "milk", "bread", "egg", "banana", "cheese" }.Select(query => Call("search_products", new { query })));
        else if (lower.Contains("dinner", StringComparison.Ordinal) || lower.Contains("curry", StringComparison.Ordinal) || lower.Contains("meal", StringComparison.Ordinal))
            calls.AddRange(new[] { "rice", "dal", "onion", "tomato", "oil" }.Select(query => Call("search_products", new { query })));
        else if (lower.Contains("clean", StringComparison.Ordinal) || lower.Contains("house", StringComparison.Ordinal) || lower.Contains("laundry", StringComparison.Ordinal))
            calls.AddRange(new[] { "dish", "detergent", "toilet", "hand" }.Select(query => Call("search_products", new { query })));
        else if (lower.Contains("snack", StringComparison.Ordinal) || lower.Contains("party", StringComparison.Ordinal) || lower.Contains("guest", StringComparison.Ordinal))
            calls.AddRange(new[] { "biscuit", "juice", "cheese", "paneer" }.Select(query => Call("search_products", new { query })));

        if (calls.Count == 0)
        {
            var productWord = ProductWords.FirstOrDefault(word => lower.Contains(word, StringComparison.Ordinal));
            if (productWord is not null)
                calls.Add(Call("search_products", new { query = productWord }));
        }
        if (lower.Contains("order", StringComparison.Ordinal))
        {
            var limit = lower.Contains("last", StringComparison.Ordinal) || lower.Contains("latest", StringComparison.Ordinal) ? 1 : 5;
            calls.Add(Call("get_my_orders", new { limit }));
        }
        if (lower.Contains("cart", StringComparison.Ordinal) || lower.Contains("basket", StringComparison.Ordinal))
            calls.Add(Call("get_my_cart", new { }));

        return Task.FromResult(calls.Count > 0
            ? new LlmResponse(null, calls)
            : new LlmResponse("Hello! I'm QuickBasket's shopping helper. I can help with products, your orders, and shop policies.", []));
    }

    private static string FormatOrderResult(IReadOnlyList<LlmMessage> messages)
    {
        var resultText = messages
            .SelectMany(m => m.Blocks ?? [])
            .FirstOrDefault(b => b.Type == "tool_result")?.Text;

        if (string.IsNullOrWhiteSpace(resultText))
            return "I couldn't find any order details.";

        try
        {
            using var document = JsonDocument.Parse(resultText);
            var orders = document.RootElement;
            if (orders.ValueKind != JsonValueKind.Array || orders.GetArrayLength() == 0)
                return "You don't have any orders yet.";

            var order = orders[0];
            var number = order.GetProperty("orderNumber").GetString();
            var status = order.GetProperty("status").GetString();
            var total = order.GetProperty("total").GetDecimal();
            var payment = order.TryGetProperty("latestPaymentStatus", out var paymentElement) && paymentElement.ValueKind != JsonValueKind.Null
                ? paymentElement.GetString()
                : null;

            var paymentText = string.IsNullOrWhiteSpace(payment) ? "" : $" Payment status: {payment}.";
            var itemsText = "";
            if (order.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0)
            {
                var itemLines = new List<string>();
                foreach (var item in items.EnumerateArray())
                {
                    var name = item.TryGetProperty("productName", out var nameElement) ? nameElement.GetString() : "Item";
                    var quantity = item.TryGetProperty("quantity", out var quantityElement) ? quantityElement.GetInt32() : 1;
                    var unit = item.TryGetProperty("unit", out var unitElement) ? unitElement.GetString() : null;
                    var lineTotal = item.TryGetProperty("lineTotal", out var totalElement) ? totalElement.GetDecimal() : 0m;
                    var unitText = string.IsNullOrWhiteSpace(unit) ? "" : $" ({unit})";
                    itemLines.Add($"{name}{unitText} x {quantity} - INR {lineTotal:0.00}");
                }
                itemsText = " Items ordered: " + string.Join("; ", itemLines) + ".";
            }
            else
            {
                itemsText = " Item details are not available.";
            }

            return $"Your latest order is {number}. Status: {status}. Total: INR {total:0.00}.{paymentText}{itemsText}";
        }
        catch (JsonException)
        {
            return "I couldn't read the latest order details.";
        }
    }

    private static LlmToolCall Call(string name, object args) =>
        new(Guid.NewGuid().ToString("N"), name, JsonSerializer.SerializeToElement(args));
}
