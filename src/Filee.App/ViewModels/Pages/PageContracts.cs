// Lightweight contracts connecting pages with the MainWindow shell (top search bar, cross-page navigation).

namespace Filee.App.ViewModels.Pages;

/// <summary>Implemented by pages whose content can be filtered by the top bar search box.</summary>
public interface ISearchablePage
{
    string Search { get; set; }
    string SearchPlaceholderKey => "topbar.search";
}

/// <summary>Implemented by pages that can trigger navigation to another workspace.</summary>
public interface INavigablePage
{
    void AttachNavigation(Action<string> navigate);
}
