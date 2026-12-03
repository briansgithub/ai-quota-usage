using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Dashboard card for the copy of every PC's prompts kept from the agent-dispatch hub: counts per PC,
/// the latest prompts, sync, export (JSON Lines) and the hub address. Matches the Android
/// "Prompt History on This Phone" card.
/// </summary>
internal sealed class PromptHistoryCard : StackPanel
{
    private const int RecentCount = 12;
    private readonly AppHost _host;
    private readonly StackPanel _summary = new();
    private readonly StackPanel _recent = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _message = Ui.T("", Theme.BarBrush, 12);
    private readonly Button _sync;
    private readonly Button _export;
    private readonly TextBox _hub;
    private int _shownVersion = -1;

    public PromptHistoryCard(AppHost host)
    {
        _host = host;
        Children.Add(DisplaySettingsPanel.GroupTitle("PROMPT HISTORY"));
        var hint = Ui.T(
            "Every prompt the dispatch hub has recorded, from every PC, saved on this PC and kept up to date after each refresh. Export it as JSON Lines for analysis.",
            Theme.MutedBrush, 12);
        hint.Margin = new Thickness(0, 4, 0, 8);
        Children.Add(hint);
        Children.Add(_summary);
        Children.Add(_recent);

        _sync = Ui.Primary("Sync now", async (_, _) => await SyncNow());
        _export = Ui.Ghost("Export…", (_, _) => Export());
        var folder = Ui.Ghost("Open folder", (_, _) => OpenFolder());
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in new[] { _sync, _export, folder })
        {
            b.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(b);
        }
        Children.Add(buttons);

        var hubLabel = Ui.T("Dispatch hub (Tailscale)", Theme.MutedBrush, 12);
        hubLabel.Margin = new Thickness(0, 10, 0, 2);
        Children.Add(hubLabel);
        _hub = new TextBox
        {
            Text = host.Settings.DispatchHubUrl,
            Background = Theme.ChromeBrush,
            Foreground = Theme.TextBrush,
            BorderBrush = Theme.OutlineBrush,
            CaretBrush = Theme.TextBrush,
            FontFamily = new FontFamily("Consolas"),
            Padding = new Thickness(4, 3, 4, 3)
        };
        _hub.LostFocus += (_, _) => SaveHub();
        _hub.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) SaveHub(); };
        Children.Add(_hub);
        _message.Margin = new Thickness(0, 6, 0, 0);
        Children.Add(_message);
    }

    /// <summary>Rebuilds only after a sync (the dashboard binds every second).</summary>
    public void RefreshIfChanged()
    {
        if (_shownVersion == _host.PromptHistoryVersion) return;
        _shownVersion = _host.PromptHistoryVersion;
        Rebuild();
    }

    private void Rebuild()
    {
        var file = _host.PromptHistory;
        var meta = file.Meta();
        var count = file.Count;
        _summary.Children.Clear();
        var perPc = string.Join(" · ", file.CountsByMachine().Select(kv => $"{kv.Key} {kv.Value}"));
        _summary.Children.Add(Ui.T(
            $"{count} prompts stored" + (perPc.Length > 0 ? $"  ({perPc})" : ""),
            Theme.TextBrush, 13, FontWeights.SemiBold));
        var synced = meta.LastSyncMs > 0
            ? NyTime.AtZone(meta.LastSyncMs).ToString("M/d h:mm tt", CultureInfo.InvariantCulture)
            : "never";
        _summary.Children.Add(Ui.T(
            $"Last synced: {synced}" + (meta.Node.Length > 0 ? $" from {meta.Node}" : ""),
            Theme.MutedBrush, 12));
        if (!string.IsNullOrEmpty(meta.LastError))
            _summary.Children.Add(Ui.T("Last error: " + meta.LastError, Theme.ImminentBrush, 12));
        _export.IsEnabled = count > 0;

        _recent.Children.Clear();
        foreach (var row in file.Recent(RecentCount))
            _recent.Children.Add(RecentRow(row));
    }

    private static FrameworkElement RecentRow(LedgerRow row)
    {
        var when = NyTime.AtZone((long)(row.CreatedAt * 1000)).ToString("M/d h:mm tt", CultureInfo.InvariantCulture);
        var pct = row.FiveHourPct > 0 ? $" · {row.FiveHourPct.ToString("0.##", CultureInfo.InvariantCulture)}% 5hr" : "";
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var title = Ui.T(string.IsNullOrWhiteSpace(row.Title) ? "(prompt)" : row.Title!, Theme.TextBrush, 12, wrap: TextWrapping.NoWrap);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.ToolTip = row.Title;
        stack.Children.Add(title);
        stack.Children.Add(Ui.T(
            $"{when} · {row.Machine ?? "?"} · {row.Source ?? "?"}" + (string.IsNullOrEmpty(row.Model) ? "" : $" · {row.Model}") + pct,
            Theme.MutedBrush, 11));
        return stack;
    }

    private async Task SyncNow()
    {
        SaveHub();
        _sync.IsEnabled = false;
        _sync.Content = "Syncing…";
        _message.Text = await _host.SyncPromptHistory(force: true);
        _sync.Content = "Sync now";
        _sync.IsEnabled = true;
    }

    private void SaveHub()
    {
        var value = _hub.Text.Trim();
        if (value.Length == 0) value = PromptLedger.DefaultHubUrl;
        if (value != _host.Settings.DispatchHubUrl) _host.Settings.DispatchHubUrl = value;
        _hub.Text = _host.Settings.DispatchHubUrl;
    }

    private void Export()
    {
        var src = _host.PromptHistory.FilePath;
        if (!File.Exists(src)) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"prompt-history-{DateTime.Now:yyyy-MM-dd}.jsonl",
            Filter = "JSON Lines (*.jsonl)|*.jsonl|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.Copy(src, dialog.FileName, overwrite: true);
            _message.Text = $"Exported {_host.PromptHistory.Count} prompts";
        }
        catch (Exception ex)
        {
            _message.Text = "Export failed: " + ex.Message;
        }
    }

    private void OpenFolder()
    {
        var path = _host.PromptHistory.FilePath;
        var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{Path.GetDirectoryName(path)}\"";
        try { Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true }); }
        catch (Exception ex) { _message.Text = "Could not open the folder: " + ex.Message; }
    }
}
