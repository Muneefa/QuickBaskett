using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuickBasket.Application.Abstractions.Services;

namespace QuickBasket.Infrastructure.Assistant;

public static class AssistantInfrastructureExtensions
{
    public static IServiceCollection AddAssistantInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var provider = config["Assistant:Provider"];
        if (string.Equals(provider, "Fake", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<ILlmClient, FakeLlmClient>();
        }
        else if (string.Equals(provider, "Anthropic", StringComparison.OrdinalIgnoreCase))
        {
            var options = config.GetSection("Assistant:Anthropic").Get<AnthropicOptions>() ?? new AnthropicOptions();
            if (string.IsNullOrWhiteSpace(options.ApiKey))
                throw new InvalidOperationException("Assistant:Anthropic:ApiKey must be supplied through environment variables or user-secrets.");
            if (string.IsNullOrWhiteSpace(options.Model))
                throw new InvalidOperationException("Assistant:Anthropic:Model must be configured.");
            if (options.MaxTokens <= 0)
                throw new InvalidOperationException("Assistant:Anthropic:MaxTokens must be greater than zero.");

            services.Configure<AnthropicOptions>(config.GetSection("Assistant:Anthropic"));
            services.AddHttpClient<AnthropicLlmClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
            services.AddScoped<ILlmClient>(sp => sp.GetRequiredService<AnthropicLlmClient>());
        }
        else
        {
            throw new InvalidOperationException("Assistant:Provider must be set to 'Fake' or 'Anthropic'.");
        }

        services.AddSingleton<IShopPolicyProvider, FileShopPolicyProvider>();
        return services;
    }
}
