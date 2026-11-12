using System.Text.Json;

namespace RunWise.Services;

public sealed record InboxItem(string Id, string Icon, string Title, string Body, string? Route, DateTime TimeUtc, bool Read);

// History of the notifications RunWise has sent, shown under "Earlier" on the Notifications page.
// Stored on the phone; the background job adds to it too, so Changed can fire off the UI thread.
public static class NotificationInbox
{
    private const string Key = "notif_inbox";
    private const int MaxItems = 30;
    private static readonly object Gate = new();

    public static event Action? Changed;

    public static List<InboxItem> GetAll()
    {
        lock (Gate) return Load();
    }

    public static int UnreadCount
    {
        get { lock (Gate) return Load().Count(i => !i.Read); }
    }

    public static void Add(string icon, string title, string body, string? route)
    {
        lock (Gate)
        {
            var items = Load();
            items.Insert(0, new InboxItem(Guid.NewGuid().ToString("N"), icon, title, body, route, DateTime.UtcNow, false));
            Save(items.Take(MaxItems).ToList());
        }
        Raise();
    }

    public static void MarkAllRead()
    {
        lock (Gate)
        {
            var items = Load();
            if (items.All(i => i.Read)) return;
            Save(items.Select(i => i with { Read = true }).ToList());
        }
        Raise();
    }

    public static void Clear()
    {
        lock (Gate) Save(new List<InboxItem>());
        Raise();
    }

    private static List<InboxItem> Load()
    {
        try
        {
            var json = Preferences.Default.Get(Key, "");
            return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<List<InboxItem>>(json) ?? new();
        }
        catch { return new(); }
    }

    private static void Save(List<InboxItem> items)
    {
        try { Preferences.Default.Set(Key, JsonSerializer.Serialize(items)); } catch { }
    }

    private static void Raise()
    {
        try { Changed?.Invoke(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
