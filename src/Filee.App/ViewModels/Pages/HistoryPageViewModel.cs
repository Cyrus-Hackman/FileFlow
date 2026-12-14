using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class HistoryPageViewModel(ILocalizer loc) : ObservableObject
{
    public string Title => loc["history.title"];
    public string Subtitle => loc["history.subtitle"];
}
