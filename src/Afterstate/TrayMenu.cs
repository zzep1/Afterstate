using System.ComponentModel;
using System.Globalization;
using Afterstate.Core;
using Forms = System.Windows.Forms;

namespace Afterstate;

internal sealed class TrayMenu(MainWindow window) : Forms.ContextMenuStrip
{
    private const int RecentLimit = 5;
    private const int PageSize = 20;

    protected override void OnOpening(CancelEventArgs e)
    {
        ShowItemToolTips = true;
        Rebuild();
        e.Cancel = false; // The menu is empty before the first right click.
        base.OnOpening(e);
    }

    internal void Rebuild()
    {
        // Clear alone would leave the old drop-downs and their handlers undisposed.
        while (Items.Count > 0) Items[0].Dispose();
        Items.Add(window.HasReport ? "Открыть отчёт" : "Открыть Afterstate", null, (_, _) => window.ShowFromTray());
        Items.Add("Быстрое сохранение", null, (_, _) => window.RequestQuickSave()).Enabled = !window.Launching && !window.HasReport;
        Items.Add(new Forms.ToolStripSeparator());
        if (window.Launching)
            Items.Add("Остановить запуск", null, (_, _) => window.StopLaunch());
        else if (!window.CanLaunchFromTray)
            Items.Add("Сначала завершите действие в Afterstate").Enabled = false;
        else
            AddSessions();
        Items.Add(new Forms.ToolStripSeparator());
        Items.Add("Выход", null, (_, _) => window.ExitApplication());
    }

    private void AddSessions()
    {
        var sessions = window.TraySessions.ToArray();
        if (sessions.Length == 0)
        {
            Items.Add("Нет сохранённых сессий").Enabled = false;
            return;
        }

        // The library is already sorted by activity, independently of the visible search results.
        var labels = sessions.ToDictionary(s => s.Id, Label);
        foreach (var group in sessions.GroupBy(s => labels[s.Id], StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1))
        {
            int number = 0;
            foreach (var session in group.OrderBy(s => s.Created).ThenBy(s => s.Id))
                labels[session.Id] += $"  ·  {++number}";
        }

        Forms.ToolStripMenuItem Entry(Session session)
        {
            Guid id = session.Id;
            var entry = new Forms.ToolStripMenuItem(labels[id]) { Tag = id, ToolTipText = session.Title };
            entry.Click += async (_, _) => await window.LaunchFromTrayAsync(id);
            return entry;
        }

        Items.Add("Запустить сессию").Enabled = false;
        foreach (var session in sessions.Take(RecentLimit)) Items.Add(Entry(session));
        if (sessions.Length <= RecentLimit) return;

        var all = new Forms.ToolStripMenuItem($"Все сессии ({sessions.Length})");
        Items.Add(all);
        var ordered = sessions.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Created).ThenBy(s => s.Id).ToArray();
        if (sessions.Length <= PageSize)
        {
            foreach (var session in ordered) all.DropDownItems.Add(Entry(session));
            return;
        }

        // Build only the requested page of a large library.
        foreach (var page in ordered.Chunk(PageSize))
        {
            int first = all.DropDownItems.Count * PageSize + 1;
            var range = new Forms.ToolStripMenuItem(
                $"{first}–{first + page.Length - 1}   {Short(page[0].Title, 18)}  …  {Short(page[^1].Title, 18)}");
            range.DropDownItems.Add("…");
            range.DropDownOpening += (_, _) =>
            {
                if (range.DropDownItems[0].Tag is Guid) return;
                range.DropDownItems[0].Dispose();
                foreach (var session in page) range.DropDownItems.Add(Entry(session));
            };
            all.DropDownItems.Add(range);
        }
    }

    private static string Label(Session session) => Short(session.Title, 38) +
        (string.IsNullOrWhiteSpace(session.Category) ? "" : "  ·  " + Short(session.Category, 16));

    private static string Short(string value, int limit)
    {
        var text = new StringInfo(value.ReplaceLineEndings(" ").Replace('\t', ' ').Trim());
        string label = text.LengthInTextElements > limit ? text.SubstringByTextElements(0, limit) + "…" : text.String;
        return label.Replace("&", "&&"); // WinForms treats a single ampersand as a mnemonic.
    }
}
