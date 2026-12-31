using Ayrport.Application.Access;
using Ayrport.Application.Jams;
using Jagveer.Platform.Contracts.Formats;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>A page that people without an account can open, as link previews and search engines read it.</summary>
/// <param name="Listed">False for an unlisted title or collection: anyone with its link may open it, but no search may find it.</param>
public sealed record PageHead(PublicPage Page, bool Listed = true, WorkCard? Title = null);

/// <summary>The address of a public work's page and when it last got a new release.</summary>
/// <param name="Handle">Whose page it is on.</param>
public sealed record WorkPage(string Handle, string Slug, DateTimeOffset UpdatedAt);

/// <summary>A public collection's address and when it last changed.</summary>
public sealed record CollectionPage(Guid Id, DateTimeOffset UpdatedAt);

/// <summary><c>GET /api/pages/titles/{id}</c>: null for a title that not everyone with its link may open.</summary>
public sealed record GetTitleHeadQuery(Guid Id) : IRequest<PageHead?>;

public sealed class GetTitleHeadQueryHandler(IWorkCatalog works, AppInstance app)
    : IRequestHandler<GetTitleHeadQuery, PageHead?>
{
    public async Task<PageHead?> Handle(GetTitleHeadQuery request, CancellationToken cancellationToken)
    {
        if (await works.FindOpenAsync(request.Id, cancellationToken) is not var (work, listed)) return null;
        return new(new PublicPage(work.Title, work.Description, PageAddresses.Title(app, work))
        {
            Image = PageAddresses.Picture(app, work), ImageText = work.Alt,
            PublishedAt = work.Action == "read" ? work.PublishedAt : null
        }, listed, listed ? work : null);
    }
}

/// <summary>The title at <c>/u/{handle}/{slug}</c>. What anyone may see of it is another question.</summary>
public sealed record FindTitleQuery(string Handle, string Slug) : IRequest<Guid?>;

public sealed class FindTitleQueryHandler(IMakers makers, IWorkRepository works) : IRequestHandler<FindTitleQuery, Guid?>
{
    public async Task<Guid?> Handle(FindTitleQuery request, CancellationToken cancellationToken) =>
        await makers.FindWorkspaceAsync(request.Handle, viewer: null, cancellationToken) is { } workspace
            ? await works.FindAsync(workspace, request.Slug, cancellationToken) : null;
}

/// <summary><c>GET /api/pages/titles/{id}/card</c>: null for a title that isn't public.</summary>
public sealed record GetPublicTitleQuery(Guid Id) : IRequest<WorkCard?>;

public sealed class GetPublicTitleQueryHandler(IWorkCatalog works) : IRequestHandler<GetPublicTitleQuery, WorkCard?>
{
    public async Task<WorkCard?> Handle(GetPublicTitleQuery request, CancellationToken cancellationToken) =>
        await works.FindOpenAsync(request.Id, cancellationToken) is { Listed: true } title ? title.Card : null;
}

/// <summary><c>GET /api/pages/collections/{id}</c>: null for a private collection.</summary>
public sealed record GetCollectionHeadQuery(Guid Id) : IRequest<PageHead?>;

public sealed class GetCollectionHeadQueryHandler(ISender sender, AppInstance app)
    : IRequestHandler<GetCollectionHeadQuery, PageHead?>
{
    public async Task<PageHead?> Handle(GetCollectionHeadQuery request, CancellationToken cancellationToken)
    {
        if (await sender.Send(new GetCollectionQuery(null, request.Id), cancellationToken) is not { } collection) return null;
        var description = collection.Introduction.Length > 0
            ? collection.Introduction : string.Join(", ", collection.Items.Select(i => i.Work.Title));
        return new(new PublicPage(collection.Title, description, PageAddresses.Collection(app, collection.Id))
        {
            Image = collection.Cover is { } cover ? app.PublicUrl + cover.Url : null, ImageText = collection.Cover?.Alt
        }, collection.Visibility == CollectionVisibility.Public);
    }
}

