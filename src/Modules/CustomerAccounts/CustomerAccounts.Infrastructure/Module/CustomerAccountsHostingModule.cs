using Client.Host.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using CustomerAccounts.Infrastructure.DependencyInjection;

namespace CustomerAccounts.Infrastructure.Module;

/// <summary>
/// The CustomerAccounts module's IHostingModule: wires all CustomerAccounts services into the DI container at host-build time.
/// (IHostingModule = DI registration; IModule = runtime lifecycle - kept separate by design.)
/// </summary>
public sealed class CustomerAccountsHostingModule : IHostingModule
{
    public void RegisterServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddCustomerAccountsModule(context.Configuration);
    }
}
