using System.Threading.RateLimiting;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.RateLimits;

namespace Ayrport.Api.Startup;

public static class RateLimits
{
    /// <summary>One count of packages for the studio, scripts, the desktop helper and assistants.</summary>
    public static TBuilder LimitUploads<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            return http.RequestServices.GetRequiredService<SubjectRateLimits>().TryUpload(Caller(http))
                ? await next(context)
                : throw new RateLimitedException(TimeSpan.FromMinutes(1));
        });

    /// <summary>What a person keeps here: their saves, bookmarks and settings.</summary>
    public static TBuilder LimitPlayerData<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("player-data", 60);

    /// <summary>The bar counts with every page that a person opens, and every minute.</summary>
    public static TBuilder LimitNotifications<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("notifications", 90);

    /// <summary>A click at a time, never a loop.</summary>
    public static TBuilder LimitLikes<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("likes", 30);

    /// <summary>A card counts as seen after a second, so nobody sees more than 60 a minute.</summary>
    public static TBuilder LimitSeenCards<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("seen-cards", 90);

    /// <summary>
    /// Creating, changing, publishing and deleting titles. A plan limits how many there are, not how often they come and go, and each one
    /// that goes public is new in the catalog.
    /// </summary>
    public static TBuilder LimitTitleChanges<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("title-changes", 60);

    /// <summary>
    /// What a publisher or player changes around titles: a gallery's texts and order, previews, collections and jams. More than
    /// titles themselves, because a script may go through all of a workspace's.
    /// </summary>
    public static TBuilder LimitEdits<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("edits", 120);

    /// <summary>Pictures and music: a publisher can fill a gallery in one sitting.</summary>
    public static TBuilder LimitMediaUploads<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("media-upload", 20);

    /// <summary>A draft is saved about every two seconds while somebody types, and a story's files go with it one by one.</summary>
    public static TBuilder LimitDrafts<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("drafts", 120);

    /// <summary>Each takes some seconds, and somebody reads the answer.</summary>
    public static TBuilder LimitAiRequests<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("ai-requests", 8);

    /// <summary>A whole release as a ZIP.</summary>
    public static TBuilder LimitPackageDownloads<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("package-download", 10);

    /// <summary>
    /// The partition for a per-caller policy: the signed-in subject, or for an anonymous caller the client address,
    /// as the trusted proxies in <c>ForwardedHeaders:KnownNetworks</c> forwarded it. Keying signed-in people by
    /// address would put everyone behind one proxy or NAT in one bucket.
    /// </summary>
    public static string Caller(HttpContext context) => Partition(context.User.Subject(), context);

    /// <summary><see cref="Caller"/> for a subject known some other way (a launch's, a socket ticket's).</summary>
    public static string Partition(string? subject, HttpContext context) => subject is not null
        ? "sub:" + subject
        : Address(context);

    private static string Address(HttpContext context) =>
        "ip:" + RateLimitSetup.AddressOf(context);

    /// <summary>
    /// A ticket redemption (<c>/__ayr/{key}/session</c>) or a WebSocket handshake carries no token, so the route's own policy
    /// can only count its address: <c>work-session</c> and <c>socket-connect</c> are generous guards against floods
    /// from one address, and <see cref="SubjectRateLimits"/> counts each signed-in player once their launch or
    /// ticket names them.
    /// </summary>
    public const int AddressGuardPerMinute = 300;

    /// <summary>
    /// <c>catalog</c>: the public catalog and work details, which ask Accounts about every listed
    /// publisher. A token bucket per caller: 120 at once, then 2 a second. Browsing (a page, a scroll, a work's page)
    /// makes a few requests a minute; this only stops a loop.
    /// </summary>
    public const int CatalogBurst = 120;
    public const int CatalogPerSecond = 2;

    /// <summary>
    /// <c>media-bytes</c>: image renditions, which have the access of the work's details. A catalog page shows a logo
    /// and a cover for each of its 24 works (public ones are cached by the browser for five minutes), so: 600 at
    /// once, then 10 a second, per caller.
    /// </summary>
    public const int MediaBurst = 600;
    public const int MediaPerSecond = 10;

    /// <summary>Work file requests one launch may make at once (<c>work-files</c>): every file of the largest work.</summary>
    public static readonly int WorkFileBurst = new Ayrport.Format.AyrLimits().Entries;

    /// <summary>
    /// <c>launch</c>: opening previews one after another while scrolling, those ahead included. 90 at once, then 2 a second, per
    /// caller. Their sessions are counted the same way, and those of whole works more strictly (<see cref="SubjectRateLimits"/>).
    /// </summary>
    public const int LaunchBurst = 90;
    public const int LaunchesPerSecond = 2;

    // Limits that aren't a count per person and minute.

    public static TBuilder LimitCatalog<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("catalog", context => Bucket(Caller(context), CatalogBurst, CatalogPerSecond));

    /// <summary>
    /// The heads of public pages and the sitemap: 600 at once, then 60 a second, for everybody together. The web server
    /// asks for them, so its own address says nothing about who opens the page. Beyond it a page has the app's own head.
    /// </summary>
    public static TBuilder LimitPages<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("pages", _ => Bucket("everybody", 600, 60));

    public static TBuilder LimitMediaBytes<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("media-bytes", context => Bucket(Caller(context), MediaBurst, MediaPerSecond));

    public static TBuilder LimitLaunches<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("launch", context => Bucket(Caller(context), LaunchBurst, LaunchesPerSecond));

    /// <summary>
    /// Work files (GET and HEAD) on a launch's own origin, per launch. Every request asks Accounts for the right to
    /// serve, so one session can't turn a request loop into one there. The burst is every
    /// file of the largest package, so loading each file once never waits; after that, 10 a second. The handler also
    /// counts each request for the launch's player (<see cref="SubjectRateLimits.TryRequestFile"/>), so many launches
    /// by one caller don't each bring a fresh allowance.
    /// </summary>
    public static TBuilder LimitWorkFiles<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("work-files", context =>
            context.RequestServices.GetRequiredService<WorkDeliverySettings>().TryWorkHost(context.Request.Host.Host, out var launchId)
                ? Bucket("launch:" + launchId.ToString("N"), WorkFileBurst, 10)
                : RateLimitPartition.GetNoLimiter("not-a-work-host"));

    /// <summary>300 a minute, per caller and work.</summary>
    public static TBuilder LimitWorkServices<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("work-services", context => PerMinute(Caller(context) + ":" + context.Request.RouteValues["workId"], 300));

    public static TBuilder LimitSocketConnects<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("socket-connect");

    /// <summary>A download's address is all it takes, so there is nobody else to count.</summary>
    public static TBuilder LimitDownloads<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("downloads");

    public static TBuilder LimitWorkSessions<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("work-session");

    /// <summary>A shared resource is public and has no launch session: cache misses count by address.</summary>
    public static TBuilder LimitSharedLibraries<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("shared-libraries");

    private static TBuilder LimitAddress<TBuilder>(this TBuilder endpoint, string name) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit(name, context => PerMinute(Address(context), AddressGuardPerMinute));

    private static RateLimitPartition<string> PerMinute(string partition, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        });

    /// <summary><paramref name="burst"/> requests at once, then <paramref name="perSecond"/> a second.</summary>
    internal static RateLimitPartition<string> Bucket(string partition, int burst, int perSecond) =>
        RateLimitPartition.GetTokenBucketLimiter(partition, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = burst, TokensPerPeriod = perSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 0
        });
}

