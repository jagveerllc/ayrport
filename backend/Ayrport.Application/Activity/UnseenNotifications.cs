using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Notifications;
using Jagveer.Platform.Runtime.Email;
using MediatR;
using EmailReader = Jagveer.Platform.Runtime.Email.NotificationReader;

namespace Ayrport.Application.Activity;

/// <summary>What the shared packages email people about when they haven't seen it: <see cref="NotificationKinds.Emailed"/>.</summary>
public sealed class UnseenNotifications(INotificationStore store, ISender sender) : IUnseenNotifications
{
    public Task<IReadOnlyList<EmailReader>> PeopleAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        store.ListUnseenAsync(from, to, ct);

    /// <summary>As their own page lists it, with the workspaces that Accounts names now.</summary>
    public async Task<IReadOnlyList<NotificationItem>> ReadAsync(string sub, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct)
    {
        var page = await sender.Send(new ListNotificationsQuery(sub, new NotificationCursor(to, Guid.AllBitsSet).ToString(),
            Unread: true, NotificationKinds.Emailed, EmailClient.MaxItems), ct);
        return [.. page.Items.Where(item => item.CreatedAt > from)];
    }

    public Task SetMailedAsync(string sub, DateTimeOffset to, CancellationToken ct) => store.SetMailedAsync(sub, to, ct);
}
