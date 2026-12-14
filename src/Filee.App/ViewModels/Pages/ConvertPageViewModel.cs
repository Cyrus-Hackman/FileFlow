using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class ConvertPageViewModel(ILocalizer loc) : ObservableObject
{
    public string Title => loc["convert.title"];
    public string Subtitle => loc["convert.subtitle"];
}
