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

    public static TBuilder LimitLaunches<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("launch", 30);

    /// <summary>
    /// Creating, changing, publishing and deleting titles. A plan limits how many there are, not how often they come and go, and each one
    /// that goes public is new in the catalog.
    /// </summary>
    public static TBuilder LimitTitleChanges<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("title-changes", 60);

    /// <summary>
    /// What a publisher or player changes around titles: a gallery's texts and order, gamelets, collections and jams. More than
    /// titles themselves, because a script may go through all of a workspace's.
    /// </summary>
    public static TBuilder LimitEdits<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("edits", 120);

    /// <summary>Pictures and music: a publisher can fill a gallery in one sitting.</summary>
    public static TBuilder LimitMediaUploads<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("media-upload", 20);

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
    /// A ticket redemption (<c>/__session</c>) or a WebSocket handshake carries no token, so the route's own policy
    /// can only count its address: <c>game-session</c> and <c>socket-connect</c> are generous guards against floods
    /// from one address, and <see cref="SubjectRateLimits"/> counts each signed-in player once their launch or
    /// ticket names them.
    /// </summary>
    public const int AddressGuardPerMinute = 300;

    /// <summary>
    /// <c>catalog</c>: the public catalog and game details, which ask Accounts about every listed
    /// publisher. A token bucket per caller: 120 at once, then 2 a second. Browsing (a page, a scroll, a game's page)
    /// makes a few requests a minute; this only stops a loop.
    /// </summary>
    public const int CatalogBurst = 120;
    public const int CatalogPerSecond = 2;

    /// <summary>
    /// <c>media-bytes</c>: image renditions, which have the access of the game's details. A catalog page shows a logo
    /// and a cover for each of its 24 games (public ones are cached by the browser for five minutes), so: 600 at
    /// once, then 10 a second, per caller.
    /// </summary>
    public const int MediaBurst = 600;
    public const int MediaPerSecond = 10;

    /// <summary>Game file requests one launch may make at once (<c>game-files</c>): every file of the largest package.</summary>
    public const int GameFileBurst = Ayrport.Application.Publishing.GamePackageInspector.MaxFiles;

    /// <summary>
    /// <c>gamelet-launch</c>: opening gamelets one after another while scrolling, warm-ups included. 90 at once, then
    /// 2 a second, per caller. Their sessions are counted the same way (<see cref="SubjectRateLimits"/>).
    /// </summary>
    public const int GameletBurst = 90;
    public const int GameletsPerSecond = 2;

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

    public static TBuilder LimitGameletLaunches<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("gamelet-launch", context => Bucket(Caller(context), GameletBurst, GameletsPerSecond));

    /// <summary>
    /// Game files (GET and HEAD) on a launch's own origin, per launch. Every request asks Accounts for the right to
    /// serve, so one session can't turn a request loop into one there. The burst is every
    /// file of the largest package, so loading each file once never waits; after that, 10 a second. The handler also
    /// counts each request for the launch's player (<see cref="SubjectRateLimits.TryRequestFile"/>), so many launches
    /// by one caller don't each bring a fresh allowance.
    /// </summary>
    public static TBuilder LimitGameFiles<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("game-files", context =>
            context.RequestServices.GetRequiredService<GameDeliverySettings>().TryGameHost(context.Request.Host.Host, out var launchId)
                ? Bucket("launch:" + launchId.ToString("N"), GameFileBurst, 10)
                : RateLimitPartition.GetNoLimiter("not-a-game-host"));

    /// <summary>300 a minute, per caller and game.</summary>
    public static TBuilder LimitGameServices<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.Limit("game-services", context => PerMinute(Caller(context) + ":" + context.Request.RouteValues["gameId"], 300));

    public static TBuilder LimitSocketConnects<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("socket-connect");

    public static TBuilder LimitGameSessions<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.LimitAddress("game-session");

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
/// Limits applied inside a handler, once it knows whom a request is for: a ticket redemption (<c>/__session</c>) by its
/// launch's player, a WebSocket handshake by its ticket's player, each 30 a minute, and game file requests by their
/// launch's player across all their launches (anonymous launches by address), and what one visitor downloads of one
/// workspace's titles. The routes' own policies only guard
/// against floods from one address (<see cref="RateLimits.AddressGuardPerMinute"/>) or, for game files, count each
/// launch on its own.
/// </summary>
public sealed class SubjectRateLimits : IDisposable
{
    public const int SessionsPerMinute = 30;
    public const int SocketsPerMinute = 30;

    /// <summary>
    /// Game file requests one caller may make at once across their launches: five times every file of the largest
    /// package (<see cref="RateLimits.GameFileBurst"/>), so even reloading the biggest game a few times never waits,
    /// and a game of a few hundred files can be reloaded dozens of times.
    /// </summary>
    public const int FileBurst = 5 * RateLimits.GameFileBurst;

    /// <summary>
    /// Then this many a second: five launches at the per-launch rate (10 a second, which no single session can pass),
    /// so a person playing in several tabs never waits, while one address that launches 30 times a minute no longer
    /// gets 30 fresh bursts of 2,000.
    /// </summary>
    public const int FilesPerSecond = 50;