/// <summary>
/// Limits applied inside a handler, once it knows whom a request is for: a ticket redemption (<c>/__ayr/{key}/session</c>) by its
/// launch's player, a WebSocket handshake by its ticket's player, each 30 a minute, and work file requests by their
/// launch's player across all their launches (anonymous launches by address). The routes' own policies only guard against
/// floods from one address (<see cref="RateLimits.AddressGuardPerMinute"/>) or, for work files, count each
/// launch on its own.
/// </summary>
public sealed class SubjectRateLimits : IDisposable
{
    public const int SessionsPerMinute = 30;
    public const int SocketsPerMinute = 30;

    /// <summary>
    /// Work file requests one caller may make at once across their launches: five times every file of the largest
    /// package (<see cref="RateLimits.WorkFileBurst"/>), so even reloading the biggest work a few times never waits,
    /// and a work of a few hundred files can be reloaded dozens of times.
    /// </summary>
    public static readonly int FileBurst = 5 * RateLimits.WorkFileBurst;

    /// <summary>
    /// Then this many a second: five launches at the per-launch rate (10 a second, which no single session can pass),
    /// so a person playing in several tabs never waits, while one address that launches 30 times a minute no longer
    /// gets 30 fresh bursts of 2,000.
    /// </summary>
    public const int FilesPerSecond = 50;

