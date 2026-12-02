using System.ComponentModel.DataAnnotations;

namespace QuickBasket.Application.DTOs;

public sealed record ChatMessageRequest(
    [Required, RegularExpression("^(user|assistant)$")] string Role,
    [Required, StringLength(1000, MinimumLength = 1)] string Text);

public sealed record ChatRequest(
    [Required, MinLength(1), MaxLength(20)] IReadOnlyList<ChatMessageRequest> Messages);

public sealed record AssistantChatResponse(string Reply, IReadOnlyList<ProductDto> Products);
