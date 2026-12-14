// Main window: sidebar navigation + top bar + current workspace page.

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.ViewModels;

/// <summary>Navigation entry. <see cref="Title"/> follows the UI language.</summary>
public sealed partial class NavItem(string key, string titleKey, string iconKey, Type pageType) : ObservableObject
{
    public string Key { get; } = key;
    public string TitleKey { get; } = titleKey;
    public Geometry? Icon { get; } = Application.Current?.FindResource(iconKey) as Geometry;
    public Type PageType { get; } = pageType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private string _title = "";

    /// <summary>The navigation is collapsed to icons: the title is hidden and shown as a tooltip instead.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip), nameof(ShowTitle))]
    private bool _collapsed;

    public bool ShowTitle => !Collapsed;

    /// <summary>The tooltip: the title while collapsed (no text is shown then), else none.</summary>
    public string? Tip => Collapsed ? Title : null;

    public void Refresh(ILocalizer loc) => Title = loc[TitleKey];
}

/// <summary>Sub-navigation tab inside the Settings workspace.</summary>
public sealed partial class SettingsSectionItem(string key, string titleKey, Type pageType) : ObservableObject
{
    public string Key { get; } = key;
    public string TitleKey { get; } = titleKey;
    public Type PageType { get; } = pageType;

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private bool _isSelected;

    public void Refresh(ILocalizer loc) => Title = loc[TitleKey];
}

