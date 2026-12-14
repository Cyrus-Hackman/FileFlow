using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class OrganizePageViewModel(ILocalizer loc) : ObservableObject
{
    public string Title => loc["organize.title"];
    public string Subtitle => loc["organize.subtitle"];
}
