using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        ProductTitle.Text = ProductInfo.Name;
        AppVersion.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        try
        {
            var package = Windows.ApplicationModel.Package.Current.Id;
            var version = package.Version;
            PackageIdentity.Text = $"{package.Name}  ·  {version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80073D54)) { }
    }
}