    /// <summary>
    /// One visitor's share of what a workspace's plan lets be downloaded in a month (<c>monthly_delivery_mb</c>): this part of
    /// it at once, and as much again over <see cref="VisitorShareDays"/>, so three twentieths of the month. Without it one address
    /// could use up the month in minutes, and every title of that workspace would be paused until the 1st. Each replica counts
    /// on its own, so with four of them it is six tenths, or eight of a plan so small that the largest package decides, which
    /// still leaves something for everybody else.
    /// </summary>
    public const int VisitorSharePart = 20;

    public const int VisitorShareDays = 15;

    /// <summary>
    /// A share is never less than the largest package unpacked, so anything can be opened once, unless that is itself more than
    /// a quarter of a small plan's month.
    /// </summary>
    public const int LeastVisitorShareMb = (int)(Ayrport.Application.Publishing.GamePackageInspector.MaxExpandedBytes / (1024 * 1024));

    private readonly PartitionedRateLimiter<Share> downloads = PartitionedRateLimiter.Create<Share, Share>(
        share => RateLimitPartition.GetTokenBucketLimiter(share, _ => VisitorShare(share.LimitMb)));

    /// <summary>What one visitor may download of a workspace with this limit, in KiB: the unit that a limiter can count in.</summary>
    private readonly record struct Share(string Visitor, string WorkspaceId, int LimitMb)
    {
        public int Kib { get; } = VisitorShare(LimitMb).TokenLimit;
    }

    /// <summary>The share under a plan with this limit, in KiB.</summary>
    public static TokenBucketRateLimiterOptions VisitorShare(int limitMb)
    {
        var month = 1024 * Math.Clamp(limitMb, 1, 1024 * 1024);
        var part = month / VisitorSharePart;
        return Hourly(Math.Max(part, Math.Min(1024 * LeastVisitorShareMb, month / 4)), part / (24 * VisitorShareDays));
    }

    /// <summary>
    /// Takes <paramref name="bytes"/> from the share of <paramref name="partition"/> (<see cref="RateLimits.Partition"/>).
    /// </summary>
    public bool TryDownload(string partition, string workspaceId, int limitMb, long bytes)
    {
        var share = new Share(partition, workspaceId, limitMb);
        using var lease = downloads.AttemptAcquire(share, Math.Min(Kib(bytes), share.Kib));
        return lease.IsAcquired;
    }

    /// <summary>Whether enough of it is left to open something: a sixteenth.</summary>
    public bool HasShareLeft(string partition, string workspaceId, int limitMb)
    {
        var share = new Share(partition, workspaceId, limitMb);
        return downloads.GetStatistics(share) is not { } now || now.CurrentAvailablePermits >= share.Kib / 16;
    }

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

    // One budget for browser, CI, desktop ZIPs and in-chat files.
    private readonly PartitionedRateLimiter<string> uploads = PerMinute(5);
    public bool TryUpload(string partition) => TryAcquire(uploads, partition);

    private readonly PartitionedRateLimiter<string> sessions = PerMinute(SessionsPerMinute);
    private readonly PartitionedRateLimiter<string> sockets = PerMinute(SocketsPerMinute);
    private readonly PartitionedRateLimiter<string> gamelets = PartitionedRateLimiter.Create<string, string>(
        partition => RateLimits.Bucket(partition, RateLimits.GameletBurst, RateLimits.GameletsPerSecond));
    private readonly PartitionedRateLimiter<string> files;

    public SubjectRateLimits() : this(FileBurst, FilesPerSecond, TimeSpan.FromSeconds(1)) { }

    /// <summary>Other game file limits than <see cref="FileBurst"/> and <see cref="FilesPerSecond"/> (tests).</summary>
    public SubjectRateLimits(int fileBurst, int filesPerPeriod, TimeSpan filePeriod) =>
        files = PartitionedRateLimiter.Create<string, string>(partition => RateLimitPartition.GetTokenBucketLimiter(
            partition, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = fileBurst, TokensPerPeriod = filesPerPeriod, ReplenishmentPeriod = filePeriod,
                QueueLimit = 0
            }));

    /// <summary>
    /// Takes one ticket redemption from <paramref name="partition"/> (<see cref="RateLimits.Partition"/>).
    /// </summary>
    public bool TryRedeemSession(string partition) => TryAcquire(sessions, partition);

    /// <summary>
    /// Takes one gamelet's ticket redemption from <paramref name="partition"/>: as many as gamelets may be opened.
    /// </summary>
    public bool TryRedeemGamelet(string partition) => TryAcquire(gamelets, partition);

    /// <summary>Takes one WebSocket handshake from <paramref name="partition"/>.</summary>
    public bool TryOpenSocket(string partition) => TryAcquire(sockets, partition);

    /// <summary>Takes one game file request (GET or HEAD) from <paramref name="partition"/>.</summary>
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
        downloads.Dispose();
        pictures.Dispose();
        uploads.Dispose();
        sessions.Dispose();
        gamelets.Dispose();
        sockets.Dispose();
        files.Dispose();
    }
}