    /// <summary>
    /// Pictures count toward nobody's month, and one can have 4 MiB. <see cref="RateLimits.LimitMediaBytes"/> alone would let one
    /// address load 140 GB of them an hour.
    /// </summary>
    public const int PicturesPerDayMb = 4096;

    private readonly PartitionedRateLimiter<string> pictures = PartitionedRateLimiter.Create<string, string>(
        partition => RateLimitPartition.GetTokenBucketLimiter(partition, _ => Hourly(1024 * PicturesPerDayMb, 1024 * PicturesPerDayMb / 24)));

    public bool TryLoadPicture(string partition, long bytes)
    {
        using var lease = pictures.AttemptAcquire(partition, Kib(bytes));
        return lease.IsAcquired;
    }

    private static int Kib(long bytes) => (int)((bytes + 1023) / 1024);

    /// <summary>All of it at once, then so much an hour.</summary>
    private static TokenBucketRateLimiterOptions Hourly(int permits, int refill) => new()
    {
        TokenLimit = permits, TokensPerPeriod = Math.Max(1, refill), ReplenishmentPeriod = TimeSpan.FromHours(1), QueueLimit = 0
    };

    // One budget for browsers, pipelines and files from a chat.
    private readonly PartitionedRateLimiter<string> uploads;
    public bool TryUpload(string partition) => TryAcquire(uploads, partition);

    private readonly PartitionedRateLimiter<string> sessions = PerMinute(SessionsPerMinute);
    private readonly PartitionedRateLimiter<string> sockets = PerMinute(SocketsPerMinute);
    private readonly PartitionedRateLimiter<string> previews = PartitionedRateLimiter.Create<string, string>(
        partition => RateLimits.Bucket(partition, RateLimits.LaunchBurst, RateLimits.LaunchesPerSecond));
    private readonly PartitionedRateLimiter<string> files;

    /// <param name="uploadsPerMinute"><see cref="Storage.ProcessingOptions.UploadsPerMinute"/>.</param>
    public SubjectRateLimits(int uploadsPerMinute = 5) : this(FileBurst, FilesPerSecond, TimeSpan.FromSeconds(1), uploadsPerMinute) { }

    /// <summary>Other work file limits than <see cref="FileBurst"/> and <see cref="FilesPerSecond"/> (tests).</summary>
    public SubjectRateLimits(int fileBurst, int filesPerPeriod, TimeSpan filePeriod, int uploadsPerMinute = 5)
    {
        uploads = PerMinute(uploadsPerMinute);
        files = PartitionedRateLimiter.Create<string, string>(partition => RateLimitPartition.GetTokenBucketLimiter(
            partition, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = fileBurst, TokensPerPeriod = filesPerPeriod, ReplenishmentPeriod = filePeriod,
                QueueLimit = 0
            }));
    }

    /// <summary>
    /// Takes one ticket redemption from <paramref name="partition"/> (<see cref="RateLimits.Partition"/>).
    /// </summary>
    public bool TryRedeemSession(string partition) => TryAcquire(sessions, partition);

    /// <summary>
    /// Takes one preview's ticket redemption from <paramref name="partition"/>: as many as previews may be opened.
    /// </summary>
    public bool TryRedeemPreview(string partition) => TryAcquire(previews, partition);

    /// <summary>Takes one WebSocket handshake from <paramref name="partition"/>.</summary>
    public bool TryOpenSocket(string partition) => TryAcquire(sockets, partition);

    /// <summary>Takes one work file request (GET or HEAD) from <paramref name="partition"/>.</summary>
    public bool TryRequestFile(string partition) => TryAcquire(files, partition);

    private static bool TryAcquire(PartitionedRateLimiter<string> limiter, string partition)
    {
        using var lease = limiter.AttemptAcquire(partition);
        return lease.IsAcquired;
    }

    private static PartitionedRateLimiter<string> PerMinute(int permits) =>
        PartitionedRateLimiter.Create<string, string>(partition => RateLimitPartition.GetFixedWindowLimiter(
            partition, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
            }));

    public void Dispose()
    {
        pictures.Dispose();
        uploads.Dispose();
        sessions.Dispose();
        previews.Dispose();
        sockets.Dispose();
        files.Dispose();
    }
}
