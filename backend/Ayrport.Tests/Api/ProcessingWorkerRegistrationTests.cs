using Ayrport.Api;
using Ayrport.Api.Delivery;
using Ayrport.Api.GameServices;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Api.Workspaces;
using Jagveer.Platform.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Ayrport.Tests.Api;

public sealed class ProcessingWorkerRegistrationTests
{
    [Fact]
    public void A_processing_worker_hosts_only_upload_processing()
    {
        var host = Host.CreateEmptyApplicationBuilder(null);
        var config = host.Configuration;
        config["Storage:Mode"] = "gcs";
        config["Processing:Mode"] = "job";
        config["Processing:WorkerEnabled"] = "true";
        var instance = InstanceConfigurationReader.ReadProduct(config, "ayrport", "processing");
        var services = new ServiceCollection();
        services.AddAyrportApplication(config)
            .AddAyrportGameDelivery(config)
            .AddAyrportWorkspaces(config, instance)
            .AddAyrportStorage(config, host.Environment, instance);
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(GameRealtimeRelay));
        var worker = Assert.Single(services, s => s.ServiceType == typeof(IHostedService));
        Assert.Equal(typeof(HostedProcessingWorker), worker.ImplementationType);
    }
}