/// <summary><c>GET /api/pages/jams/{id}</c>, for a work jam.</summary>
public sealed record GetJamHeadQuery(Guid Id) : IRequest<PageHead?>;

public sealed class GetJamHeadQueryHandler(IJamStore jams, AppInstance app, TimeProvider clock)
    : IRequestHandler<GetJamHeadQuery, PageHead?>
{
    public async Task<PageHead?> Handle(GetJamHeadQuery request, CancellationToken cancellationToken)
    {
        if (await jams.FindAsync(request.Id, cancellationToken) is not { } found) return null;
        var jam = JamView.Of(found, 0, clock.GetUtcNow(), forOperator: false);
        var parts = new[] { jam.Theme is { } theme ? $"Theme: {theme}." : "", jam.Description };
        return new(new PublicPage(jam.Title, string.Join(' ', parts.Where(part => part.Length > 0)),
            PageAddresses.Jam(app, jam.Id)));
    }
}

/// <summary><c>GET /api/pages/profiles/{handle}</c>, for who has something public here.</summary>
public sealed record GetProfileHeadQuery(string Handle) : IRequest<PageHead?>;

public sealed class GetProfileHeadQueryHandler(IMakers makers, AppInstance app)
    : IRequestHandler<GetProfileHeadQuery, PageHead?>
{
    public async Task<PageHead?> Handle(GetProfileHeadQuery request, CancellationToken cancellationToken)
    {
        if (await makers.FindPageAsync(request.Handle, cancellationToken) is not { } profile) return null;
        var handle = "@" + profile.Handle;
        return new(new PublicPage(profile.Name is { } name ? $"{name} ({handle})" : handle, profile.Bio ?? "",
            PageAddresses.Profile(app, profile.Handle))
        {
            Image = profile.Picture is { } picture ? $"{app.PublicUrl}/api/pictures/{picture}" : null,
            ImageText = profile.Name ?? handle
        });
    }
}

/// <summary><c>GET /sitemap.xml</c>: every public title and collection, the newest first.</summary>
public sealed record GetSitemapQuery : IRequest<string>;

public sealed class GetSitemapQueryHandler(IWorkCatalog works, ICollectionStore collections, AppInstance app)
    : IRequestHandler<GetSitemapQuery, string>
{
    public async Task<string> Handle(GetSitemapQuery request, CancellationToken cancellationToken)
    {
        var titles = await works.ListPublicAsync(SearchFiles.MaxPages, cancellationToken);
        var lists = await collections.ListPublicAsync(SearchFiles.MaxPages, cancellationToken);
        return SearchFiles.Sitemap(titles.Select(t => (PageAddresses.Title(app, t.Handle, t.Slug), t.UpdatedAt))
            .Concat(lists.Select(c => (PageAddresses.Collection(app, c.Id), c.UpdatedAt)))
            .OrderByDescending(p => p.UpdatedAt));
    }
}

/// <summary>Full addresses of the app's public pages.</summary>
public static class PageAddresses
{
    public static string Title(AppInstance app, string handle, string slug) => $"{app.PublicUrl}/u/{handle}/{slug}";

    /// <summary>On its maker's page, or under its id where the maker isn't named: a title that isn't public.</summary>
    public static string Title(AppInstance app, WorkCard work) =>
        Title(app, work.Maker?.Handle, work.Slug, work.Id);

    /// <inheritdoc cref="Title(AppInstance, WorkCard)"/>
    public static string Title(AppInstance app, string? handle, string slug, Guid id) =>
        handle is null ? $"{app.PublicUrl}/artifacts/{id}" : Title(app, handle, slug);

    public static string Collection(AppInstance app, Guid id) => $"{app.PublicUrl}/collections/{id}";

    public static string Jam(AppInstance app, Guid id) => $"{app.PublicUrl}/jams/{id}";

    public static string Profile(AppInstance app, string handle) => $"{app.PublicUrl}/u/{handle}";

    internal static string? Picture(AppInstance app, WorkCard work) =>
        work.CoverUrl is { } path ? app.PublicUrl + path : null;
}
