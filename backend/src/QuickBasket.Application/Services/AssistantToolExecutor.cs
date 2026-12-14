using System.Text.Json;
using Microsoft.Extensions.Logging;
using QuickBasket.Application.Abstractions.Repositories;
using QuickBasket.Application.Abstractions.Services;
using QuickBasket.Application.Common;
using QuickBasket.Application.DTOs;
using QuickBasket.Domain.Entities;

namespace QuickBasket.Application.Services;

public sealed class AssistantToolExecutor(
    ICatalogRepository catalog,
    IOrderRepository orders,
    ICartService cart,
    IShopPolicyProvider policies,
    ILogger<AssistantToolExecutor> logger) : IAssistantToolExecutor
{
    private const int MaxResultLength = 4000;

    public IReadOnlyList<LlmToolDefinition> Definitions { get; } =
    [
        Definition("search_products", "Search active, in-stock QuickBasket products by name, optional maximum price and category.", "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\"},\"maxPrice\":{\"type\":\"number\"},\"categoryName\":{\"type\":\"string\"}},\"required\":[\"query\"],\"additionalProperties\":false}"),
        Definition("get_my_orders", "List the signed-in customer's recent orders, with a limit from 1 to 5.", "{\"type\":\"object\",\"properties\":{\"limit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":5}},\"required\":[\"limit\"],\"additionalProperties\":false}"),
        Definition("get_my_cart", "View items and totals in the signed-in customer's cart. Takes no arguments.", "{\"type\":\"object\",\"properties\":{},\"required\":[],\"additionalProperties\":false}"),
        Definition("get_order_status", "Get status for an order number belonging to the signed-in customer.", "{\"type\":\"object\",\"properties\":{\"orderNumber\":{\"type\":\"string\"}},\"required\":[\"orderNumber\"],\"additionalProperties\":false}"),
        Definition("add_to_cart", "Add 1 to 20 units of an active product to the signed-in customer's cart.", "{\"type\":\"object\",\"properties\":{\"productId\":{\"type\":\"string\",\"format\":\"uuid\"},\"quantity\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":20}},\"required\":[\"productId\",\"quantity\"],\"additionalProperties\":false}"),
        Definition("get_shop_info", "Read the shop's delivery, refund, opening-hours and support information. Provide a topic.", "{\"type\":\"object\",\"properties\":{\"topic\":{\"type\":\"string\"}},\"required\":[\"topic\"],\"additionalProperties\":false}")
    ];

    public async Task<AssistantToolResult> ExecuteAsync(Guid userId, string name, JsonElement arguments, CancellationToken ct)
    {
        ValidateObject(arguments, name switch
        {
            "search_products" => ["query", "maxPrice", "categoryName"],
            "get_my_orders" => ["limit"],
            "get_my_cart" => [],
            "get_order_status" => ["orderNumber"],
            "add_to_cart" => ["productId", "quantity"],
            "get_shop_info" => ["topic"],
            _ => []
        });

        try
        {
            var result = name switch
            {
                "search_products" => await SearchProductsAsync(arguments, ct),
                "get_my_orders" => await GetMyOrdersAsync(userId, arguments, ct),
                "get_my_cart" => await GetMyCartAsync(userId, ct),
                "get_order_status" => await GetOrderStatusAsync(userId, arguments, ct),
                "add_to_cart" => await AddToCartAsync(userId, arguments, ct),
                "get_shop_info" => await GetShopInfoAsync(arguments, ct),
                _ => throw new ValidationException($"Unknown assistant tool '{name}'.")
            };
            logger.LogInformation("Assistant tool {ToolName} completed", name);
            return new AssistantToolResult(Truncate(result.Content), result.Products);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Assistant tool {ToolName} failed with {ErrorType}", name, ex.GetType().Name);
            throw;
        }
    }

    private async Task<AssistantToolResult> SearchProductsAsync(JsonElement args, CancellationToken ct)
    {
        var query = RequiredString(args, "query", 100);
        var maxPrice = OptionalDecimal(args, "maxPrice");
        var categoryName = OptionalString(args, "categoryName", 100);
        var categories = categoryName is null ? [] : await catalog.ListCategoriesAsync(includeInactive: false, ct);
        var category = categoryName is null ? null : categories.FirstOrDefault(c => string.Equals(c.Name, categoryName, StringComparison.OrdinalIgnoreCase));
        if (categoryName is not null && category is null)
            return new AssistantToolResult(JsonSerializer.Serialize(new { products = Array.Empty<object>() }));

        var page = await catalog.ListProductsAsync(new ProductQuery(category?.Id, query, 1, 100), ct);
        var products = page.Items
            .Where(p => p.IsActive && p.StockQuantity > 0 && (maxPrice is null || p.Price <= maxPrice))
            .Take(8)
            .ToList();
        var result = products.Select(p => new { id = p.Id, name = p.Name, price = p.Price, unit = p.Unit, stock = p.StockQuantity }).ToList();
        var suggestions = products.Select(p => new ProductDto(p.Id, p.CategoryId, p.Name, p.Slug, p.Description, p.ImageUrl, p.Price, p.MrpPrice, p.Unit, p.StockQuantity, p.IsActive)).ToList();
        return new AssistantToolResult(JsonSerializer.Serialize(new { products = result }), suggestions);
    }

    private async Task<AssistantToolResult> GetMyCartAsync(Guid userId, CancellationToken ct)
    {
        var cartResult = await cart.GetAsync(userId, ct);
        var result = new
        {
            items = cartResult.Items.Select(item => new
            {
                productId = item.ProductId,
                name = item.Name,
                unit = item.Unit,
                quantity = item.Quantity,
                unitPrice = item.UnitPrice,
                lineTotal = item.LineTotal
            }),
            subtotal = cartResult.Subtotal,
            deliveryFee = cartResult.DeliveryFee,
            total = cartResult.Total,
            currency = cartResult.Currency
        };
        return new AssistantToolResult(JsonSerializer.Serialize(result));
    }

    private async Task<AssistantToolResult> GetMyOrdersAsync(Guid userId, JsonElement args, CancellationToken ct)
    {
        var limit = RequiredInt(args, "limit");
        if (limit is < 1 or > 5) throw new ValidationException("Order limit must be from 1 to 5.");
        var mine = await orders.ListByUserAsync(userId, ct);
        var result = mine.Take(limit).Select(o => new
        {
            orderNumber = o.OrderNumber,
            status = o.Status.ToString(),
            total = o.TotalAmount,
            createdAt = o.CreatedAtUtc,
            latestPaymentStatus = o.Payments.OrderByDescending(p => p.CreatedAtUtc).Select(p => p.Status.ToString()).FirstOrDefault(),
            items = o.Items.Select(i => new
            {
                productName = i.ProductName,
                unit = i.Unit,
                quantity = i.Quantity,
                unitPrice = i.UnitPrice,
                lineTotal = i.LineTotal
            })
        });
        return new AssistantToolResult(JsonSerializer.Serialize(result));
    }

    private async Task<AssistantToolResult> GetOrderStatusAsync(Guid userId, JsonElement args, CancellationToken ct)
    {
        var number = RequiredString(args, "orderNumber", 50);
        var mine = await orders.ListByUserAsync(userId, ct);
        var order = mine.FirstOrDefault(o => string.Equals(o.OrderNumber, number, StringComparison.OrdinalIgnoreCase));
        if (order is null) return new AssistantToolResult("Order not found.");
        var result = new
        {
            orderNumber = order.OrderNumber,
            status = order.Status.ToString(),
            total = order.TotalAmount,
            createdAt = order.CreatedAtUtc,
            latestPaymentStatus = order.Payments.OrderByDescending(p => p.CreatedAtUtc).Select(p => p.Status.ToString()).FirstOrDefault()
        };
        return new AssistantToolResult(JsonSerializer.Serialize(result));
    }

    private async Task<AssistantToolResult> AddToCartAsync(Guid userId, JsonElement args, CancellationToken ct)
    {
        var productIdText = RequiredString(args, "productId", 36);
        if (!Guid.TryParse(productIdText, out var productId)) throw new ValidationException("productId must be a valid GUID.");
        var quantity = RequiredInt(args, "quantity");
        if (quantity is < 1 or > 20) throw new ValidationException("Quantity must be from 1 to 20.");
        var cartResult = await cart.AddItemAsync(userId, new AddCartItemRequest(productId, quantity), ct);
        return new AssistantToolResult(JsonSerializer.Serialize(new { added = quantity, cartTotal = cartResult.Total, currency = cartResult.Currency }));
    }

    private async Task<AssistantToolResult> GetShopInfoAsync(JsonElement args, CancellationToken ct)
    {
        _ = RequiredString(args, "topic", 100);
        return new AssistantToolResult(await policies.GetPolicyTextAsync(ct));
    }

    private static LlmToolDefinition Definition(string name, string description, string schema) =>
        new(name, description, JsonDocument.Parse(schema).RootElement.Clone());

    private static void ValidateObject(JsonElement args, IReadOnlyCollection<string> allowed)
    {
        if (args.ValueKind != JsonValueKind.Object) throw new ValidationException("Tool arguments must be a JSON object.");
        foreach (var property in args.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new ValidationException($"Unexpected tool argument '{property.Name}'.");
    }

    private static string RequiredString(JsonElement args, string name, int maxLength)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ValidationException($"Tool argument '{name}' is required and must be text.");
        var text = value.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength)
            throw new ValidationException($"Tool argument '{name}' must contain 1 to {maxLength} characters.");
        return text;
    }

    private static string? OptionalString(JsonElement args, string name, int maxLength)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new ValidationException($"Tool argument '{name}' must be text.");
        var text = value.GetString()?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > maxLength) throw new ValidationException($"Tool argument '{name}' cannot exceed {maxLength} characters.");
        return text;
    }

    private static int RequiredInt(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new ValidationException($"Tool argument '{name}' must be an integer.");
        return number;
    }

    private static decimal? OptionalDecimal(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) || number <= 0)
            throw new ValidationException($"Tool argument '{name}' must be a positive number.");
        return number;
    }

    private static string Truncate(string value) => value.Length <= MaxResultLength ? value : value[..MaxResultLength] + "...[truncated]";
}
