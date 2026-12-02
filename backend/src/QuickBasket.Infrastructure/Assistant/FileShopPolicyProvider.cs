using QuickBasket.Application.Abstractions.Services;

namespace QuickBasket.Infrastructure.Assistant;

public sealed class FileShopPolicyProvider : IShopPolicyProvider
{
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, "docs", "shop-policies.md");

    public async Task<string> GetPolicyTextAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) throw new FileNotFoundException("Shop policy document was not deployed with the API.", _path);
        return await File.ReadAllTextAsync(_path, ct);
    }
}
