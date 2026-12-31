using Ayrport.Api.Delivery;

namespace Ayrport.Api.Middleware;

public static class WorkHostIsolation
{
    /// <summary>What <see cref="OnWorkHosts"/> says about an endpoint.</summary>
    private sealed record ForWorkHosts(string? FilePath);

    /// <summary>A work's own origin has this endpoint. Every other one doesn't exist there, the app's robots.txt included.</summary>
    /// <param name="filePath">The endpoint sends the work's files: its route value with the path of the file.</param>
    public static TBuilder OnWorkHosts<TBuilder>(this TBuilder endpoint, string? filePath = null)
        where TBuilder : IEndpointConventionBuilder => endpoint.WithMetadata(new ForWorkHosts(filePath));

    /// <summary>
    /// On a work's address only its first page, its session and its files exist: work code is untrusted and must never reach the
    /// app's API. Its files may have the name of one, such as api/levels.json. Every answer there, a refusal too, has the headers of
    /// a work's address (<see cref="WorkHeaders"/>).
    /// </summary>
    public static IApplicationBuilder UseWorkHostIsolation(this IApplicationBuilder app)
    {
        var files = new Lazy<Endpoint>(() => app.ApplicationServices.GetRequiredService<EndpointDataSource>().Endpoints
            .Single(endpoint => endpoint.Metadata.GetMetadata<ForWorkHosts>()?.FilePath is not null));
        return app.Use(async (context, next) =>
        {
            var delivery = context.RequestServices.GetRequiredService<WorkDeliverySettings>();
            if (!delivery.IsWorkHost(context.Request.Host.Host))
            {
                await next();
                return;
            }
            context.Response.OnStarting(() =>
            {
                WorkHeaders.Protect(context.Response.Headers, delivery);
                return Task.CompletedTask;
            });
            if (WorkHeaders.IsRefused(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (context.GetEndpoint()?.Metadata.GetMetadata<ForWorkHosts>() is null)
            {
                if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                var filePath = files.Value.Metadata.GetMetadata<ForWorkHosts>()!.FilePath!;
                context.Request.RouteValues = new() { [filePath] = context.Request.Path.Value!.TrimStart('/') };
                context.SetEndpoint(files.Value);
            }
            await next();
        });
    }
}
