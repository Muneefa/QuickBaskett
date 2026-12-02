using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using QuickBasket.Application.Abstractions.Repositories;
using QuickBasket.Application.Abstractions.Services;
using QuickBasket.Application.Common;
using QuickBasket.Application.DTOs;
using QuickBasket.Application.Services;
using QuickBasket.Domain.Entities;
using QuickBasket.Domain.Enums;
using Xunit;

namespace QuickBasket.Tests;

public sealed class AssistantServiceTests
{
    private static readonly Guid CustomerId = Guid.NewGuid();

    [Fact]
    public async Task Tool_loop_searches_products_then_returns_the_final_answer()
    {
        var product = new Product { Name = "Apples", Price = 3.50m, Unit = "1 kg", StockQuantity = 4, IsActive = true };
        var tools = new FakeAssistantTools(new AssistantToolResult("[{\"name\":\"Apples\"}]", [ToDto(product)]));
        var llm = new ScriptedLlmClient(
            new LlmResponse(null, [ToolCall("search_products", "{\"query\":\"apples\"}")]),
            new LlmResponse("I found apples in stock.", []));
        var service = new AssistantService(llm, tools, NullLogger<AssistantService>.Instance);

        var result = await service.ChatAsync(CustomerId, Request("Do you have apples?"));

        Assert.Equal("I found apples in stock.", result.Reply);
        Assert.Single(result.Products);
        Assert.Equal(product.Name, result.Products[0].Name);
        Assert.Equal(CustomerId, tools.UserId);
        Assert.Equal(2, llm.Requests.Count);
        Assert.Contains(llm.Requests[1].Messages, m => m.Blocks?.Any(b => b.Type == "tool_result") == true);
    }

    [Fact]
    public async Task Orders_are_scoped_to_the_signed_in_user_for_list_and_order_status_tools()
    {
        var otherUserId = Guid.NewGuid();
        var myOrder = new Order { UserId = CustomerId, OrderNumber = "QB-MINE", TotalAmount = 20m, Status = OrderStatus.Confirmed };
        var otherOrder = new Order { UserId = otherUserId, OrderNumber = "QB-OTHER", TotalAmount = 99m, Status = OrderStatus.Delivered };
        var orders = new FakeOrderRepository();
        orders.ForUser[CustomerId] = [myOrder];
        orders.ForUser[otherUserId] = [otherOrder];
        var executor = CreateExecutor(orders: orders);

        var myList = await executor.ExecuteAsync(CustomerId, "get_my_orders", Args("{\"limit\":5}"), default);
        var foreignOrder = await executor.ExecuteAsync(CustomerId, "get_order_status", Args("{\"orderNumber\":\"QB-OTHER\"}"), default);

        Assert.Contains("QB-MINE", myList.Content);
        Assert.DoesNotContain("QB-OTHER", myList.Content);
        Assert.Equal("Order not found.", foreignOrder.Content);
        Assert.All(orders.QueriedUsers, id => Assert.Equal(CustomerId, id));
    }

    [Fact]
    public async Task Add_to_cart_uses_authenticated_user_and_rejects_quantities_outside_one_to_twenty()
    {
        var cart = new FakeCartService();
        var executor = CreateExecutor(cart: cart);
        var productId = Guid.NewGuid();

        await executor.ExecuteAsync(CustomerId, "add_to_cart", Args($"{{\"productId\":\"{productId}\",\"quantity\":2}}"), default);

        Assert.Equal(CustomerId, cart.UserId);
        Assert.Equal(productId, cart.Request!.ProductId);
        Assert.Equal(2, cart.Request.Quantity);
        await Assert.ThrowsAsync<ValidationException>(() => executor.ExecuteAsync(CustomerId, "add_to_cart", Args($"{{\"productId\":\"{productId}\",\"quantity\":21}}"), default));
        Assert.Equal(1, cart.AddCalls);
    }

    [Fact]
    public async Task Unknown_tools_and_invalid_arguments_are_rejected()
    {
        var executor = CreateExecutor();

        await Assert.ThrowsAsync<ValidationException>(() => executor.ExecuteAsync(CustomerId, "delete_order", Args("{}"), default));
        await Assert.ThrowsAsync<ValidationException>(() => executor.ExecuteAsync(CustomerId, "search_products", Args("{\"query\":\"milk\",\"userId\":\"attacker\"}"), default));
        await Assert.ThrowsAsync<ValidationException>(() => executor.ExecuteAsync(CustomerId, "get_my_orders", Args("{\"limit\":6}"), default));
    }