/// <summary>
/// One per main window (<see cref="WindowService.ShowMain"/>); disposed with it, which drops its subscriptions on the
/// long-lived services and the current page.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly ThemeService? _theme;
    private readonly ConversionService? _conversions;
    private readonly ILogger _log;
    private readonly Func<Type, ObservableObject> _createPage;
    private SettingsSectionItem? _pendingSettingsSection;
    private bool _syncingTopSearch;
    private bool _disposed;

    /// <summary>Width of the navigation with its titles, and collapsed to icons.</summary>
    private const double NavExpandedWidth = 230;
    private const double NavCollapsedWidth = 64;

    /// <summary>The repository, for the GitHub button above the version.</summary>
    public string RepositoryUrl => UpdateService.RepositoryUrl;

    public MainWindowViewModel(IServiceProvider services, ILocalizer loc, UpdateService updates, UserDataStore store)
        : this(services, loc, updates, store, services.GetService<ILogger<MainWindowViewModel>>() ?? (ILogger)NullLogger.Instance,
            type => (ObservableObject)ActivatorUtilities.CreateInstance(services, type))
    {
    }

    /// <summary><paramref name="createPage"/> builds a page's view model from its type (tests pass one that throws).</summary>
    internal MainWindowViewModel(IServiceProvider services, ILocalizer loc, UpdateService updates, UserDataStore store,
        ILogger log, Func<Type, ObservableObject> createPage)
    {
        _services = services;
        _loc = loc;
        _store = store;
        _theme = services.GetService<ThemeService>();
        _conversions = services.GetService<ConversionService>();
        _log = log;
        _createPage = createPage;
        _isNavCollapsed = store.Settings.NavCollapsed;
        Updates = updates;
        updates.PropertyChanged += OnUpdatesChanged;
        if (_conversions is not null)
            _conversions.Jobs.CollectionChanged += OnJobsChanged;
        store.SettingsChanged += OnSettingsChanged;

        RefreshVersionTexts();
        Items =
        [
            new("home", "nav.home", "Icon.Home", typeof(HomePageViewModel)),
            new("convert", "nav.convert", "Icon.Convert", typeof(ConvertPageViewModel)),
            new("compress", "nav.compress", "Icon.Compress", typeof(CompressPageViewModel)),
            new("organize", "nav.organize", "Icon.Organize", typeof(OrganizePageViewModel)),
            new("pdf", "nav.pdf", "Icon.Pdf", typeof(PdfToolsPageViewModel)),
            new("history", "nav.history", "Icon.History", typeof(HistoryPageViewModel)),
            new("settings", "nav.settings", "Icon.Settings", typeof(GeneralPageViewModel)),
        ];
        SettingsSections =
        [
            new("general", "nav.general", typeof(GeneralPageViewModel)),
            new("theme", "nav.theme", typeof(ThemePageViewModel)),
            new("presets", "nav.presets", typeof(PresetsPageViewModel)),
            new("toolbar", "nav.toolbar", typeof(ToolbarPageViewModel)),
            new("triggers", "nav.triggers", typeof(TriggersPageViewModel)),
            new("watch", "nav.watch", typeof(WatchFoldersPageViewModel)),
            new("fields", "nav.fields", typeof(FieldsPageViewModel)),
            new("engines", "nav.engines", typeof(EnginesPageViewModel)),
            new("about", "nav.about", typeof(AboutPageViewModel)),
        ];
        foreach (var item in Items)
        {
            item.Refresh(loc);
            item.Collapsed = _isNavCollapsed;
        }
        foreach (var section in SettingsSections)
            section.Refresh(loc);
        _selectedSettingsSection = SettingsSections[0];
        _selectedSettingsSection.IsSelected = true;

        loc.LanguageChanged += OnLanguageChanged;
        _selectedItem = Items[0];
        _currentPage = CreatePage(Items[0]);
        SyncPageContracts(_currentPage);
        RefreshTopBar();
    }

    public IReadOnlyList<NavItem> Items { get; }
    public IReadOnlyList<SettingsSectionItem> SettingsSections { get; }

    /// <summary>The navigation shows only icons (with tooltips), as the user left it (<see cref="AppSettings.NavCollapsed"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavWidth), nameof(NavPadding), nameof(NavToggleTip))]
    private bool _isNavCollapsed;

    public double NavWidth => IsNavCollapsed ? NavCollapsedWidth : NavExpandedWidth;

    /// <summary>Room around the navigation's content; less when collapsed, so an icon fits the rail.</summary>
    public Thickness NavPadding => new(IsNavCollapsed ? 10 : 14, 18);

    /// <summary>Tooltip and screen-reader name of the button that collapses or expands the navigation.</summary>
    public string NavToggleTip => _loc[IsNavCollapsed ? "nav.expand" : "nav.collapse"];

    [RelayCommand]
    private void ToggleNav() => IsNavCollapsed = !IsNavCollapsed;

    partial void OnIsNavCollapsedChanged(bool value)
    {
        foreach (var item in Items)
            item.Collapsed = value;
        _store.SaveNavCollapsed(value);
    }

    /// <summary>Update state for the bottom of the navigation (version, "update available" button).</summary>
    public UpdateService Updates { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsActive), nameof(CurrentPageTitle))]
    private NavItem _selectedItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPageTitle))]
    private SettingsSectionItem _selectedSettingsSection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageScroll), nameof(ShowTopSearch))]
    private ObservableObject _currentPage;

    public bool IsSettingsActive => SelectedItem.Key == "settings";

    public string CurrentPageTitle => IsSettingsActive
        ? $"{SelectedItem.Title} · {SelectedSettingsSection.Title}"
        : SelectedItem.Title;

    [ObservableProperty] private string _topSearchQuery = "";

    public bool ShowTopSearch => CurrentPage is ISearchablePage;

    public bool IsDarkTheme =>
        _store.Settings.Theme.Mode == ThemeMode.Dark ||
        (_store.Settings.Theme.Mode == ThemeMode.System && Application.Current?.ActualThemeVariant == ThemeVariant.Dark);

    [ObservableProperty] private int _activeQueueCount;
    public bool HasActiveQueue => ActiveQueueCount > 0;

    /// <summary>
    /// Pages scroll as a whole, except pages that fit the window height and scroll their own parts
    /// (<see cref="IFitsWindowHeight"/>, e.g. the presets list and editor).
    /// </summary>
    public ScrollBarVisibility PageScroll => CurrentPage is IFitsWindowHeight ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private string _updateText = "";
    [ObservableProperty] private string _updateTip = "";

    /// <summary>Downloads and runs the new installer (or opens the download page in a portable copy).</summary>
    [RelayCommand]
    private Task DownloadUpdate() => AppHost.Get<WindowService>().StartUpdateAsync(Updates);

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = IsDarkTheme ? ThemeMode.Light : ThemeMode.Dark;
        _store.Settings.Theme.Mode = next;
        _theme?.Apply(_store.Settings.Theme, _loc.Language, CustomTheme.Load(_store.Directory, _log));
        _store.SaveSettings();
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    [RelayCommand]
    private void OpenSettings() => Navigate("settings");

    [RelayCommand]
    private void OpenConvertQueue() => Navigate("convert");

    [RelayCommand]
    private void SelectSettingsSection(SettingsSectionItem? section)
    {
        if (section is null)
            return;
        Navigate(section.Key);
    }

    partial void OnTopSearchQueryChanged(string value)
    {
        if (_syncingTopSearch)
            return;
        if (CurrentPage is ISearchablePage searchable)
            searchable.Search = value;
    }

    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshQueueCount();

    private void OnSettingsChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(IsDarkTheme));

    private void RefreshQueueCount()
    {
        ActiveQueueCount = _conversions?.Jobs.Count(j => j.IsRunning) ?? 0;
        OnPropertyChanged(nameof(HasActiveQueue));
    }

    private void OnUpdatesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (UpdateTexts.Affects(e.PropertyName))
            RefreshVersionTexts();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var item in Items)
            item.Refresh(_loc);
        foreach (var section in SettingsSections)
            section.Refresh(_loc);
        OnPropertyChanged(nameof(NavToggleTip));
        OnPropertyChanged(nameof(CurrentPageTitle));
        RefreshVersionTexts();
        var rebuilt = CreatePageForCurrentSelection();
        CurrentPage = rebuilt; // rebuild so code-generated labels update too
    }

    private void RefreshVersionTexts()
    {
        VersionText = _loc.Format("about.version", UpdateService.CurrentVersion);
        UpdateText = UpdateTexts.Short(Updates, _loc);
        var changes = UpdateTexts.Changes(Updates, _loc);
        UpdateTip = UpdateTexts.Status(Updates, _loc)
                    ?? $"{_loc[$"update.level.{Updates.Level}"]}{Environment.NewLine}{(changes.Length > 0 ? changes + Environment.NewLine : "")}{_loc[UpdateTexts.HowKey]}";
    }

    public void Navigate(string key)
    {
        if (SettingsSections.FirstOrDefault(s => s.Key == key) is { } section)
        {
            SetSelectedSettingsSection(section);
            var settingsNav = Items.First(i => i.Key == "settings");
            if (!ReferenceEquals(SelectedItem, settingsNav))
            {
                _pendingSettingsSection = section;
                SelectedItem = settingsNav;
            }
            else
            {
                CurrentPage = CreatePage(section.PageType, section.Key, section.Title);
            }
            return;
        }

        var item = Items.FirstOrDefault(i => i.Key == key);
        if (item is not null)
        {
            if (ReferenceEquals(SelectedItem, item) && item.Key == "settings")
                CurrentPage = CreatePage(SelectedSettingsSection.PageType, SelectedSettingsSection.Key, SelectedSettingsSection.Title);
            else
                SelectedItem = item;
        }
    }

    private void SetSelectedSettingsSection(SettingsSectionItem section)
    {
        foreach (var s in SettingsSections)
            s.IsSelected = ReferenceEquals(s, section);
        SelectedSettingsSection = section;
    }

    // Pages are recreated on every visit so they always reflect the latest settings. A navigation list that loses its
    // selection keeps the open page (Choices.Restore).
    partial void OnSelectedItemChanged(NavItem? oldValue, NavItem newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SelectedItem = v))
            CurrentPage = CreatePageForCurrentSelection();
    }

    // Old pages may hold event subscriptions on long-lived services.
    partial void OnCurrentPageChanged(ObservableObject? oldValue, ObservableObject newValue)
    {
        (oldValue as IDisposable)?.Dispose();
        SyncPageContracts(newValue);
        RefreshTopBar();
    }

    private ObservableObject CreatePageForCurrentSelection()
    {
        if (SelectedItem.Key == "settings")
        {
            var section = _pendingSettingsSection ?? SelectedSettingsSection;
            _pendingSettingsSection = null;
            SetSelectedSettingsSection(section);
            return CreatePage(section.PageType, section.Key, section.Title);
        }
        return CreatePage(SelectedItem);
    }

    private void SyncPageContracts(ObservableObject page)
    {
        if (page is INavigablePage navigable)
            navigable.AttachNavigation(Navigate);
        _syncingTopSearch = true;
        try
        {
            TopSearchQuery = page is ISearchablePage searchable ? searchable.Search : "";
        }
        finally
        {
            _syncingTopSearch = false;
        }
    }

    private void RefreshTopBar()
    {
        OnPropertyChanged(nameof(CurrentPageTitle));
        OnPropertyChanged(nameof(IsSettingsActive));
        OnPropertyChanged(nameof(ShowTopSearch));
        OnPropertyChanged(nameof(IsDarkTheme));
        RefreshQueueCount();
    }

    // A page that throws while it is built (its view model here, its view in ViewLocator) would otherwise be lost inside
    // the navigation's binding: the old page stayed on screen and the log said nothing (#1327).
    private ObservableObject CreatePage(NavItem item) => CreatePage(item.PageType, item.Key, item.Title);

    private ObservableObject CreatePage(Type pageType, string key, string title)
    {
        try
        {
            return _createPage(pageType);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not open the {Page} page", key);
            return new ErrorPageViewModel(title);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Updates.PropertyChanged -= OnUpdatesChanged;
        if (_conversions is not null)
            _conversions.Jobs.CollectionChanged -= OnJobsChanged;
        _store.SettingsChanged -= OnSettingsChanged;
        _loc.LanguageChanged -= OnLanguageChanged;
        (CurrentPage as IDisposable)?.Dispose();
    }
}
