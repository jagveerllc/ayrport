using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Ai;
using Ayrport.Application.Retention;
using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Accounts;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;

namespace Ayrport.Api.Workspaces;

public static class WorkspacesServiceCollectionExtensions
{
    /// <summary>Workspaces, memberships and publishing rights, asked from Accounts, and the feed of rights that ended.</summary>
    public static IServiceCollection AddAyrportWorkspaces(this IServiceCollection services, IConfiguration configuration,
        InstanceConfiguration instance)
    {
        if (!instance.Enabled("publicAccess")) services.AddScoped<IPlayerAdmission, PrivatePlayerAdmission>();
        services.AddScoped<AccountsWorkspaceAccess>();
        services.AddScoped<IWorkspaceMemberships>(sp => sp.GetRequiredService<AccountsWorkspaceAccess>());
        services.AddScoped<IWorkspaceDirectory>(sp => sp.GetRequiredService<AccountsWorkspaceAccess>());
        services.AddScoped<IWorkspaceStandings>(sp => sp.GetRequiredService<AccountsWorkspaceAccess>());
        services.AddScoped<IWorkspaceEntitlements>(sp => new CatalogEntitlements(
            sp.GetRequiredService<AccountsWorkspaceAccess>(), sp.GetRequiredService<FoundingCatalogOptions>()));
        services.AddScoped<IWorkspacePlans, WorkspacePlans>();
        services.AddScoped<IMakers, Makers>();
        if (!ProcessingOptions.IsWorker(configuration)) services.AddHostedService<ServingLossConsumer>();
        return services;
    }
}