    [Fact]
    public async Task Assistant_tool_loop_stops_after_five_model_rounds()
    {
        var repeated = new LlmResponse(null, [ToolCall("get_shop_info", "{\"topic\":\"delivery\"}")]);
        var llm = new ScriptedLlmClient(repeated, repeated, repeated, repeated, repeated, new LlmResponse("unexpected", []));
        var tools = new FakeAssistantTools(new AssistantToolResult("policy text"));
        var service = new AssistantService(llm, tools, NullLogger<AssistantService>.Instance);

        var result = await service.ChatAsync(CustomerId, Request("What are your delivery hours?"));

        Assert.Equal(5, llm.Requests.Count);
        Assert.Equal("I couldn't finish that request just now. Please try again or contact QuickBasket support.", result.Reply);
    }

    [Fact]
    public void Registered_tool_executor_has_no_payment_service_or_repository_dependency()
    {
        var parameters = typeof(AssistantToolExecutor).GetConstructors().Single().GetParameters();
        Assert.DoesNotContain(parameters, p => p.ParameterType.Name.Contains("Payment", StringComparison.OrdinalIgnoreCase));
        var executor = CreateExecutor();
        Assert.Equal(5, executor.Definitions.Count);
        Assert.DoesNotContain(executor.Definitions, d => d.Name.Contains("payment", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("refund", StringComparison.OrdinalIgnoreCase));
    }

    private static AssistantToolExecutor CreateExecutor(
        FakeOrderRepository? orders = null,
        FakeCartService? cart = null,
        FakeCatalogRepository? catalog = null) => new(
            catalog ?? new FakeCatalogRepository(),
            orders ?? new FakeOrderRepository(),
            cart ?? new FakeCartService(),
            new FakeShopPolicyProvider(),
            NullLogger<AssistantToolExecutor>.Instance);

    private static ChatRequest Request(string text) => new([new ChatMessageRequest("user", text)]);
    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static LlmToolCall ToolCall(string name, string json) => new(Guid.NewGuid().ToString("N"), name, Args(json));
    private static ProductDto ToDto(Product p) => new(p.Id, p.CategoryId, p.Name, p.Slug, p.Description, p.ImageUrl, p.Price, p.MrpPrice, p.Unit, p.StockQuantity, p.IsActive);

    private sealed class ScriptedLlmClient(params LlmResponse[] responses) : ILlmClient
    {
        private int _index;
        public List<LlmRequest> Requests { get; } = [];

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(responses[Math.Min(_index++, responses.Length - 1)]);
        }
    }

    private sealed class FakeAssistantTools(params AssistantToolResult[] results) : IAssistantToolExecutor
    {
        private int _index;
        public Guid UserId { get; private set; }
        public IReadOnlyList<LlmToolDefinition> Definitions { get; } = [];
        public Task<AssistantToolResult> ExecuteAsync(Guid userId, string name, JsonElement arguments, CancellationToken ct)
        {
            UserId = userId;
            return Task.FromResult(results[Math.Min(_index++, results.Length - 1)]);
        }
    }

    private sealed class FakeShopPolicyProvider : IShopPolicyProvider
    {
        public Task<string> GetPolicyTextAsync(CancellationToken ct) => Task.FromResult("Delivery policy and support phone");
    }

    private sealed class FakeCatalogRepository : ICatalogRepository
    {
        public Task<IReadOnlyList<Category>> ListCategoriesAsync(bool includeInactive, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Category>>([]);
        public Task<Category?> GetCategoryAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task AddCategoryAsync(Category category, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Product> Items, int Total)> ListProductsAsync(ProductQuery query, CancellationToken ct = default) => Task.FromResult<(IReadOnlyList<Product>, int)>(([], 0));
        public Task<Product?> GetProductAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Product>> GetProductsByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default) => throw new NotImplementedException();
        public Task AddProductAsync(Product product, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeOrderRepository : IOrderRepository
    {
        public Dictionary<Guid, IReadOnlyList<Order>> ForUser { get; } = [];
        public List<Guid> QueriedUsers { get; } = [];
        public Task<IReadOnlyList<Order>> ListByUserAsync(Guid userId, CancellationToken ct = default)
        {
            QueriedUsers.Add(userId);
            return Task.FromResult(ForUser.GetValueOrDefault(userId, []));
        }
        public Task<Order?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Order?> GetForUserAsync(Guid id, Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Order>> ListByPartnerAsync(Guid partnerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Order> Items, int Total)> ListAllAsync(OrderStatus? status, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();
        public Task AddAsync(Order order, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeCartService : ICartService
    {
        public Guid? UserId { get; private set; }
        public AddCartItemRequest? Request { get; private set; }
        public int AddCalls { get; private set; }
        public Task<CartDto> AddItemAsync(Guid userId, AddCartItemRequest request, CancellationToken ct = default)
        {
            UserId = userId;
            Request = request;
            AddCalls++;
            return Task.FromResult(new CartDto([], 0m, 0m, 0m, "INR"));
        }
        public Task<CartDto> GetAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CartDto> SetQuantityAsync(Guid userId, Guid productId, int quantity, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CartDto> RemoveItemAsync(Guid userId, Guid productId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CartDto> ClearAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
