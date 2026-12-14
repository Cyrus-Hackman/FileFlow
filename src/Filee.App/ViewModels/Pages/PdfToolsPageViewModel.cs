using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class PdfToolsPageViewModel(ILocalizer loc) : ObservableObject
{
    public string Title => loc["pdf.title"];
    public string Subtitle => loc["pdf.subtitle"];
}
