using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class CompressPageViewModel(ILocalizer loc) : ObservableObject
{
    public string Title => loc["compress.title"];
    public string Subtitle => loc["compress.subtitle"];
}
