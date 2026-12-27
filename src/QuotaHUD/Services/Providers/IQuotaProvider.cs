using QuotaHUD.Models;

namespace QuotaHUD.Services.Providers;

public interface IQuotaProvider
{
    ProviderKind Kind { get; }
    Task<QuotaSnapshot> FetchAsync(CancellationToken cancellationToken);
}
