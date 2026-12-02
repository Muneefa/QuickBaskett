using QuickBasket.Application.DTOs;

namespace QuickBasket.Application.Abstractions.Services;

public interface IAssistantService
{
    Task<AssistantChatResponse> ChatAsync(Guid userId, ChatRequest request, CancellationToken ct = default);
}

public sealed record AssistantToolResult(string Content, IReadOnlyList<ProductDto>? Products = null);

public interface IAssistantToolExecutor
{
    IReadOnlyList<LlmToolDefinition> Definitions { get; }
    Task<AssistantToolResult> ExecuteAsync(Guid userId, string name, System.Text.Json.JsonElement arguments, CancellationToken ct);
}

public interface IShopPolicyProvider
{
    Task<string> GetPolicyTextAsync(CancellationToken ct);
}
