namespace Afterstate.Core;

public static class QuickSave
{
    // Only programs identified from a window can be refreshed automatically.
    // In particular, different shortcuts can launch different profiles of the same app.
    public static SessionItem[] Candidates(IEnumerable<SessionItem> running) =>
        running.Where(item => item.CanFocus && item.IsValid())
            .DistinctBy(item => item.Target, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    public static SessionItem[] Merge(IEnumerable<SessionItem> original, IEnumerable<SessionItem> selected)
    {
        var kept = new List<SessionItem>();
        var windows = Candidates(selected);
        var remaining = windows.Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in original)
        {
            bool selectedAgain = remaining.Remove(row.Target);
            if (!row.FromQuickSave || selectedAgain) kept.Add(row);
        }
        foreach (var window in windows)
        {
            if (remaining.Contains(window.Target)) kept.Add(window with { FromQuickSave = true });
        }
        return kept.ToArray();
    }
}
