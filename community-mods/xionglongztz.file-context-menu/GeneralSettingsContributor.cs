using System.Reactive;
using Avalonia;
using Avalonia.Threading;
using Everywhere.Configuration;
using Everywhere.I18N;
using xionglongztz.FileContextMenu.I18N;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// Adds the mod's switch to the headerless default row of the built-in "General" settings page
/// (the row that holds Software Update, Automatic Update Check and Launch at Startup).
/// <para>
/// The host settings page is generated from <see cref="SettingsItems"/> collections, so the switch is an
/// ordinary <see cref="SettingsBooleanItem"/> appended to that row. All UI access happens on the UI thread.
/// </para>
/// </summary>
internal sealed class GeneralSettingsContributor
{
    /// <summary>Group name used by the generator for rows without a visible header ("_...").</summary>
    internal const string DefaultRowGroupName = "_";

    private readonly Settings _settings;
    private readonly Func<bool> _initialValueProvider;
    private readonly Action<bool> _toggleRequested;

    private SettingsBooleanItem? _item;
    private SettingsItems? _owner;
    private IDisposable? _valueSubscription;
    private bool _isUpdatingValue;
    private bool _detached;

    public GeneralSettingsContributor(Settings settings, Func<bool> initialValueProvider, Action<bool> toggleRequested)
    {
        _settings = settings;
        _initialValueProvider = initialValueProvider;
        _toggleRequested = toggleRequested;
    }

    public bool IsAttached => _item is not null;

    /// <summary>Must be called on the UI thread.</summary>
    public void Attach()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_item is not null) return;

        var items = _settings.Common.SettingsItems;
        var row = items
            .OfType<SettingsGroupItem>()
            .FirstOrDefault(static group => string.Equals(group.GroupName, DefaultRowGroupName, StringComparison.Ordinal));
        var owner = row?.Children as SettingsItems ?? items;

        var item = new SettingsBooleanItem
        {
            HeaderKey = new DynamicLocaleKey(LocaleKey.FileContextMenuSettings_Header),
            DescriptionKey = new DynamicLocaleKey(LocaleKey.FileContextMenuSettings_Description),
            IsNullable = false
        };
        SetItemValueCore(item, _initialValueProvider());

        _valueSubscription = item.GetObservable(SettingsItem.ValueProperty).Subscribe(new AnonymousObserver<object?>(HandleValueChanged));
        owner.Add(item);

        _owner = owner;
        _item = item;
    }

    private void HandleValueChanged(object? value)
    {
        if (_isUpdatingValue || _detached || value is not bool enabled) return;
        _toggleRequested(enabled);
    }

    /// <summary>Reflects the actual registry state back into the switch. UI thread only.</summary>
    public void SetValueFromActual(bool isInstalled)
    {
        var item = _item;
        if (item is null || _detached) return;
        SetItemValueCore(item, isInstalled);
    }

    /// <summary>Lets the UI prevent concurrent toggles while an elevated registry update is running.</summary>
    public void SetInteractionEnabled(bool isEnabled)
    {
        var item = _item;
        if (item is null || _detached) return;
        item.IsEnabled = isEnabled;
    }

    private void SetItemValueCore(SettingsBooleanItem item, bool value)
    {
        _isUpdatingValue = true;
        try
        {
            item.Value = value;
        }
        finally
        {
            _isUpdatingValue = false;
        }
    }

    /// <summary>Removes the item and all subscriptions. Must be called on the UI thread.</summary>
    public void Detach()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_detached) return;
        _detached = true;

        _valueSubscription?.Dispose();
        _valueSubscription = null;

        var item = _item;
        var owner = _owner;
        _item = null;
        _owner = null;
        if (item is not null && owner is not null)
        {
            owner.Remove(item);
        }
    }

    /// <summary>
    /// Detaches the subscription only. Used during process exit when the UI dispatcher may already be
    /// shutting down and the visual tree is being torn down anyway.
    /// </summary>
    public void DetachWithoutDispatcher()
    {
        _detached = true;
        _valueSubscription?.Dispose();
        _valueSubscription = null;
        _item = null;
        _owner = null;
    }
}