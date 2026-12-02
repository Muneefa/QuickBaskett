using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QuickBasket.Api.Extensions;
using QuickBasket.Api.Services;
using QuickBasket.Application.Abstractions.Services;
using QuickBasket.Application.DTOs;

namespace QuickBasket.Api.Controllers;

[ApiController]
[Route("api/assistant")]
[Authorize(Policy = "Customer")]
public sealed class AssistantController(IAssistantService assistant, AssistantDailyQuota dailyQuota) : ControllerBase
{
    [HttpPost("chat"), EnableRateLimiting("assistant")]
    public async Task<ActionResult<AssistantChatResponse>> Chat(ChatRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        if (!dailyQuota.TryConsume(userId))
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Daily chat limit reached", detail: "You have reached today's assistant message limit. Please try again tomorrow.");
        return Ok(await assistant.ChatAsync(userId, request, ct));
    }
}
