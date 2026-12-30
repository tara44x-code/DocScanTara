using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;

namespace DocScanTara;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var ar = new CultureInfo("ar-IQ");
        ar.DateTimeFormat.Calendar = new GregorianCalendar(); // تقويم ميلادي
        CultureInfo.DefaultThreadCurrentUICulture = ar;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("ar-IQ")));

        DispatcherUnhandledException += OnError;
        base.OnStartup(e);

        try
        {
            AppServices.Init();
        }
        catch (Exception ex)
        {
            MessageBox.Show("تعذر تشغيل البرنامج:\n" + ex.Message, "Doc Scan Tara", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        Views.Theme.Apply(AppServices.Settings.DarkTheme);
        var w = new Views.MainWindow();
        MainWindow = w;
        w.Show();
    }

    void OnError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppServices.Log(e.Exception);
        MessageBox.Show("حدث خطأ:\n" + e.Exception.Message, "Doc Scan Tara", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
