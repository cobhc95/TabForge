using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TabForge.Avalonia.Platform;
using TabForge.Platform;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Platform.Theme;
using TabForge.Presenters;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Services.Hotkeys;
using TabForge.Services.Settings;
using TabForge.Avalonia.Metrics;

namespace TabForge.Avalonia.Views;

// Owns: applying the Settings window's edits: the pending-changes list, discard question and the page, all and theme resets (partial of PreferencesWindow).
// Tests: TabForge.Avalonia.Tests.PreferencesWindowTests.

public sealed partial class PreferencesWindow
{
    /// <summary>Takes the edits as the saved settings and raises <see cref="Applied"/> once (the preview notice is left out: the owner's save tells its observers).</summary>
    public void Apply()
    {
        WriteLive(Working, preview: false);
        _baseline = PreferencesCatalog.Copy(Working);
        _savedRows = null;
        _dirty = false;
        RefreshChanges();
        Applied?.Invoke();
    }

    /// <summary>The rows of the saved snapshot: the values every change is compared with.</summary>
    private List<SettingDescriptor> SavedRows() => _savedRows ??= PreferencesCatalog.Build(PreferencesCatalog.Copy(_baseline));

    private List<SettingDescriptor>? _savedRows;

    /// <summary>"Page › Setting: old → new" for every row that differs from the saved settings.</summary>
    public List<string> PendingChanges() =>
        PreferencesPagePresenter.PendingChanges(SavedRows(), Rows, shortcutsChanged: false);

    IReadOnlyList<PreferencesPagePresenter.PreferenceChange> IPreferencesChangesHost.Changes() =>
        PreferencesPagePresenter.Changes(SavedRows(), Rows);

    void IPreferencesChangesHost.UndoChange(string key)
    {
        var saved = SavedRows().Single(r => r.Key == key).Get();
        Rows.Single(r => r.Key == key).Set(saved);
        if (key == UiScaleKey) Working.Appearance.UiScaleUserOverridden = _baseline.Appearance.UiScaleUserOverridden;   // undo puts back who chose the size, too
        MarkChanged();
        Rebuild();
    }

    private const string UiScaleKey = "appearance.uiscale";

    /// <summary>A reset of Interface size goes back to the default, which is the monitor's recommendation, not a size the user chose.</summary>
    private void ResetUiScaleToMonitor(IEnumerable<string> resetKeys)
    {
        if (!resetKeys.Contains(UiScaleKey)) return;
        Working.Appearance.UiScaleUserOverridden = false; // Reset explicitly restores automatic mode, even at the same size.
        MonitorUiScale.UseRecommended(this, Working.Appearance);
    }

    void IPreferencesChangesHost.JumpToChange(string key)
    {
        var row = Rows.Single(r => r.Key == key);
        // A row behind "More options" opens its group first, so the page shows it.
        var card = PreferencesPagePresenter.Cards(Rows.Where(r => r.Category == row.Category).ToList(), searching: false)
            .FirstOrDefault(c => c.More.Any(more => more.Key == key));
        if (card is not null) _openMore.Add(card.Category() + "|" + card.Group);
        ShowPage(row.Category);
        if (_shown.Any(s => s.Row.Key == key))
        {
            EditorOf(key).Focus();
            EditorOf(key).BringIntoView();
        }
    }

    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!_dirty || !Saved.General.ConfirmDiscardSettingsChanges) return true;
        var summary = DiscardPreferencesPresenter.Summarize(PreferencesPagePresenter.Changes(SavedRows(), Rows), ThemePresetRows());
        var dialog = new PreferencesDiscardWindow(summary);
        return await _host.ShowModal<MessageBoxAnswer?>(dialog, this) is MessageBoxAnswer.Yes;
    }

    /// <summary>The saved rows with only the chosen theme picked: the values the theme preset itself sets.</summary>
    private List<SettingDescriptor> ThemePresetRows()
    {
        var rows = PreferencesCatalog.Build(PreferencesCatalog.Copy(_baseline));   // its own rows: the cached saved rows keep the real saved values for Changes()
        rows.Single(r => r.Key == DiscardPreferencesPresenter.ThemeKey).Set(Rows.Single(r => r.Key == DiscardPreferencesPresenter.ThemeKey).Get());
        return rows;
    }

    public async Task ResetPageAsync()
    {
        var defaults = DefaultsByKey();
        var page = Rows.Where(r => r.Category == _page && r.Kind != SettingKind.Button).ToList();
        var changed = page.Count(r => PreferencesPagePresenter.ShowValue(r.Get()) != PreferencesPagePresenter.ShowValue(defaults[r.Key].Get()));
        if (changed == 0) { _status.Text = PreferencesPagePresenter.NoChangedSettings; return; }
        var prompt = PreferencesPagePresenter.ResetPage(_page, changed);
        if (!await Confirm(prompt)) return;
        // The theme goes first: its preset rewrites the colours the rows after it then restore.
        // A reset colour is the preset's again, not the user's: the next Dark/Light switch repaints it.
        Working.Appearance.WriteUnowned(() => { foreach (var row in page.OrderBy(r => r.Key == "appearance.thememode" ? 0 : 1)) row.Set(defaults[row.Key].Get()); });
        ResetUiScaleToMonitor(page.Select(r => r.Key));
        MarkChanged();
        Rebuild();
    }

    public async Task ResetAllAsync()
    {
        var prompt = PreferencesPagePresenter.ResetAll();
        if (!await Confirm(prompt)) return;
        // Only the Settings rows change: presets, layouts, folders, window sizes and last-used dialog options stay as they are.
        var defaults = DefaultsByKey();
        // The theme goes first: its preset rewrites the colours the rows after it then restore.
        foreach (var row in Rows.Where(r => r.Kind != SettingKind.Button).OrderBy(r => r.Key == "appearance.thememode" ? 0 : 1))
            row.Set(defaults[row.Key].Get());
        Working.Appearance.OverriddenColours = "";   // every colour is the preset's again: the next Dark/Light switch repaints them all
        ResetUiScaleToMonitor(new[] { UiScaleKey });
        ResetHotkeys(Working.Hotkeys);
        DropRows();   // the search registry holds the old shortcuts
        MarkChanged();
        Rebuild();
    }

    /// <summary>Returns the working shortcut settings to their defaults in place, so every holder keeps the same object.</summary>
    private static void ResetHotkeys(HotkeySettings keys)
    {
        var defaults = new HotkeySettings();
        keys.Preset = defaults.Preset;
        keys.Bindings.Clear();
        keys.Bindings2.Clear();
        keys.DisabledActions.Clear();
        keys.DisabledActions2.Clear();
    }

    /// <summary>The Theme card's reset: after a confirmation, the built-in theme keys go back to their defaults (the same keys).</summary>
    public async Task ResetThemeAsync()
    {
        var prompt = new ResetPrompt("Reset theme", "Restore the built-in theme: palette, sizing, typography, motion and the score page look?");
        if (!await Confirm(prompt)) return;
        var defaults = DefaultsByKey();
        Working.Appearance.WriteUnowned(() =>
        {
            foreach (var key in PreferencesPagePresenter.ThemeResetKeys)
            {
                var row = Rows.FirstOrDefault(r => r.Key == key);
                if (row is not null) row.Set(defaults[key].Get());
            }
        });
        ResetUiScaleToMonitor(PreferencesPagePresenter.ThemeResetKeys);
        MarkChanged();
        Rebuild();
    }

    private async Task<bool> Confirm(ResetPrompt prompt) =>
        await AvaloniaMessageBox.Show(_host, this, prompt.Message, prompt.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == MessageBoxAnswer.Yes;
}
