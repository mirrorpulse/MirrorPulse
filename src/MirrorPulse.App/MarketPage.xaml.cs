using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed partial class MarketPage : Page
{
    public MarketPage()
    {
        InitializeComponent();
        DescriptionText.Text = AppLanguage.Format("Market.Description", AppLanguage.Text.LeftToRight(ProductInfo.Name));
        if (ProductInfo.Edition.DirectAdapterId is null)
            InstallPackage.Click += (_, _) => Frame.Navigate(typeof(AdapterInstallPage));
        else
            InstallPackage.Visibility = Visibility.Collapsed;
    }
}
