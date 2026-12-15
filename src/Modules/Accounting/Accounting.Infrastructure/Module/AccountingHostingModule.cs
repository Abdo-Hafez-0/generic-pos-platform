using Client.Host.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Accounting.Infrastructure.DependencyInjection;

namespace Accounting.Infrastructure.Module;

/// <summary>
/// The Accounting module's IHostingModule: wires all Accounting services into the DI container at host-build time.
/// (IHostingModule = DI registration; IModule = runtime lifecycle - kept separate by design.)
/// </summary>
public sealed class AccountingHostingModule : IHostingModule
{
    public void RegisterServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddAccountingModule(context.Configuration);
    }
}
